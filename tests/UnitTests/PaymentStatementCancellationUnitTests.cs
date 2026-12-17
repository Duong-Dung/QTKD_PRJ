using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Payments.DTOs;
using Qtkd.Modules.Payments.Entities;
using Qtkd.Modules.Payments.Persistence;
using Qtkd.Modules.Payments.Services;

namespace Qtkd.UnitTests;

public class PaymentStatementCancellationUnitTests
{
    private static PaymentsDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PaymentsDbContext>()
            .UseInMemoryDatabase($"PaymentCancelTests_{Guid.NewGuid()}")
            .Options;
        return new PaymentsDbContext(options);
    }

    private sealed class FakeContractLookup : IContractLookupService
    {
        public Guid ContractId { get; } = Guid.NewGuid();
        public Task<ContractLookupDto?> GetByIdAsync(Guid contractId, CancellationToken ct = default)
            => Task.FromResult<ContractLookupDto?>(contractId == ContractId
                ? new ContractLookupDto(ContractId, "HD-2026-010", Guid.NewGuid(), "HĐ", new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31), "Active", true, Guid.NewGuid())
                : null);
    }

    private sealed class FakePeriodLookup(Guid contractId) : IBillingPeriodLookupService
    {
        public Guid PeriodId { get; } = Guid.NewGuid();
        public Task<BillingPeriodLookupDto?> GetByIdAsync(Guid periodId, CancellationToken ct = default)
            => Task.FromResult<BillingPeriodLookupDto?>(periodId == PeriodId
                ? new BillingPeriodLookupDto(PeriodId, contractId, "2026-01", "Kỳ 01/2026", new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31), true)
                : null);
    }

    [Fact]
    public async Task CancelAsync_ShouldAllowDraftCalculatedReconciled_AndAllowRecreateAfterCancel()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var periodLookup = new FakePeriodLookup(contractLookup.ContractId);
        var svc = new PaymentStatementService(db, contractLookup, periodLookup);

        var created = await svc.CreateAsync(new CreatePaymentStatementRequest(contractLookup.ContractId, periodLookup.PeriodId));
        Assert.Equal(PaymentStatementStatus.Calculated, created.Status);

        // Empty reason rejected
        await Assert.ThrowsAsync<ValidationAppException>(() =>
            svc.CancelAsync(created.Id, "   ", Guid.NewGuid(), "Kế toán"));

        // Reconcile then cancel
        var reconciled = await svc.ReconcileAsync(created.Id, "Khách hàng đồng ý số liệu", Guid.NewGuid(), "Khai thác");
        Assert.Equal(PaymentStatementStatus.Reconciled, reconciled.Status);

        var cancelled = await svc.CancelAsync(created.Id, "Sai đơn giá cần lập lại", Guid.NewGuid(), "Kế toán");
        Assert.Equal(PaymentStatementStatus.Cancelled, cancelled.Status);
        Assert.Equal("Sai đơn giá cần lập lại", cancelled.CancelReason);

        // Period no longer has active statement -> can create again
        Assert.False(await svc.HasActiveStatementForPeriodAsync(periodLookup.PeriodId));
        var recreated = await svc.CreateAsync(new CreatePaymentStatementRequest(contractLookup.ContractId, periodLookup.PeriodId));
        Assert.NotEqual(created.Id, recreated.Id);
    }

    [Fact]
    public async Task CancelAsync_ShouldReject_WhenStatusIsSubmittedOrApproved()
    {
        await using var db = CreateDbContext();
        var contractLookup = new FakeContractLookup();
        var periodLookup = new FakePeriodLookup(contractLookup.ContractId);
        var svc = new PaymentStatementService(db, contractLookup, periodLookup);

        var created = await svc.CreateAsync(new CreatePaymentStatementRequest(contractLookup.ContractId, periodLookup.PeriodId));
        var entity = await db.Statements.FirstAsync(s => s.Id == created.Id);
        entity.Status = PaymentStatementStatus.Submitted;
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<ConflictException>(() =>
            svc.CancelAsync(created.Id, "Muốn hủy sau gửi duyệt", Guid.NewGuid(), "Kế toán"));
    }
}
