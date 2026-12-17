using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Common;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public sealed class WorkflowInboxService(WorkflowDbContext db, IUserDirectoryLookup users, IWorkflowDocumentSummaryLookup documents)
{
    public async Task<PagedResult<WorkflowInboxItemDto>> GetAsync(Guid currentUserId, WorkflowInboxQuery query, CancellationToken ct = default)
    {
        if (currentUserId == Guid.Empty) throw new UnauthorizedException();
        if (query.PageIndex < 1) throw new ValidationAppException("pageIndex", "Trang phải bắt đầu từ 1.");
        if (query.PageSize is < 1 or > 100) throw new ValidationAppException("pageSize", "Số bản ghi mỗi trang phải từ 1 đến 100.");
        if (query.View is not ("Pending" or "History")) throw new ValidationAppException("view", "Mục hộp thư không hợp lệ.");
        var offset = (long)(query.PageIndex - 1) * query.PageSize;
        if (offset > int.MaxValue) throw new ValidationAppException("pageIndex", "Trang yêu cầu vượt giới hạn phân trang.");
        var type = query.EntityType == null ? (WorkflowEntityType?)null : WorkflowEntityTypeParser.Parse(query.EntityType);

        var actors = await users.GetUsersByIdsAsync([currentUserId], ct);
        if (!actors.TryGetValue(currentUserId, out var actor) || !actor.IsActive)
            throw new ForbiddenException("Tài khoản không tồn tại hoặc đã bị khóa; không thể truy cập hồ sơ cần xử lý.");

        var eligible = db.WorkflowStepInstances.AsNoTracking().Where(step => step.AssigneeUserId == currentUserId);
        eligible = query.View == "History"
            ? eligible.Where(step => step.Status == WorkflowStepStatus.Approved
                || step.Status == WorkflowStepStatus.Rejected
                || step.Status == WorkflowStepStatus.RevisionRequested)
            : eligible.Where(step => step.Status == WorkflowStepStatus.Pending
                && step.Instance!.Status == WorkflowInstanceStatus.Running
                && step.StepOrder == step.Instance.CurrentStepOrder);
        if (type.HasValue) eligible = eligible.Where(step => step.Instance!.EntityType == type.Value);
        var total = await eligible.CountAsync(ct);
        if (total == 0) return new([], query.PageIndex, query.PageSize, 0);

        // Filter/count/page in SQL before any cross-module lookup. Unique Id breaks timestamp ties.
        var ordered = query.View == "History"
            ? eligible.OrderByDescending(step => step.ActedAt).ThenByDescending(step => step.Id)
            : eligible.OrderByDescending(step => step.Instance!.StartedAt).ThenBy(step => step.Id);
        var page = await ordered
            .Skip((int)offset).Take(query.PageSize)
            .Select(step => new
            {
                step.Id, step.InstanceId, step.StepOrder,
                Status = step.Status.ToString(),
                step.ActedAt,
                StepName = step.StepDefinition == null ? "" : step.StepDefinition.Name,
                step.Instance!.EntityType, step.Instance.EntityId, step.Instance.StartedByUserId, step.Instance.StartedAt
            }).ToListAsync(ct);
        if (page.Count == 0) return new([], query.PageIndex, query.PageSize, total);

        var references = page.Select(x => new WorkflowDocumentReference(x.EntityType.ToString(), x.EntityId)).Distinct().ToArray();
        var summaries = await documents.GetSummariesAsync(references, ct);
        var senders = await users.GetUsersByIdsAsync(page.Select(x => x.StartedByUserId).Distinct().ToArray(), ct);
        var items = page.Select(row =>
        {
            summaries.TryGetValue(new(row.EntityType.ToString(), row.EntityId), out var summary);
            senders.TryGetValue(row.StartedByUserId, out var sender);
            return new WorkflowInboxItemDto
            {
                StepInstanceId = row.Id, WorkflowInstanceId = row.InstanceId, StepOrder = row.StepOrder, StepName = row.StepName, Status = row.Status,
                EntityType = row.EntityType.ToString(), EntityId = row.EntityId,
                EntityCode = summary?.EntityCode, ContractId = summary?.ContractId, ContractCode = summary?.ContractCode,
                CustomerId = summary?.CustomerId, CustomerName = summary?.CustomerName, DocumentSummaryAvailable = summary != null,
                SubmittedByUserId = row.StartedByUserId, SubmittedByUsername = sender?.Username,
                SubmittedByFullName = sender?.FullName, SubmittedAt = row.StartedAt, ActedAt = row.ActedAt
            };
        }).ToList();
        return new(items, query.PageIndex, query.PageSize, total);
    }
}
