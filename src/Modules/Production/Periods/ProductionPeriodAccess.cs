using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Persistence;

namespace Qtkd.Modules.Production.Periods;

public class ProductionPeriodAccess(IdentityDbContext identity)
{
    public async Task EnsureAsync(Guid actorId, bool unlock, CancellationToken ct)
    {
        var permission = unlock ? "production.unlock" : "production.manage";
        var allowed = await identity.Users.AnyAsync(u => u.Id == actorId && u.IsActive
            && u.Department != null && u.Department.IsActive
            && (unlock || u.Department.Code == "KT")
            && u.UserRoles.Any(ur => ur.Role!.RolePermissions.Any(rp => rp.Permission!.Code == permission)), ct);
        if (!allowed) throw new ForbiddenException(unlock
            ? "Cần quyền production.unlock để mở khóa kỳ."
            : "Chỉ phòng Khai thác có quyền production.manage được quản lý kỳ.");
    }
}
