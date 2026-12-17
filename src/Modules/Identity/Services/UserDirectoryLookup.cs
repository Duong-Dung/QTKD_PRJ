using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Contracts;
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
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
            .Where(u =>
                u.IsActive
                && u.DepartmentId == departmentId
                && u.UserRoles.Any(ur => ur.RoleId == roleId))
            .OrderBy(u => u.FullName)
            .ToListAsync(ct);

        return users.Select(MapSummary).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, DirectoryUserSummary>> GetUsersByIdsAsync(
        IEnumerable<Guid> userIds,
        CancellationToken ct = default)
    {
        var idList = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (idList.Count == 0)
        {
            return new Dictionary<Guid, DirectoryUserSummary>();
        }

        var users = await _dbContext.Users
            .AsNoTracking()
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
            .Where(u => idList.Contains(u.Id))
            .ToListAsync(ct);

        return users.ToDictionary(u => u.Id, MapSummary);
    }

    public async Task<Guid?> ResolveValidActorOrDefaultAsync(Guid? preferredUserId, CancellationToken ct = default)
    {
        if (preferredUserId.HasValue && preferredUserId.Value != Guid.Empty)
        {
            var exists = await _dbContext.Users
                .AsNoTracking()
                .AnyAsync(u => u.Id == preferredUserId.Value && u.IsActive, ct);
            if (exists)
            {
                return preferredUserId.Value;
            }
        }

        return await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.CreatedAt)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(ct);
    }

    private static DirectoryUserSummary MapSummary(Entities.User u)
    {
        return new DirectoryUserSummary(
            u.Id,
            u.Username,
            u.FullName,
            u.DepartmentId,
            u.Department?.Code ?? string.Empty,
            u.UserRoles.Select(ur => ur.RoleId).ToList(),
            u.IsActive);
    }
}
