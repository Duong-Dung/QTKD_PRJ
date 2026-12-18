using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Qtkd.Modules.Audit.Entities;
using Qtkd.Modules.Contracts.Accountants;

namespace Qtkd.TestSupport;

// Test-only: neither this store nor its state is registered in the production application.
public sealed class Task85TestAccountantStore : IContractAccountantStore
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> locks = new();
    public ConcurrentDictionary<Guid, ContractAccountantSnapshot> Assignments { get; } = new();
    public ConcurrentQueue<AuditLog> Audits { get; } = new();
    public bool FailAudit { get; set; }
    public bool FailConcurrency { get; set; }
    public uint? LastExpectedVersion { get; private set; }
    public int ActiveLeases;
    public Action? BeforeAcquire { get; set; }

    public async Task<IContractAccountantSession> AcquireAsync(Guid contractId, CancellationToken ct = default)
    {
        BeforeAcquire?.Invoke();
        var gate = locks.GetOrAdd(contractId, _ => new SemaphoreSlim(1));
        await gate.WaitAsync(ct);
        Interlocked.Increment(ref ActiveLeases);
        return new Session(this, contractId, gate);
    }

    private sealed class Session(Task85TestAccountantStore owner, Guid contractId, SemaphoreSlim gate) : IContractAccountantSession
    {
        private bool disposed;
        public Task<ContractAccountantSnapshot> ReadAsync(CancellationToken ct = default) =>
            Task.FromResult(owner.Assignments.TryGetValue(contractId, out var value) ? value : new(contractId, null));
        public Task SaveAsync(ContractAccountantSnapshot assignment, uint expectedContractVersion, AuditLog audit, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            owner.LastExpectedVersion = expectedContractVersion;
            if (owner.FailConcurrency) throw new DbUpdateConcurrencyException("Injected stale contract version");
            if (owner.FailAudit) throw new InvalidOperationException("Injected audit failure");
            owner.Assignments[contractId] = assignment;
            owner.Audits.Enqueue(audit);
            return Task.CompletedTask;
        }
        public ValueTask DisposeAsync()
        {
            if (!disposed) { disposed = true; Interlocked.Decrement(ref owner.ActiveLeases); gate.Release(); }
            return ValueTask.CompletedTask;
        }
    }
}
