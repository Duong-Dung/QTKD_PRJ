using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using Qtkd.Modules.Audit.Entities;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Accountants;

/// <summary>
/// Adapter lưu trữ thật trên PostgreSQL cho TASK-85 (gán/đổi Kế toán phụ trách hợp đồng).
/// - Giữ khóa độc quyền theo hợp đồng (pg_advisory_lock) xuyên tiến trình cho tới khi DisposeAsync.
/// - Cập nhật contracts.payment_owner_user_id (kiểm tra optimistic concurrency xmin) và ghi audit.audit_logs
///   trong cùng một transaction duy nhất (lỗi audit tự rollback cập nhật hợp đồng).
/// </summary>
public sealed class EfContractAccountantStore(
    ContractsDbContext contractsDb,
    AuditDbContext auditDb) : IContractAccountantStore
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryLocks = new();

    public async Task<IContractAccountantSession> AcquireAsync(Guid contractId, CancellationToken ct = default)
    {
        if (contractsDb.Database.IsRelational())
        {
            var connectionString = contractsDb.Database.GetConnectionString()
                ?? throw new InvalidOperationException("Không tìm thấy chuỗi kết nối PostgreSQL cho ContractsDbContext.");

            var lockConnection = new NpgsqlConnection(connectionString);
            await lockConnection.OpenAsync(ct);

            var lockKey = ComputeAdvisoryLockKey("contract_accountant", contractId);
            try
            {
                await using var lockCmd = lockConnection.CreateCommand();
                lockCmd.CommandText = "SELECT pg_advisory_lock(@key);";
                lockCmd.Parameters.AddWithValue("key", lockKey);
                await lockCmd.ExecuteNonQueryAsync(ct);
            }
            catch
            {
                await lockConnection.DisposeAsync();
                throw;
            }

            return new PostgresSession(lockConnection, lockKey, contractId);
        }

        var sem = InMemoryLocks.GetOrAdd(contractId, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct);
        return new InMemorySession(contractsDb, auditDb, contractId, sem);
    }

    private static long ComputeAdvisoryLockKey(string scope, Guid id)
    {
        var bytes = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{scope}:{id:N}"));
        return BitConverter.ToInt64(bytes, 0);
    }

    private sealed class PostgresSession(
        NpgsqlConnection connection,
        long lockKey,
        Guid contractId) : IContractAccountantSession
    {
        private bool _disposed;

        public async Task<ContractAccountantSnapshot> ReadAsync(CancellationToken ct = default)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT payment_owner_user_id, updated_by, updated_at
                FROM public.contracts
                WHERE id = @id;
                """;
            cmd.Parameters.AddWithValue("id", contractId);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return new ContractAccountantSnapshot(contractId, null);
            }

            var ownerId = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0);
            var updatedBy = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1);
            var updatedAt = reader.IsDBNull(2) ? (DateTimeOffset?)null : reader.GetFieldValue<DateTimeOffset>(2);
            return new ContractAccountantSnapshot(contractId, ownerId, updatedBy, updatedAt);
        }

        public async Task SaveAsync(
            ContractAccountantSnapshot assignment,
            uint expectedContractVersion,
            AuditLog audit,
            CancellationToken ct = default)
        {
            await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            try
            {
                // Đảm bảo bảng audit.audit_logs tồn tại trên DB mới hoặc cũ (idempotent)
                await using (var ensureAudit = connection.CreateCommand())
                {
                    ensureAudit.Transaction = tx;
                    ensureAudit.CommandText = """
                        CREATE SCHEMA IF NOT EXISTS audit;
                        CREATE TABLE IF NOT EXISTS audit.audit_logs (
                            id uuid PRIMARY KEY,
                            entity_type character varying(100) NOT NULL,
                            entity_id character varying(100) NOT NULL,
                            action character varying(50) NOT NULL,
                            actor character varying(150) NOT NULL,
                            timestamp timestamp with time zone NOT NULL,
                            before_json jsonb NULL,
                            after_json jsonb NULL,
                            note character varying(1000) NULL,
                            correlation_id character varying(100) NULL,
                            created_at timestamp with time zone NOT NULL,
                            updated_at timestamp with time zone NULL
                        );
                        """;
                    await ensureAudit.ExecuteNonQueryAsync(ct);
                }

                // 1. Cập nhật payment_owner_user_id kèm kiểm tra optimistic concurrency (xmin)
                await using (var updateCmd = connection.CreateCommand())
                {
                    updateCmd.Transaction = tx;
                    updateCmd.CommandText = """
                        UPDATE public.contracts
                        SET payment_owner_user_id = @ownerId,
                            updated_by = @updatedBy,
                            updated_at = @updatedAt
                        WHERE id = @id
                          AND xmin = @expectedVersion;
                        """;
                    updateCmd.Parameters.AddWithValue("ownerId", (object?)assignment.PaymentOwnerUserId ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("updatedBy", (object?)assignment.AssignedBy ?? DBNull.Value);
                    updateCmd.Parameters.AddWithValue("updatedAt", (assignment.AssignedAt ?? DateTimeOffset.UtcNow).ToUniversalTime());
                    updateCmd.Parameters.AddWithValue("id", contractId);
                    updateCmd.Parameters.Add(new NpgsqlParameter("expectedVersion", NpgsqlDbType.Xid)
                    {
                        Value = expectedContractVersion
                    });

                    var affected = await updateCmd.ExecuteNonQueryAsync(ct);
                    if (affected == 0)
                    {
                        throw new DbUpdateConcurrencyException(
                            $"Hợp đồng {contractId} đã bị thay đổi (xmin không khớp {expectedContractVersion}).");
                    }
                }

                // 2. Ghi AuditLog trong cùng transaction PostgreSQL
                await using (var auditCmd = connection.CreateCommand())
                {
                    auditCmd.Transaction = tx;
                    auditCmd.CommandText = """
                        INSERT INTO audit.audit_logs (
                            id, entity_type, entity_id, action, actor,
                            timestamp, before_json, after_json, note, correlation_id,
                            created_at, updated_at
                        )
                        VALUES (
                            @id, @entityType, @entityId, @action, @actor,
                            @timestamp, @beforeJson, @afterJson, @note, @correlationId,
                            @createdAt, @updatedAt
                        );
                        """;
                    auditCmd.Parameters.AddWithValue("id", audit.Id == Guid.Empty ? Guid.CreateVersion7() : audit.Id);
                    auditCmd.Parameters.AddWithValue("entityType", audit.EntityType);
                    auditCmd.Parameters.AddWithValue("entityId", audit.EntityId);
                    auditCmd.Parameters.AddWithValue("action", audit.Action);
                    auditCmd.Parameters.AddWithValue("actor", audit.Actor);
                    auditCmd.Parameters.AddWithValue("timestamp", audit.Timestamp.ToUniversalTime());
                    auditCmd.Parameters.Add(new NpgsqlParameter("beforeJson", NpgsqlDbType.Jsonb)
                    {
                        Value = (object?)audit.BeforeJson ?? DBNull.Value
                    });
                    auditCmd.Parameters.Add(new NpgsqlParameter("afterJson", NpgsqlDbType.Jsonb)
                    {
                        Value = (object?)audit.AfterJson ?? DBNull.Value
                    });
                    auditCmd.Parameters.AddWithValue("note", (object?)audit.Note ?? DBNull.Value);
                    auditCmd.Parameters.AddWithValue("correlationId", (object?)audit.CorrelationId ?? DBNull.Value);
                    auditCmd.Parameters.AddWithValue("createdAt", audit.CreatedAt.ToUniversalTime());
                    auditCmd.Parameters.AddWithValue("updatedAt", audit.UpdatedAt.HasValue ? audit.UpdatedAt.Value.ToUniversalTime() : DBNull.Value);

                    await auditCmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
            }
            catch
            {
                if (tx.Connection is not null)
                {
                    await tx.RollbackAsync(ct);
                }
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                if (connection.State == ConnectionState.Open)
                {
                    await using var unlockCmd = connection.CreateCommand();
                    unlockCmd.CommandText = "SELECT pg_advisory_unlock(@key);";
                    unlockCmd.Parameters.AddWithValue("key", lockKey);
                    await unlockCmd.ExecuteNonQueryAsync();
                }
            }
            catch
            {
                // Đóng kết nối cũng tự động giải phóng session advisory lock trên PostgreSQL.
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }

    private sealed class InMemorySession(
        ContractsDbContext contractsDb,
        AuditDbContext auditDb,
        Guid contractId,
        SemaphoreSlim semaphore) : IContractAccountantSession
    {
        private bool _disposed;

        public async Task<ContractAccountantSnapshot> ReadAsync(CancellationToken ct = default)
        {
            var c = await contractsDb.Contracts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == contractId, ct);
            return c is null
                ? new ContractAccountantSnapshot(contractId, null)
                : new ContractAccountantSnapshot(contractId, c.PaymentOwnerUserId, c.UpdatedBy, c.UpdatedAt);
        }

        public async Task SaveAsync(
            ContractAccountantSnapshot assignment,
            uint expectedContractVersion,
            AuditLog audit,
            CancellationToken ct = default)
        {
            var c = await contractsDb.Contracts.SingleOrDefaultAsync(x => x.Id == contractId, ct)
                ?? throw new DbUpdateConcurrencyException($"Không tìm thấy hợp đồng {contractId}.");

            if (c.RowVersion != expectedContractVersion)
            {
                throw new DbUpdateConcurrencyException($"Hợp đồng {contractId} đã bị thay đổi.");
            }

            c.PaymentOwnerUserId = assignment.PaymentOwnerUserId;
            c.UpdatedBy = assignment.AssignedBy;
            c.UpdatedAt = assignment.AssignedAt ?? DateTimeOffset.UtcNow;
            await contractsDb.SaveChangesAsync(ct);

            auditDb.AuditLogs.Add(audit);
            await auditDb.SaveChangesAsync(ct);
        }

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                semaphore.Release();
            }
            return ValueTask.CompletedTask;
        }
    }
}
