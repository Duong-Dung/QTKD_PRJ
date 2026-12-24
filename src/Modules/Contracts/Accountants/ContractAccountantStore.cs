using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Audit.Entities;
using Qtkd.Modules.Audit.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;

namespace Qtkd.Modules.Contracts.Accountants;

/// <summary>
/// Real EF Core / PostgreSQL adapter for <see cref="IContractAccountantStore"/> (TASK-85).
/// Uses PostgreSQL transaction + advisory lock and atomically persists Contract ownership + AuditLog.
/// </summary>
public sealed class ContractAccountantStore(
    ContractsDbContext contractsDb,
    AuditDbContext auditDb) : IContractAccountantStore
{
    public async Task<IContractAccountantSession> AcquireAsync(Guid contractId, CancellationToken ct = default)
    {
        var isPostgres = contractsDb.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL";
        IDbContextTransaction? transaction = null;
        var ownsTransaction = false;

        if (isPostgres && contractsDb.Database.CurrentTransaction is null)
        {
            transaction = await contractsDb.Database.BeginTransactionAsync(ct);
            ownsTransaction = true;

            if (auditDb.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL"
                && auditDb.Database.CurrentTransaction is null)
            {
                auditDb.Database.SetDbConnection(contractsDb.Database.GetDbConnection(), contextOwnsConnection: false);
                await auditDb.Database.UseTransactionAsync(transaction.GetDbTransaction(), ct);
            }

            var lockKey = $"contract_accountant_{contractId:N}";
            await contractsDb.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                ct);
        }

        return new Session(contractsDb, auditDb, contractId, transaction, ownsTransaction, isPostgres);
    }

    private sealed class Session(
        ContractsDbContext contractsDb,
        AuditDbContext auditDb,
        Guid contractId,
        IDbContextTransaction? transaction,
        bool ownsTransaction,
        bool isPostgres) : IContractAccountantSession
    {
        private bool _committed;
        private bool _disposed;

        public async Task<ContractAccountantSnapshot> ReadAsync(CancellationToken ct = default)
        {
            var contract = await contractsDb.Contracts
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == contractId, ct)
                ?? throw new NotFoundException("Hợp đồng", contractId);

            return new ContractAccountantSnapshot(
                contract.Id,
                contract.PaymentOwnerUserId,
                contract.UpdatedBy,
                contract.UpdatedAt);
        }

        public async Task SaveAsync(
            ContractAccountantSnapshot assignment,
            uint expectedContractVersion,
            AuditLog audit,
            CancellationToken ct = default)
        {
            var contract = await contractsDb.Contracts
                .SingleOrDefaultAsync(x => x.Id == contractId, ct)
                ?? throw new NotFoundException("Hợp đồng", contractId);

            if (isPostgres && expectedContractVersion != 0)
            {
                contractsDb.Entry(contract).Property(x => x.RowVersion).OriginalValue = expectedContractVersion;
            }

            contract.PaymentOwnerUserId = assignment.PaymentOwnerUserId;
            contract.UpdatedBy = assignment.AssignedBy;
            contract.UpdatedAt = assignment.AssignedAt ?? DateTimeOffset.UtcNow;

            await contractsDb.SaveChangesAsync(ct);

            if (isPostgres)
            {
                await EnsureAuditTableExistsAsync(contractsDb, ct);
            }

            auditDb.AuditLogs.Add(audit);
            await auditDb.SaveChangesAsync(ct);

            if (ownsTransaction && transaction is not null)
            {
                await transaction.CommitAsync(ct);
                _committed = true;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            if (ownsTransaction && transaction is not null)
            {
                try
                {
                    if (!_committed)
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                    }
                }
                finally
                {
                    if (auditDb.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
                    {
                        await auditDb.Database.UseTransactionAsync(null, CancellationToken.None);
                    }
                    await transaction.DisposeAsync();
                }
            }
        }

        private static async Task EnsureAuditTableExistsAsync(ContractsDbContext db, CancellationToken ct)
        {
            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE SCHEMA IF NOT EXISTS audit;
                CREATE TABLE IF NOT EXISTS audit.audit_logs (
                    id uuid NOT NULL PRIMARY KEY,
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
                """,
                ct);
        }
    }
}
