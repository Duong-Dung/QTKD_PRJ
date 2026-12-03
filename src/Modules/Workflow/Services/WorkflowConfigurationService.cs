using Microsoft.EntityFrameworkCore;
using Npgsql;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Workflow.DTOs;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.Modules.Workflow.Services;

public class WorkflowConfigurationService(WorkflowDbContext db, IdentityDbContext identity)
{
    public async Task<IReadOnlyList<WorkflowDefinitionDto>> ListAsync(CancellationToken ct)
    {
        // The editor displays one current configuration per code, including inactive drafts.
        var definitions = await db.WorkflowDefinitions.AsNoTracking().Include(x => x.Steps)
            .Where(x => !db.WorkflowDefinitions.Any(y => y.Code == x.Code && y.Version > x.Version))
            .OrderBy(x => x.Code).ToListAsync(ct);
        var result = new List<WorkflowDefinitionDto>();
        foreach (var definition in definitions) result.Add(await MapAsync(definition, ct));
        return result;
    }

    public async Task<WorkflowDefinitionDto> GetAsync(Guid id, CancellationToken ct) =>
        await MapAsync(await FindAsync(id, ct), ct);

    public async Task<int> CountAsync(AssigneeCountQuery query, CancellationToken ct)
    {
        ValidateAssignee(query.AssigneeType, query.UserId, query.RoleId, query.DepartmentId);
        return await CountCoreAsync(query.AssigneeType!.Value, query.UserId, query.RoleId, query.DepartmentId, ct);
    }

    private Task<int> CountCoreAsync(AssigneeType type, Guid? userId, Guid? roleId, Guid? departmentId, CancellationToken ct)
    {
        var users = identity.Users.AsNoTracking().Where(x => x.IsActive);
        return type == AssigneeType.User
            ? users.CountAsync(x => x.Id == userId, ct)
            : users.CountAsync(x => x.DepartmentId == departmentId && x.Department!.IsActive
                && x.UserRoles.Any(r => r.RoleId == roleId), ct);
    }

    public async Task<WorkflowDefinitionDto> SaveAsync(Guid? id, WorkflowDefinitionRequest request, Guid actorId, CancellationToken ct)
    {
        var old = id.HasValue ? await FindAsync(id.Value, ct) : null;
        await ValidateAsync(id, request, old, ct);
        if (old != null && (request.Version != old.Version ||
            await db.WorkflowDefinitions.AnyAsync(x => x.Code == old.Code && x.Version > old.Version, ct)))
            throw new ConflictException("Quy trình đã có phiên bản mới. Vui lòng tải lại danh sách.");
        if (old?.Version == int.MaxValue)
            throw new ConflictException("Quy trình đã đạt giới hạn số phiên bản; hãy tạo quy trình mới.");
        if (old == null && await db.WorkflowDefinitions.AnyAsync(x => x.Code == request.Code.Trim(), ct))
            throw new ConflictException("Mã quy trình đã tồn tại.");
        if (request.IsActive && await db.WorkflowDefinitions.AnyAsync(x => x.IsActive &&
            x.EntityType == request.EntityType && (!id.HasValue || x.Id != id.Value), ct))
            throw new ConflictException("Loại hồ sơ đã có một quy trình đang áp dụng.");

        var definition = new WorkflowDefinition
        {
            Code = request.Code.Trim(), Name = request.Name.Trim(), EntityType = request.EntityType!.Value,
            Version = old == null ? 1 : checked(old.Version + 1), IsActive = request.IsActive, CreatedBy = actorId,
            Steps = request.Steps.Select(s => new WorkflowStepDefinition
            {
                StepOrder = s.StepOrder, Name = s.Name.Trim(), AssigneeType = s.AssigneeType,
                AssigneeUserId = s.AssigneeUserId, AssigneeRoleId = s.AssigneeRoleId,
                AssigneeDepartmentId = s.AssigneeDepartmentId, OnReject = s.OnReject, CreatedBy = actorId
            }).ToList()
        };

        // Deactivate before inserting the replacement: the partial unique index is immediate.
        // Both saves are atomic on PostgreSQL. Old steps/instances are never rewritten or deleted.
        await using var transaction = db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL"
            ? await db.Database.BeginTransactionAsync(ct) : null;
        try
        {
            if (old != null)
            {
                old.IsActive = false;
                old.UpdatedBy = actorId;
                old.UpdatedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            db.WorkflowDefinitions.Add(definition);
            await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ConflictException("Quy trình đã được người khác cập nhật. Vui lòng tải lại.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ConflictException("Mã/phiên bản quy trình bị trùng hoặc loại hồ sơ đã có quy trình đang áp dụng.");
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            throw new ConflictException("Danh mục người duyệt đã thay đổi. Vui lòng tải lại cấu hình.");
        }
        return await MapAsync(definition, ct);
    }

    private async Task ValidateAsync(Guid? id, WorkflowDefinitionRequest r, WorkflowDefinition? old, CancellationToken ct)
    {
        if (r.Id.HasValue && r.Id != id) Invalid("id", "ID trong request không khớp URL.");
        if (string.IsNullOrWhiteSpace(r.Code) || r.Code.Trim().Length > 50) Invalid("code", "Mã quy trình bắt buộc, tối đa 50 ký tự.");
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 150) Invalid("name", "Tên quy trình bắt buộc, tối đa 150 ký tự.");
        if (r.EntityType == null || !Enum.IsDefined(r.EntityType.Value)) Invalid("entityType", "Loại hồ sơ không hợp lệ.");
        if (r.Version < 1 || (old == null && r.Version != 1)) Invalid("version", "Quy trình mới bắt đầu ở phiên bản 1.");
        if (old != null && (r.Code.Trim() != old.Code || r.EntityType != old.EntityType))
            Invalid("code", "Không đổi mã hoặc loại hồ sơ của chuỗi phiên bản; hãy tạo quy trình mới.");
        if (r.Steps == null || r.Steps.Count == 0 || r.Steps.Any(s => s == null)) Invalid("steps", "Quy trình cần ít nhất một bước hợp lệ.");
        if (!r.Steps!.Select(s => s.StepOrder).Order().SequenceEqual(Enumerable.Range(1, r.Steps.Count)))
            Invalid("steps", "Thứ tự bước phải liên tiếp từ 1, không trùng hoặc bỏ số.");
        var suppliedIds = r.Steps.Where(s => s.Id.HasValue).Select(s => s.Id!.Value).ToList();
        if (suppliedIds.Distinct().Count() != suppliedIds.Count || suppliedIds.Any(stepId => old == null || !old.Steps.Any(s => s.Id == stepId)))
            Invalid("steps", "ID bước bị trùng hoặc không thuộc phiên bản đang sửa.");
        var missingAssignees = new Dictionary<string, string[]>();
        for (var index = 0; index < r.Steps.Count; index++)
        {
            var step = r.Steps[index];
            var field = $"steps[{index}]";
            if (string.IsNullOrWhiteSpace(step.Name) || step.Name.Trim().Length > 150) Invalid("steps", "Tên bước bắt buộc, tối đa 150 ký tự.");
            var label = $"Bước {step.StepOrder} ('{step.Name.Trim()}')";
            if (!Enum.IsDefined(step.OnReject)) Invalid("onReject", "Hành động từ chối không hợp lệ.");
            ValidateAssignee(step.AssigneeType, step.AssigneeUserId, step.AssigneeRoleId, step.AssigneeDepartmentId);
            if (step.AssigneeType == AssigneeType.RoleInDepartment)
            {
                // Roles have no IsActive field in the current Identity schema.
                if (!await identity.Roles.AnyAsync(x => x.Id == step.AssigneeRoleId, ct))
                    Invalid(field + ".assigneeRoleId", label + ": vai trò không tồn tại.");
                if (!await identity.Departments.AnyAsync(x => x.Id == step.AssigneeDepartmentId && x.IsActive, ct))
                    Invalid(field + ".assigneeDepartmentId", label + ": phòng ban không tồn tại hoặc đã ngừng hoạt động.");
            }
            if (await CountCoreAsync(step.AssigneeType, step.AssigneeUserId, step.AssigneeRoleId, step.AssigneeDepartmentId, ct) == 0)
                missingAssignees[field + ".assignee"] = [label + ": không có người duyệt phù hợp (count = 0)."];
        }
        if (missingAssignees.Count > 0)
            throw new ValidationAppException(missingAssignees, string.Join(" ", missingAssignees.Values.SelectMany(x => x)));
    }

    private static void ValidateAssignee(AssigneeType? type, Guid? user, Guid? role, Guid? department)
    {
        var valid = type switch
        {
            AssigneeType.User => user.HasValue && user != Guid.Empty && role == null && department == null,
            AssigneeType.RoleInDepartment => user == null && role.HasValue && role != Guid.Empty && department.HasValue && department != Guid.Empty,
            _ => false
        };
        if (!valid) Invalid("assigneeType", "Chọn một người cụ thể hoặc đầy đủ vai trò + phòng ban, không kết hợp cả hai.");
    }

    private async Task<WorkflowDefinition> FindAsync(Guid id, CancellationToken ct) =>
        await db.WorkflowDefinitions.Include(x => x.Steps).SingleOrDefaultAsync(x => x.Id == id, ct)
        ?? throw new NotFoundException("quy trình", id);

    private async Task<WorkflowDefinitionDto> MapAsync(WorkflowDefinition definition, CancellationToken ct)
    {
        var steps = definition.Steps.OrderBy(x => x.StepOrder).ToList();
        var warnings = new List<WorkflowConfigurationWarning>();
        foreach (var step in steps)
            if (await CountCoreAsync(step.AssigneeType, step.AssigneeUserId, step.AssigneeRoleId, step.AssigneeDepartmentId, ct) == 0)
                warnings.Add(new(step.StepOrder, "Chưa có người duyệt phù hợp cho bước này."));
        return new(definition.Id, definition.Code, definition.EntityType, definition.Name, definition.Version,
            definition.IsActive, steps.Select(s => new WorkflowStepDto(s.Id, s.StepOrder, s.Name, s.AssigneeType,
                s.AssigneeUserId, s.AssigneeRoleId, s.AssigneeDepartmentId, s.OnReject)).ToList(), warnings);
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Invalid(string field, string message) => throw new ValidationAppException(field, message);
}
