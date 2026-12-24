using System.Collections.Concurrent;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Periods;

/// <summary>
/// Adapter lưu trữ thật trên PostgreSQL cho TASK-78 / TASK-82 (khóa kỳ sản lượng, chốt kỳ, mở khóa có nhật ký).
/// - Giữ khóa độc quyền theo danh sách hợp đồng đã sắp xếp (pg_advisory_lock) xuyên tiến trình cho tới khi DisposeAsync.
/// - Ghi đồng bộ trạng thái kỳ (production.billing_periods) và nhật ký mở khóa (production.billing_period_unlock_logs)
///   trong cùng transaction, ánh xạ lỗi chồng kỳ (23P01) sang ConflictException.
/// </summary>
public sealed class EfProductionPeriodStore(ProductionDbContext db) : IProductionPeriodStore
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> InMemoryLocks = new();

    public async Task<IProductionPeriodSession> AcquireAsync(
        IReadOnlyCollection<Guid> contractIds,
        CancellationToken ct = default)
    {
        var sortedIds = contractIds
            .Where(id => id != Guid.Empty)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        if (db.Database.IsRelational())
        {
            var connectionString = db.Database.GetConnectionString()
                ?? throw new InvalidOperationException("Không tìm thấy chuỗi kết nối PostgreSQL cho ProductionDbContext.");

            var lockConnection = new NpgsqlConnection(connectionString);
            await lockConnection.OpenAsync(ct);

            var acquiredKeys = new List<long>(sortedIds.Length);
            try
            {
                foreach (var contractId in sortedIds)
                {
                    var key = ComputeAdvisoryLockKey("production_period", contractId);
                    await using var cmd = lockConnection.CreateCommand();
                    cmd.CommandText = "SELECT pg_advisory_lock(@key);";
                    cmd.Parameters.AddWithValue("key", key);
                    await cmd.ExecuteNonQueryAsync(ct);
                    acquiredKeys.Add(key);
                }
            }
            catch
            {
                await ReleaseAdvisoryLocksAsync(lockConnection, acquiredKeys);
                await lockConnection.DisposeAsync();
                throw;
            }

            return new PostgresSession(db, lockConnection, acquiredKeys);
        }

        var acquiredSemaphores = new List<SemaphoreSlim>(sortedIds.Length);
        try
        {
            foreach (var contractId in sortedIds)
            {
                var sem = InMemoryLocks.GetOrAdd(contractId, _ => new SemaphoreSlim(1, 1));
                await sem.WaitAsync(ct);
                acquiredSemaphores.Add(sem);
            }
        }
        catch
        {
            foreach (var sem in acquiredSemaphores)
            {
                sem.Release();
            }
            throw;
        }

        return new InMemorySession(db, acquiredSemaphores);
    }

    private static long ComputeAdvisoryLockKey(string scope, Guid id)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}:{id:N}"));
        return BitConverter.ToInt64(bytes, 0);
    }

    private static async Task ReleaseAdvisoryLocksAsync(NpgsqlConnection connection, IReadOnlyList<long> keys)
    {
        if (connection.State != ConnectionState.Open) return;
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = "SELECT pg_advisory_unlock(@key);";
                cmd.Parameters.AddWithValue("key", keys[i]);
                await cmd.ExecuteNonQueryAsync();
            }
            catch
            {
                // Đóng kết nối cũng tự giải phóng toàn bộ advisory lock của session.
            }
        }
    }

    private static ProductionPeriodSnapshot MapToSnapshot(ProductionPeriod p)
    {
        var status = p.Status == BillingPeriodStatus.Closed || p.IsLocked
            ? ProductionPeriodStatus.Closed
            : ProductionPeriodStatus.Open;

        return new ProductionPeriodSnapshot(
            p.Id,
            p.ContractId,
            p.FromDate,
            p.ToDate,
            status,
            p.CreatedBy ?? Guid.Empty,
            p.CreatedAt,
            p.ClosedByUserId,
            p.LockedAt,
            p.UpdatedBy,
            p.UpdatedAt);
    }

    private static async Task<IReadOnlyList<ProductionPeriodSnapshot>> QueryPeriodsAsync(
        ProductionDbContext db,
        Guid contractId,
        CancellationToken ct)
    {
        var periods = await db.Periods
            .AsNoTracking()
            .Where(p => p.ContractId == contractId)
            .OrderBy(p => p.FromDate)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        return periods.Select(MapToSnapshot).ToArray();
    }

    private static async Task PersistPeriodAsync(
        ProductionDbContext db,
        ProductionPeriodSnapshot period,
        ProductionPeriodAudit audit,
        CancellationToken ct)
    {
        var existing = await db.Periods.FirstOrDefaultAsync(p => p.Id == period.Id, ct);
        if (existing is null)
        {
            var code = $"KY-{period.From:yyyyMMdd}-{period.To:yyyyMMdd}";
            if (await db.Periods.AnyAsync(p => p.ContractId == period.ContractId && p.PeriodCode == code, ct))
            {
                code = $"{code}-{period.Id.ToString("N")[..4].ToUpperInvariant()}";
            }

            existing = new ProductionPeriod
            {
                Id = period.Id,
                ContractId = period.ContractId,
                PeriodCode = code,
                Name = $"Kỳ {period.From:dd/MM/yyyy} - {period.To:dd/MM/yyyy}",
                FromDate = period.From,
                ToDate = period.To,
                Status = period.Status == ProductionPeriodStatus.Closed
                    ? BillingPeriodStatus.Closed
                    : BillingPeriodStatus.Open,
                IsLocked = period.Status == ProductionPeriodStatus.Closed,
                LockedAt = period.ClosedAt?.ToUniversalTime(),
                ClosedByUserId = period.ClosedBy,
                CreatedBy = period.CreatedBy == Guid.Empty ? null : period.CreatedBy,
                CreatedAt = period.CreatedAt.ToUniversalTime(),
                UpdatedBy = period.UpdatedBy,
                UpdatedAt = period.UpdatedAt?.ToUniversalTime()
            };
            db.Periods.Add(existing);
        }
        else
        {
            existing.FromDate = period.From;
            existing.ToDate = period.To;
            existing.Status = period.Status == ProductionPeriodStatus.Closed
                ? BillingPeriodStatus.Closed
                : BillingPeriodStatus.Open;
            existing.IsLocked = period.Status == ProductionPeriodStatus.Closed;
            existing.LockedAt = period.ClosedAt?.ToUniversalTime();
            existing.ClosedByUserId = period.ClosedBy;
            existing.UpdatedBy = period.UpdatedBy;
            existing.UpdatedAt = period.UpdatedAt?.ToUniversalTime();
        }

        if (string.Equals(audit.Action, "Unlocked", StringComparison.OrdinalIgnoreCase))
        {
            db.UnlockLogs.Add(new BillingPeriodUnlockLog
            {
                Id = Guid.CreateVersion7(),
                PeriodId = existing.Id,
                UnlockedByUserId = audit.ActorId,
                UnlockedByName = audit.ActorId.ToString(),
                UnlockedAt = audit.OccurredAt.ToUniversalTime(),
                Reason = audit.Reason ?? string.Empty,
                CreatedAt = audit.OccurredAt.ToUniversalTime()
            });
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pgEx
            && pgEx.SqlState is PostgresErrorCodes.ExclusionViolation or PostgresErrorCodes.UniqueViolation)
        {
            throw new ConflictException("PRODUCTION_PERIOD_OVERLAP: Kỳ chồng ngày hoặc trùng mã với kỳ khác của hợp đồng.");
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Kỳ sản lượng đã thay đổi bởi yêu cầu khác. Vui lòng tải lại.");
        }
    }

    private sealed class PostgresSession(
        ProductionDbContext db,
        NpgsqlConnection lockConnection,
        IReadOnlyList<long> lockKeys) : IProductionPeriodSession
    {
        private bool _disposed;

        public Task<IReadOnlyList<ProductionPeriodSnapshot>> ListAsync(Guid contractId, CancellationToken ct = default)
            => QueryPeriodsAsync(db, contractId, ct);

        public async Task SaveAsync(
            ProductionPeriodSnapshot period,
            ProductionPeriodAudit audit,
            CancellationToken ct = default)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await PersistPeriodAsync(db, period, audit, ct);
                await tx.CommitAsync(ct);
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                await ReleaseAdvisoryLocksAsync(lockConnection, lockKeys);
            }
            finally
            {
                await lockConnection.DisposeAsync();
            }
        }
    }

    private sealed class InMemorySession(
        ProductionDbContext db,
        IReadOnlyList<SemaphoreSlim> semaphores) : IProductionPeriodSession
    {
        private bool _disposed;

        public Task<IReadOnlyList<ProductionPeriodSnapshot>> ListAsync(Guid contractId, CancellationToken ct = default)
            => QueryPeriodsAsync(db, contractId, ct);

        public Task SaveAsync(ProductionPeriodSnapshot period, ProductionPeriodAudit audit, CancellationToken ct = default)
            => PersistPeriodAsync(db, period, audit, ct);

        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                for (var i = semaphores.Count - 1; i >= 0; i--)
                {
                    semaphores[i].Release();
                }
            }
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>
/// Adapter kiểm tra kỳ đã có bảng thanh toán đang hoạt động trước khi mở khóa kỳ (TASK-82).
/// </summary>
public sealed class EfProductionPeriodPaymentGuard(IPaymentPeriodUsageChecker checker) : IProductionPeriodPaymentGuard
{
    public async Task EnsureCanUnlockAsync(Guid contractId, Guid periodId, CancellationToken ct = default)
    {
        if (await checker.HasActiveStatementForPeriodAsync(periodId, ct))
        {
            throw new ConflictException(
                "PRODUCTION_PERIOD_HAS_ACTIVE_PAYMENT: Không thể mở khóa kỳ đã có bảng thanh toán đang hoạt động. Hãy hủy bảng thanh toán trước.");
        }
    }
}
