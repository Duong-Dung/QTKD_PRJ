using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Identity.Persistence;

namespace Qtkd.Modules.Pricing.Workflow;

public class PriceListWorkflowService(IWorkflowSubmissionClient workflow, PriceListWorkflowSubject subject,
    IWorkflowDecisionUnitOfWork unitOfWork, IdentityDbContext identity)
{
    public async Task<WorkflowSubmissionResult> SubmitAsync(Guid actorId, Guid priceListId, string? idempotencyKey,
        string? comment, CancellationToken ct = default)
    {
        if (actorId == Guid.Empty) throw new UnauthorizedException();
        if (priceListId == Guid.Empty) throw new ValidationAppException("id", "Phải chọn bảng giá.");
        var allowed = await identity.Users.AnyAsync(u => u.Id == actorId && u.IsActive && u.Department != null && u.Department.IsActive
            && u.UserRoles.Any(ur => ur.Role!.RolePermissions.Any(rp => rp.Permission!.Code == "pricing.manage")), ct);
        if (!allowed) throw new ForbiddenException("Cần quyền pricing.manage để gửi duyệt bảng giá.");
        try
        {
            return await unitOfWork.ExecuteAsync(async token =>
            {
                var result = await workflow.SubmitAsync(new("PriceList", priceListId, actorId, idempotencyKey, comment), token);
                if (!result.IsIdempotentReplay) await subject.MarkSubmittedAsync(priceListId, actorId, token);
                return result;
            }, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Bảng giá đã thay đổi. Vui lòng tải lại trước khi gửi duyệt.");
        }
    }
}
