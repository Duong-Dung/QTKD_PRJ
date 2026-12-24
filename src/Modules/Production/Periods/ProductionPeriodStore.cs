using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.Entities;
using Qtkd.Modules.Production.Persistence;

namespace Qtkd.Modules.Production.Periods;

/// <summary>
/// Real EF Core / PostgreSQL adapter for <see cref="IProductionPeriodStore"/> (TASK-78, TASK-79, TASK-81, TASK-82).
/// Persists to production.billing_periods &amp; production.billing_period_unlock_logs with PostgreSQL advisory locks.
/// </summary>
public sealed class ProductionPeriodStore(ProductionDbContext db) : IProductionPeriodStore
{
    public async Task<IProductionPeriodSession> AcquireAsync(
        IReadOnlyCollection<Guid> contractIds,
        CancellationToken ct = default)
    {
        var isPostgres = db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL";
        IDbContextTransaction? transaction = null;
        var ownsTransaction = false;

        if (isPostgres && db.Database.CurrentTransaction is null)
        {
            transaction = await db.Database.BeginTransactionAsync(ct);
            ownsTransaction = true;

            foreach (var contractId in contractIds.Distinct().Order())
            {
                var lockKey = $"production_period_{contractId:N}";
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                    ct);
            }
        }

        return new Session(db, transaction, ownsTransaction);
    }

    private sealed class Session(
        ProductionDbContext db,
        IDbContextTransaction? transaction,
        bool ownsTransaction) : IProductionPeriodSession
    {
        private bool _disposed;

        public async Task<IReadOnlyList<ProductionPeriodSnapshot>> ListAsync(Guid contractId, CancellationToken ct = default)
        {
            var periods = await db.Periods
                .AsNoTracking()
                .Where(p => p.ContractId == contractId)
                .OrderBy(p => p.FromDate)
                .ToListAsync(ct);

            return periods.Select(p => new ProductionPeriodSnapshot(
                p.Id,
                p.ContractId,
                p.FromDate,
                p.ToDate,
                p.Status == BillingPeriodStatus.Closed ? ProductionPeriodStatus.Closed : ProductionPeriodStatus.Open,
                p.CreatedBy ?? Guid.Empty,
                p.CreatedAt,
                p.ClosedByUserId,
                p.LockedAt,
                p.UpdatedBy,
                p.UpdatedAt)).ToList();
        }

        public async Task SaveAsync(
            ProductionPeriodSnapshot period,
            ProductionPeriodAudit audit,
            CancellationToken ct = default)
        {
            var entity = await db.Periods.SingleOrDefaultAsync(p => p.Id == period.Id, ct);
            var isNew = entity is null;

            if (entity is null)
            {
                entity = new ProductionPeriod
                {
                    Id = period.Id,
                    ContractId = period.ContractId,
                    PeriodCode = $"KY-{period.From:yyyyMMdd}-{period.To:yyyyMMdd}",
                    Name = $"Kỳ {period.From:dd/MM/yyyy} - {period.To:dd/MM/yyyy}",
                    CreatedBy = period.CreatedBy == Guid.Empty ? null : period.CreatedBy,
                    CreatedAt = period.CreatedAt
                };
                db.Periods.Add(entity);
            }

            entity.FromDate = period.From;
            entity.ToDate = period.To;
            entity.Status = period.Status == ProductionPeriodStatus.Closed
                ? BillingPeriodStatus.Closed
                : BillingPeriodStatus.Open;
            entity.IsLocked = period.Status == ProductionPeriodStatus.Closed;
            entity.ClosedByUserId = period.ClosedBy;
            entity.LockedAt = period.ClosedAt;
            entity.LockedBy = period.ClosedBy?.ToString();
            entity.UpdatedBy = period.UpdatedBy;
            entity.UpdatedAt = period.UpdatedAt;

            var isUnlock = string.Equals(audit.Action, "Unlock", StringComparison.OrdinalIgnoreCase)
                || (audit.Before?.Status == ProductionPeriodStatus.Closed && audit.After.Status == ProductionPeriodStatus.Open);

            if (isUnlock)
            {
                db.UnlockLogs.Add(new BillingPeriodUnlockLog
                {
                    Id = Guid.CreateVersion7(),
                    PeriodId = entity.Id,
                    UnlockedByUserId = audit.ActorId,
                    UnlockedByName = audit.ActorId.ToString(),
                    UnlockedAt = audit.OccurredAt,
                    Reason = audit.Reason ?? string.Empty
                });
            }

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState is "23P01" or "23505")
            {
                if (isNew)
                {
                    db.Entry(entity).State = EntityState.Detached;
                }
                throw new ConflictException("Kỳ thanh toán bị chồng thời gian hoặc trùng mã với kỳ khác của cùng hợp đồng.");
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
                    if (!db.ChangeTracker.HasChanges())
                    {
                        await transaction.CommitAsync(CancellationToken.None);
                    }
                    else
                    {
                        await transaction.RollbackAsync(CancellationToken.None);
                    }
                }
                finally
                {
                    await transaction.DisposeAsync();
                }
            }
        }
    }
}
