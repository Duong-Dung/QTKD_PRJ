using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Identity.Persistence;

namespace Qtkd.Modules.Identity.Services;

public sealed class UserDirectoryLookup : IUserDirectoryLookup
{
    private readonly IdentityDbContext _dbContext;

    public UserDirectoryLookup(IdentityDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<DirectoryUserSummary>> GetActiveUsersByRoleAndDepartmentAsync(
        Guid roleId,
        Guid departmentId,
        CancellationToken ct = default)
    {
        var users = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.IsActive
                        && u.DepartmentId == departmentId
                        && u.UserRoles.Any(ur => ur.RoleId == roleId))
            .OrderBy(u => u.Username)
            .Select(u => new DirectoryUserSummary(
                u.Id,
                u.Username,
                u.FullName,
                u.DepartmentId,
                u.UserRoles.Select(ur => ur.RoleId).ToList(),
                u.IsActive))
            .ToListAsync(ct);

        return users;
    }

    public async Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
        IEnumerable<Guid> userIds,
        CancellationToken ct = default)
    {
        var ids = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, DirectoryUserSummary>();
        }

        var users = await _dbContext.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new DirectoryUserSummary(
                u.Id,
                u.Username,
                u.FullName,
                u.DepartmentId,
                u.UserRoles.Select(ur => ur.RoleId).ToList(),
                u.IsActive))
            .ToListAsync(ct);

        return users.ToDictionary(u => u.Id);
    }

    public async Task<Guid?> ResolveValidActorOrDefaultAsync(
        Guid? preferredUserId,
        CancellationToken ct = default)
    {
        if (preferredUserId.HasValue && preferredUserId.Value != Guid.Empty)
        {
            var exists = await _dbContext.Users
                .AsNoTracking()
                .AnyAsync(u => u.Id == preferredUserId.Value && u.IsActive, ct);
            if (!exists)
            {
                throw new UnprocessableEntityException(
                    $"Người dùng với mã định danh '{preferredUserId.Value}' không tồn tại hoặc đang bị vô hiệu hóa.");
            }

            return preferredUserId.Value;
        }

        var fallbackUserId = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.Username == "nv_kinhdoanh" ? 0 : 1)
            .ThenBy(u => u.Username)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(ct);

        if (!fallbackUserId.HasValue)
        {
            throw new UnprocessableEntityException(
                "Hệ thống chưa có người dùng hoạt động để gán người phụ trách hoặc người thực hiện.");
        }

        return fallbackUserId;
    }

    public async Task<(string? RoleName, string? DepartmentName)> GetRoleAndDepartmentNamesAsync(
        Guid roleId,
        Guid departmentId,
        CancellationToken ct = default)
    {
        var roleName = await _dbContext.Roles
            .AsNoTracking()
            .Where(r => r.Id == roleId)
            .Select(r => string.IsNullOrWhiteSpace(r.Name) ? r.Code : $"{r.Name} ({r.Code})")
            .FirstOrDefaultAsync(ct);

        var departmentName = await _dbContext.Departments
            .AsNoTracking()
            .Where(d => d.Id == departmentId)
            .Select(d => string.IsNullOrWhiteSpace(d.Name) ? d.Code : $"{d.Name} ({d.Code})")
            .FirstOrDefaultAsync(ct);

        return (roleName, departmentName);
    }
}
