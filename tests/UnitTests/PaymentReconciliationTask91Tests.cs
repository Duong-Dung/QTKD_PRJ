using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Reconciliation;

namespace Qtkd.UnitTests;

public class PaymentReconciliationTask91Tests
{
    private sealed class Store(PaymentWorkflowState initial) : IPaymentWorkflowStore
    {
        public PaymentWorkflowState State = initial;
        public Guid Actor;
        public Task<PaymentWorkflowState?> FindAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<PaymentWorkflowState?>(id == State.Id ? State : null);
        public Task SaveAsync(PaymentWorkflowState original, PaymentStatementStatus next, Guid actorId,
            PaymentConfirmation? confirmation, CancellationToken ct)
        {
            Assert.Equal(State, original);
            State = original with { Status = next, Confirmation = confirmation };
            Actor = actorId;
            return Task.CompletedTask;
        }
    }

    private static readonly PaymentConfirmation Proof = new(Guid.NewGuid(), DateTimeOffset.UtcNow, "Đã xác nhận");
    private readonly Guid id = Guid.NewGuid(), actor = Guid.NewGuid();

    [Theory]
    [InlineData(PaymentStatementStatus.Submitted)]
    [InlineData(PaymentStatementStatus.Approved)]
    [InlineData(PaymentStatementStatus.Signing)]
    [InlineData(PaymentStatementStatus.Signed)]
    [InlineData(PaymentStatementStatus.Issued)]
    [InlineData(PaymentStatementStatus.Cancelled)]
    [InlineData(PaymentStatementStatus.Rejected)]
    [InlineData(PaymentStatementStatus.RevisionRequested)]
    public void DirectEditsAreBlocked(PaymentStatementStatus status) =>
        Assert.Throws<ConflictException>(() => PaymentEditGuard.EnsureEditable(status));

    [Fact]
    public async Task MissingOrIncompleteConfirmationBlocksSubmission()
    {
        foreach (var proof in new PaymentConfirmation?[] { null, Proof with { ReconciledBy = Guid.Empty },
            Proof with { ReconciledAt = default }, Proof with { CustomerConfirmationNote = " " } })
        {
            var store = new Store(new(id, PaymentStatementStatus.Reconciled, 1, proof));
            var error = await Assert.ThrowsAsync<UnprocessableEntityException>(() =>
                new PaymentWorkflowSubject(store).MarkSubmittedAsync(id, actor));
            Assert.Equal("cần Khai thác đối soát với khách hàng trước", error.Message);
            Assert.Equal(Guid.Empty, store.Actor);
        }
    }

    [Theory]
    [InlineData("Approved", PaymentStatementStatus.Approved)]
    [InlineData("Rejected", PaymentStatementStatus.Rejected)]
    [InlineData("RevisionRequested", PaymentStatementStatus.RevisionRequested)]
    public async Task OutcomePreservesProofAndRequiresSubmitted(string outcome, PaymentStatementStatus expected)
    {
        var store = new Store(new(id, PaymentStatementStatus.Reconciled, 1, Proof));
        var subject = new PaymentWorkflowSubject(store);
        var decision = new WorkflowOutcomeSyncRequest("PaymentStatement", id, outcome, actor, "Ý kiến");
        await Assert.ThrowsAsync<ConflictException>(() => subject.ApplyOutcomeAsync(decision));
        await subject.MarkSubmittedAsync(id, Proof.ReconciledBy);
        await subject.ApplyOutcomeAsync(decision);
        Assert.Equal(expected, store.State.Status);
        Assert.Equal(Proof, store.State.Confirmation);
        Assert.Equal(actor, store.Actor);
        await Assert.ThrowsAsync<ConflictException>(() => subject.ApplyOutcomeAsync(decision));
    }

    [Theory]
    [InlineData("PriceList", "Approved")]
    [InlineData("PaymentStatement", "Running")]
    [InlineData("PaymentStatement", "Rejected")]
    [InlineData("PaymentStatement", "RevisionRequested")]
    public async Task InvalidOutcomeOrMissingReasonDoesNotWrite(string type, string outcome)
    {
        var store = new Store(new(id, PaymentStatementStatus.Submitted, 1, Proof));
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            new PaymentWorkflowSubject(store).ApplyOutcomeAsync(new(type, id, outcome, actor)));
        Assert.Equal(Guid.Empty, store.Actor);
    }
}
