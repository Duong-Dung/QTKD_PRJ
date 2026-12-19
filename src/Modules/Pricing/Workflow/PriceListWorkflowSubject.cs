using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Pricing.Entities;
using Qtkd.Modules.Pricing.Persistence;

namespace Qtkd.Modules.Pricing.Workflow;

public class PriceListWorkflowSubject(PricingDbContext db, ContractsDbContext contracts) : IWorkflowSubject
{
    public string EntityType => "PriceList";

    public async Task MarkSubmittedAsync(Guid entityId, Guid actorUserId, CancellationToken ct = default)
    {
        var price = await db.PriceLists.Include(x => x.Items).SingleOrDefaultAsync(x => x.Id == entityId, ct)
            ?? throw new NotFoundException("Bảng giá", entityId);
        if (price.Status is not (PriceListStatus.Draft or PriceListStatus.Rejected))
            throw new ConflictException("Chỉ gửi duyệt bảng giá Draft hoặc Rejected (PRC-06).");
        if (price.IsUsed) throw new ConflictException("Bảng giá đã sử dụng; hãy tạo phiên bản mới.");
        if (!await contracts.Contracts.AnyAsync(x => x.Id == price.ContractId
            && (x.Status == ContractStatus.Approved || x.Status == ContractStatus.Active), ct))
            throw new UnprocessableEntityException("Bảng giá phải thuộc hợp đồng đã được duyệt.");
        if (price.ValidFrom > price.ValidTo || price.Items.Count == 0)
            throw new UnprocessableEntityException("Bảng giá phải có ngày hiệu lực hợp lệ và ít nhất một dòng giá.");
        price.Status = PriceListStatus.Submitted;
        price.RejectionReason = null;
        price.UpdatedBy = actorUserId;
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyOutcomeAsync(WorkflowOutcomeSyncRequest request, CancellationToken ct = default)
    {
        if (!string.Equals(request.EntityType, EntityType, StringComparison.OrdinalIgnoreCase) || request.ActorUserId == Guid.Empty)
            throw new ValidationAppException("entityType", "Kết quả workflow không hợp lệ cho bảng giá.");
        var approved = string.Equals(request.Outcome, "Approved", StringComparison.OrdinalIgnoreCase);
        var rejected = string.Equals(request.Outcome, "Rejected", StringComparison.OrdinalIgnoreCase);
        var revision = string.Equals(request.Outcome, "RevisionRequested", StringComparison.OrdinalIgnoreCase);
        if (!approved && !rejected && !revision) throw new ValidationAppException("outcome", "Kết quả duyệt không được hỗ trợ.");
        var reason = request.Reason?.Trim();
        if (!approved && string.IsNullOrWhiteSpace(reason)) throw new ValidationAppException("reason", "Bắt buộc lý do từ chối hoặc yêu cầu chỉnh sửa.");
        if (reason?.Length > 1000) throw new ValidationAppException("reason", "Lý do tối đa 1000 ký tự.");
        var price = await db.PriceLists.SingleOrDefaultAsync(x => x.Id == request.EntityId, ct)
            ?? throw new NotFoundException("Bảng giá", request.EntityId);
        if (price.Status != PriceListStatus.Submitted)
            throw new ConflictException("Bảng giá không còn ở trạng thái Submitted.");
        // PRC-06 / TASK-69 only permits editing Draft or Rejected. The engine history retains RequestRevision distinctly.
        price.Status = approved ? PriceListStatus.Approved : PriceListStatus.Rejected;
        price.RejectionReason = approved ? null : reason is { Length: > 500 } ? reason[..500] : reason;
        price.UpdatedBy = request.ActorUserId;
        await db.SaveChangesAsync(ct);
    }
}
