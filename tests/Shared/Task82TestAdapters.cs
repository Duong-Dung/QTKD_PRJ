using System.Collections.Concurrent;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Production.Periods;

namespace Qtkd.TestSupport;

// Test-only persistence. Does not define or create TASK-81 tables.
public sealed class Task82TestStore : IProductionPeriodStore
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> locks = new();
    public ConcurrentDictionary<Guid, ProductionPeriodSnapshot> Periods { get; } = new();
    public ConcurrentQueue<ProductionPeriodAudit> Audits { get; } = new();
    public bool FailNextAudit { get; set; }
    public int ActiveLeases;
    public Action? BeforeAcquire { get; set; }
    public Func<IReadOnlyCollection<Guid>, CancellationToken, Task<IAsyncDisposable>>? ExternalLock { get; set; }

    public async Task<IProductionPeriodSession> AcquireAsync(IReadOnlyCollection<Guid> contractIds, CancellationToken ct = default)
    {
        BeforeAcquire?.Invoke();
        var acquired = new List<SemaphoreSlim>();
        IAsyncDisposable? external = null;
        try
        {
            foreach (var id in contractIds.Distinct().Order())
            {
                var semaphore = locks.GetOrAdd(id, _ => new SemaphoreSlim(1));
                await semaphore.WaitAsync(ct); acquired.Add(semaphore);
            }
            if (ExternalLock != null) external = await ExternalLock(contractIds, ct);
            Interlocked.Increment(ref ActiveLeases);
            return new Session(this, acquired, external);
        }
        catch
        {
            if (external != null) await external.DisposeAsync();
            acquired.ForEach(x => x.Release());
            throw;
        }
    }

    private sealed class Session(Task82TestStore owner, List<SemaphoreSlim> acquired, IAsyncDisposable? external) : IProductionPeriodSession
    {
        private bool disposed;
        public Task<IReadOnlyList<ProductionPeriodSnapshot>> ListAsync(Guid contractId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProductionPeriodSnapshot>>(owner.Periods.Values.Where(x => x.ContractId == contractId).ToArray());

        public Task SaveAsync(ProductionPeriodSnapshot period, ProductionPeriodAudit audit, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            if (owner.FailNextAudit) { owner.FailNextAudit = false; throw new InvalidOperationException("Injected audit failure"); }
            owner.Periods[period.Id] = period;
            owner.Audits.Enqueue(audit);
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            try { if (external != null) await external.DisposeAsync(); }
            finally { acquired.ForEach(x => x.Release()); Interlocked.Decrement(ref owner.ActiveLeases); }
        }
    }
}

public sealed class Task82TestPaymentGuard : IProductionPeriodPaymentGuard
{
    public HashSet<(Guid ContractId, Guid PeriodId)> ActiveStatements { get; } = [];
    public Task EnsureCanUnlockAsync(Guid contractId, Guid periodId, CancellationToken ct = default)
    {
        if (ActiveStatements.Contains((contractId, periodId))) throw new ConflictException("Kỳ có bảng thanh toán đang hoạt động.");
        return Task.CompletedTask;
    }
}
