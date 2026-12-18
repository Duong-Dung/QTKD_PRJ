using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

/// <summary>
/// Dịch vụ chọn người xử lý duy nhất cho từng bước phê duyệt (TASK-67).
/// Hỗ trợ cả 2 chế độ: người cụ thể (<see cref="AssigneeType.User"/>) và
/// vai trò + phòng ban (<see cref="AssigneeType.RoleInDepartment"/>) theo nguyên tắc ít bước Pending nhất.
/// </summary>
public interface IWorkflowAssigneeResolver
{
    /// <summary>
    /// Đếm số bước đang ở trạng thái <see cref="WorkflowStepStatus.Pending"/> của từng người dùng trong hệ thống.
    /// </summary>
    Task<Dictionary<Guid, int>> LoadPendingCountsAsync(CancellationToken ct = default);

    /// <summary>
    /// Chọn đúng MỘT người xử lý đang hoạt động cho bước cấu hình <paramref name="stepDef"/>.
    /// Ném <see cref="UnprocessableEntityException"/> (422) nếu không có nhân sự phù hợp.
    /// </summary>
    Task<Guid> ResolveAssigneeUserIdAsync(
        WorkflowStepDefinition stepDef,
        Dictionary<Guid, int>? pendingCounts = null,
        IReadOnlyDictionary<Guid, DirectoryUserSummary>? directUsersById = null,
        CancellationToken ct = default);
}

public sealed class WorkflowAssigneeResolver : IWorkflowAssigneeResolver
{
    private readonly WorkflowDbContext _dbContext;
    private readonly IUserDirectoryLookup? _userDirectoryLookup;

    public WorkflowAssigneeResolver(
        WorkflowDbContext dbContext,
        IUserDirectoryLookup? userDirectoryLookup = null)
    {
        _dbContext = dbContext;
        _userDirectoryLookup = userDirectoryLookup;
    }

    public async Task<Dictionary<Guid, int>> LoadPendingCountsAsync(CancellationToken ct = default)
    {
        return await _dbContext.WorkflowStepInstances
            .AsNoTracking()
            .Where(s => s.Status == WorkflowStepStatus.Pending)
            .GroupBy(s => s.AssigneeUserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);
    }

    public async Task<Guid> ResolveAssigneeUserIdAsync(
        WorkflowStepDefinition stepDef,
        Dictionary<Guid, int>? pendingCounts = null,
        IReadOnlyDictionary<Guid, DirectoryUserSummary>? directUsersById = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stepDef);

        if (stepDef.AssigneeType == AssigneeType.User)
        {
            return await ResolveDirectUserAsync(stepDef, directUsersById, ct);
        }

        if (!stepDef.AssigneeRoleId.HasValue
            || stepDef.AssigneeRoleId.Value == Guid.Empty
            || !stepDef.AssigneeDepartmentId.HasValue
            || stepDef.AssigneeDepartmentId.Value == Guid.Empty
            || _userDirectoryLookup == null)
        {
            throw new UnprocessableEntityException(
                $"Bước duyệt '{stepDef.Name}' thiếu cấu hình vai trò/phòng ban hoặc dịch vụ tra cứu nhân sự.",
                [$"Không thể phân công người duyệt cho bước {stepDef.StepOrder}."]);
        }

        var roleId = stepDef.AssigneeRoleId.Value;
        var departmentId = stepDef.AssigneeDepartmentId.Value;

        var rawCandidates = await _userDirectoryLookup.GetActiveUsersByRoleAndDepartmentAsync(
            roleId,
            departmentId,
            ct);

        // Lọc lại IsActive phòng trường hợp implementation/mock trả về bản ghi đã bị khóa
        var activeCandidates = rawCandidates
            .Where(u => u.IsActive)
            .ToList();

        if (activeCandidates.Count == 0)
        {
            var (roleName, departmentName) = await _userDirectoryLookup.GetRoleAndDepartmentNamesAsync(
                roleId,
                departmentId,
                ct);

            var roleDisplay = string.IsNullOrWhiteSpace(roleName) ? roleId.ToString("D") : roleName;
            var departmentDisplay = string.IsNullOrWhiteSpace(departmentName) ? departmentId.ToString("D") : departmentName;

            throw new UnprocessableEntityException(
                $"Bước duyệt '{stepDef.Name}' không thể giao việc vì thiếu nhân sự đang hoạt động cho vai trò '{roleDisplay}' tại phòng ban '{departmentDisplay}'.",
                [$"Thiếu người xử lý active thuộc vai trò '{roleDisplay}' và phòng ban '{departmentDisplay}' (RoleId={roleId:D}, DepartmentId={departmentId:D})."]);
        }

        if (activeCandidates.Count == 1)
        {
            return activeCandidates[0].Id;
        }

        var effectivePendingCounts = pendingCounts ?? await LoadPendingCountsAsync(ct);

        // Chọn người có ít bước Pending nhất; bằng nhau thì chọn theo tên đăng nhập (A -> Z)
        var chosen = activeCandidates
            .OrderBy(u => effectivePendingCounts.GetValueOrDefault(u.Id, 0))
            .ThenBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .First();

        return chosen.Id;
    }

    private async Task<Guid> ResolveDirectUserAsync(
        WorkflowStepDefinition stepDef,
        IReadOnlyDictionary<Guid, DirectoryUserSummary>? directUsersById,
        CancellationToken ct)
    {
        if (!stepDef.AssigneeUserId.HasValue || stepDef.AssigneeUserId.Value == Guid.Empty)
        {
            throw new UnprocessableEntityException(
                $"Bước duyệt '{stepDef.Name}' chưa chỉ định người duyệt cụ thể.",
                [$"AssigneeUserId của bước {stepDef.StepOrder} đang trống."]);
        }

        var targetUserId = stepDef.AssigneeUserId.Value;
        if (_userDirectoryLookup == null)
        {
            return targetUserId;
        }

        DirectoryUserSummary? directUser = null;
        if (directUsersById == null || !directUsersById.TryGetValue(targetUserId, out directUser))
        {
            var fetched = await _userDirectoryLookup.GetUsersByIdsAsync([targetUserId], ct);
            fetched.TryGetValue(targetUserId, out directUser);
        }

        if (directUser == null || !directUser.IsActive)
        {
            throw new UnprocessableEntityException(
                $"Người duyệt được chỉ định cho bước '{stepDef.Name}' không tồn tại hoặc đang bị khóa.",
                [$"AssigneeUserId={targetUserId:D} không hợp lệ hoặc không còn hoạt động."]);
        }

        return targetUserId;
    }
}
