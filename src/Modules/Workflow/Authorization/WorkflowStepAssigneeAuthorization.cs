using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Authorization;

/// <summary>
/// Requirement phân quyền theo ngữ cảnh (TASK-55 / APR-01):
/// Chỉ người dùng được giao đích danh ở bước Pending hiện tại mới được phép duyệt / từ chối / yêu cầu chỉnh sửa.
/// </summary>
public sealed class WorkflowStepAssigneeRequirement : IAuthorizationRequirement;

/// <summary>
/// Authorization handler kiểm tra người gọi từ JWT chính là <c>AssigneeUserId</c> của bước hiện tại,
/// không cho phép vượt quyền chỉ bằng vai trò (kể cả ADMIN hoặc cùng vai trò MANAGER).
/// </summary>
public sealed class WorkflowStepAssigneeHandler(WorkflowDbContext dbContext)
    : AuthorizationHandler<WorkflowStepAssigneeRequirement>
{
    public const string PolicyName = "WorkflowStepAssignee";

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        WorkflowStepAssigneeRequirement requirement)
    {
        var actorIdRaw = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
                         ?? context.User.FindFirstValue("sub");
        if (!Guid.TryParse(actorIdRaw, out var actorId) || actorId == Guid.Empty)
        {
            // Cho phép đi vào WorkflowController.ActorId() để trả đúng 401 Unauthorized với JWT subject không hợp lệ
            if (context.User.Identity?.IsAuthenticated == true)
            {
                context.Succeed(requirement);
            }
            return;
        }

        if (!TryGetInstanceId(context.Resource, out var instanceId))
        {
            return;
        }

        var instance = await dbContext.WorkflowInstances
            .AsNoTracking()
            .Include(i => i.Steps)
            .FirstOrDefaultAsync(i => i.Id == instanceId);

        // Nếu không tìm thấy workflow hoặc không còn bước Pending (đã hoàn tất/hủy),
        // cho phép đi tiếp vào WorkflowDecisionService để trả đúng mã lỗi 404 hoặc 409 (APR-02).
        if (instance == null || instance.Status != WorkflowInstanceStatus.Running)
        {
            context.Succeed(requirement);
            return;
        }

        var currentPendingStep = instance.Steps.FirstOrDefault(s =>
            s.Status == WorkflowStepStatus.Pending && s.StepOrder == instance.CurrentStepOrder);

        if (currentPendingStep == null)
        {
            context.Succeed(requirement);
            return;
        }

        // TASK-101: Nếu request chỉ định rõ stepInstanceId trong body JSON và bước đó thuộc quy trình hiện tại,
        // kiểm tra quyền trên chính bước được yêu cầu để request duyệt trùng/đồng thời sau khi bước đã chuyển sang
        // người duyệt kế tiếp vẫn đi vào WorkflowDecisionService và nhận đúng 409 Conflict thay vì 403 Forbidden.
        var requestedStepId = context.Resource is HttpContext httpContext
            ? await TryGetRequestedStepInstanceIdAsync(httpContext)
            : null;
        if (requestedStepId.HasValue)
        {
            var requestedStep = instance.Steps.FirstOrDefault(s => s.Id == requestedStepId.Value);
            if (requestedStep != null)
            {
                if (requestedStep.AssigneeUserId == actorId)
                {
                    context.Succeed(requirement);
                }
                else
                {
                    context.Fail(new AuthorizationFailureReason(
                        this,
                        "Bạn không phải người được giao xử lý bước duyệt hiện tại (APR-01)."));
                }
                return;
            }
        }

        // Ràng buộc ngữ cảnh APR-01: người gọi phải chính là assignee của bước hiện tại (không bypass theo role).
        if (currentPendingStep.AssigneeUserId == actorId)
        {
            context.Succeed(requirement);
        }
        else
        {
            context.Fail(new AuthorizationFailureReason(
                this,
                "Bạn không phải người được giao xử lý bước duyệt hiện tại (APR-01)."));
        }
    }

    private static async Task<Guid?> TryGetRequestedStepInstanceIdAsync(HttpContext httpContext)
    {
        var request = httpContext.Request;
        if (!HttpMethods.IsPost(request.Method)
            || request.ContentType is null
            || !request.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        request.EnableBuffering();
        try
        {
            if (request.Body.CanSeek)
            {
                request.Body.Position = 0;
            }

            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: httpContext.RequestAborted);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "stepInstanceId", StringComparison.OrdinalIgnoreCase)
                    && property.Value.ValueKind == JsonValueKind.String
                    && Guid.TryParse(property.Value.GetString(), out var stepId)
                    && stepId != Guid.Empty)
                {
                    return stepId;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            if (request.Body.CanSeek)
            {
                request.Body.Position = 0;
            }
        }
    }

    private static bool TryGetInstanceId(object? resource, out Guid instanceId)
    {
        switch (resource)
        {
            case Guid guid when guid != Guid.Empty:
                instanceId = guid;
                return true;
            case HttpContext httpContext
                when httpContext.Request.RouteValues.TryGetValue("id", out var rawId)
                     && Guid.TryParse(Convert.ToString(rawId), out var routeGuid)
                     && routeGuid != Guid.Empty:
                instanceId = routeGuid;
                return true;
            default:
                instanceId = Guid.Empty;
                return false;
        }
    }
}
