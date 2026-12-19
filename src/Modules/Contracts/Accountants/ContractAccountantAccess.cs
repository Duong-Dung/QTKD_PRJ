using Microsoft.EntityFrameworkCore;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Persistence;

namespace Qtkd.Modules.Contracts.Accountants;

public class ContractAccountantAccess(IdentityDbContext identity)
{
    public async Task EnsureCanAssignAsync(Guid actorId, CancellationToken ct)
    {
        var allowed = await identity.Users.AnyAsync(u => u.Id == actorId && u.IsActive
            && u.Department != null && u.Department.IsActive
            && u.UserRoles.Any(ur => ur.Role!.RolePermissions.Any(rp => rp.Permission!.Code == "contract.assign_accountant"))
            && (u.UserRoles.Any(ur => ur.Role!.Code == "ADMIN")
                || (u.Department.Code == "TCKT" && u.UserRoles.Any(ur => ur.Role!.Code == "MANAGER"))), ct);
        if (!allowed) throw new ForbiddenException("Chỉ Admin hoặc Quản lý Kế toán có quyền contract.assign_accountant được gán người phụ trách.");
    }

    public async Task EnsureEligibleAccountantAsync(Guid userId, CancellationToken ct)
    {
        var user = await identity.Users.AsNoTracking().Where(x => x.Id == userId)
            .Select(x => new { x.IsActive, DepartmentActive = x.Department != null && x.Department.IsActive,
                DepartmentCode = x.Department == null ? null : x.Department.Code }).SingleOrDefaultAsync(ct)
            ?? throw new NotFoundException("Người dùng", userId);
        if (!user.IsActive || !user.DepartmentActive || user.DepartmentCode != "TCKT")
            throw new ValidationAppException("paymentOwnerUserId", "Người phụ trách phải đang hoạt động và thuộc phòng Kế toán đang hoạt động (TCKT).");
    }
}
