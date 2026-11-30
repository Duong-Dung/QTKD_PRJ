using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Constants;
using Qtkd.Modules.Identity.DTOs;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;

namespace Qtkd.Modules.Identity.Services;

public interface IUserService
{
    Task<UserDto> CreateUserAsync(CreateUserRequest request, Guid currentUserId, CancellationToken ct = default);
    Task<UserDto> UpdateUserStatusAsync(Guid targetUserId, UpdateUserStatusRequest request, Guid currentUserId, CancellationToken ct = default);
    Task<UserDto> ChangeDepartmentAsync(Guid targetUserId, ChangeDepartmentRequest request, Guid currentUserId, CancellationToken ct = default);
    Task<UserDto> UpdateUserRolesAsync(Guid targetUserId, UpdateUserRolesRequest request, Guid currentUserId, CancellationToken ct = default);
    Task<UserDto> AssignRoleAsync(Guid targetUserId, string roleCode, Guid currentUserId, CancellationToken ct = default);
    Task<UserDto> RemoveRoleAsync(Guid targetUserId, string roleCode, Guid currentUserId, CancellationToken ct = default);
    Task<UserDto> GetUserByIdAsync(Guid userId, CancellationToken ct = default);
    Task<IReadOnlyList<UserDto>> GetUsersAsync(UserFilterQuery? query = null, CancellationToken ct = default);
}

/// <summary>
/// Dịch vụ quản trị tài khoản người dùng, phòng ban và phân bổ vai trò (TASK-37).
/// </summary>
public class UserService : IUserService
{
    private readonly IdentityDbContext _context;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ILogger<UserService> _logger;

    public const string DefaultTemporaryPassword = "Password123!";

    public UserService(
        IdentityDbContext context,
        IPasswordHasher passwordHasher,
        ILogger<UserService> logger)
    {
        _context = context;
        _passwordHasher = passwordHasher;
        _logger = logger;
    }

    /// <summary>
    /// Tạo mới người dùng với mật khẩu tạm được băm theo chuẩn BCrypt (TASK-37).
    /// </summary>
    public async Task<UserDto> CreateUserAsync(CreateUserRequest request, Guid currentUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var username = request.Username.Trim();
        var email = request.Email.Trim().ToLowerInvariant();
        var fullName = request.FullName.Trim();

        // 1. Kiểm tra tính duy nhất của Username
        var isUsernameTaken = await _context.Users
            .AnyAsync(u => u.Username.ToLower() == username.ToLower(), ct);

        if (isUsernameTaken)
        {
            _logger.LogWarning("Tạo người dùng thất bại: Tên đăng nhập '{Username}' đã tồn tại.", username);
            throw new ConflictException($"Tên đăng nhập '{username}' đã được sử dụng trong hệ thống.");
        }

        // 2. Kiểm tra tính duy nhất của Email
        var isEmailTaken = await _context.Users
            .AnyAsync(u => u.Email.ToLower() == email, ct);

        if (isEmailTaken)
        {
            _logger.LogWarning("Tạo người dùng thất bại: Email '{Email}' đã tồn tại.", email);
            throw new ConflictException($"Địa chỉ email '{email}' đã được đăng ký bởi người dùng khác.");
        }

        // 3. Kiểm tra phòng ban hợp lệ
        var department = await _context.Departments
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, ct);

        if (department == null)
        {
            throw new NotFoundException("Phòng ban", request.DepartmentId);
        }

        if (!department.IsActive)
        {
            throw new ValidationAppException("departmentId", "Phòng ban được chọn hiện đang tạm ngưng hoạt động.");
        }

        // 4. Kiểm tra và gán vai trò
        var requestedRoleCodes = (request.RoleCodes == null || request.RoleCodes.Count == 0)
            ? [RoleConstants.Staff]
            : request.RoleCodes.Select(r => r.Trim().ToUpperInvariant()).Distinct().ToList();

        var existingRoles = await _context.Roles
            .Where(r => requestedRoleCodes.Contains(r.Code.ToUpper()))
            .ToListAsync(ct);

        var existingCodes = existingRoles.Select(r => r.Code.ToUpper()).ToHashSet();
        var invalidCodes = requestedRoleCodes.Where(c => !existingCodes.Contains(c)).ToList();

        if (invalidCodes.Count > 0)
        {
            throw new ValidationAppException("roleCodes", $"Mã vai trò không tồn tại trong hệ thống: {string.Join(", ", invalidCodes)}");
        }

        // 5. Băm mật khẩu tạm theo thuật toán đang dùng (BCrypt)
        var rawPassword = string.IsNullOrWhiteSpace(request.TemporaryPassword)
            ? DefaultTemporaryPassword
            : request.TemporaryPassword.Trim();

        var passwordHash = _passwordHasher.HashPassword(rawPassword);

        // 6. Khởi tạo thực thể User
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Username = username,
            PasswordHash = passwordHash,
            FullName = fullName,
            Email = email,
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            DepartmentId = department.Id,
            IsActive = true,
            CreatedBy = currentUserId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        foreach (var role in existingRoles)
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = role.Id
            });
        }

        _context.Users.Add(user);
        await _context.SaveChangesAsync(ct);

        _logger.LogInformation("Quản trị viên '{AdminId}' đã tạo thành công người dùng mới '{Username}' (ID: {UserId}) với {RoleCount} vai trò.",
            currentUserId, user.Username, user.Id, existingRoles.Count);

        return await GetUserByIdAsync(user.Id, ct);
    }

    /// <summary>
    /// Khóa hoặc mở khóa tài khoản người dùng; không cho phép tự khóa chính mình (TASK-37).
    /// </summary>
    public async Task<UserDto> UpdateUserStatusAsync(Guid targetUserId, UpdateUserStatusRequest request, Guid currentUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Ràng buộc bảo mật cốt lõi: Không cho phép tự khóa tài khoản của chính mình
        if (currentUserId == targetUserId && !request.IsActive)
        {
            _logger.LogWarning("Thao tác bị từ chối: Quản trị viên '{UserId}' cố gắng tự khóa tài khoản của chính mình.", currentUserId);
            throw new ConflictException("Không thể tự khóa tài khoản của chính mình. Vui lòng liên hệ một quản trị viên khác.");
        }

        var user = await _context.Users
            .Include(u => u.Department)
            .FirstOrDefaultAsync(u => u.Id == targetUserId, ct);

        if (user == null)
        {
            throw new NotFoundException("Người dùng", targetUserId);
        }

        if (user.IsActive == request.IsActive)
        {
            return await GetUserByIdAsync(user.Id, ct);
        }

        user.IsActive = request.IsActive;
        user.UpdatedBy = currentUserId;
        user.UpdatedAt = DateTimeOffset.UtcNow;

        // Nếu khóa tài khoản: Lập tức thu hồi (Revoke) tất cả Refresh Token đang còn hạn để chấm dứt phiên làm việc
        if (!request.IsActive)
        {
            var activeTokens = await _context.RefreshTokens
                .Where(rt => rt.UserId == targetUserId && rt.RevokedAt == null && rt.ExpiresAt > DateTimeOffset.UtcNow)
                .ToListAsync(ct);

            foreach (var token in activeTokens)
            {
                token.RevokedAt = DateTimeOffset.UtcNow;
            }

            _logger.LogWarning("Tài khoản '{Username}' (ID: {UserId}) đã bị khóa bởi quản trị viên '{AdminId}'. Lý do: '{Reason}'. Đã thu hồi {RevokedCount} refresh token.",
                user.Username, user.Id, currentUserId, request.Reason ?? "Không có lý do", activeTokens.Count);
        }
        else
        {
            _logger.LogInformation("Tài khoản '{Username}' (ID: {UserId}) đã được mở khóa bởi quản trị viên '{AdminId}'.",
                user.Username, user.Id, currentUserId);
        }

        await _context.SaveChangesAsync(ct);
        return await GetUserByIdAsync(user.Id, ct);
    }

    /// <summary>
    /// Điều chuyển người dùng sang phòng ban mới (TASK-37).
    /// </summary>
    public async Task<UserDto> ChangeDepartmentAsync(Guid targetUserId, ChangeDepartmentRequest request, Guid currentUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _context.Users.FirstOrDefaultAsync(u => u.Id == targetUserId, ct);
        if (user == null)
        {
            throw new NotFoundException("Người dùng", targetUserId);
        }

        var department = await _context.Departments.FirstOrDefaultAsync(d => d.Id == request.DepartmentId, ct);
        if (department == null)
        {
            throw new NotFoundException("Phòng ban", request.DepartmentId);
        }

        if (!department.IsActive)
        {
            throw new ValidationAppException("departmentId", "Phòng ban mới hiện đang tạm ngưng hoạt động.");
        }

        if (user.DepartmentId == request.DepartmentId)
        {
            return await GetUserByIdAsync(user.Id, ct);
        }

        var oldDeptId = user.DepartmentId;
        user.DepartmentId = request.DepartmentId;
        user.UpdatedBy = currentUserId;
        user.UpdatedAt = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(ct);

        _logger.LogInformation("Đã chuyển phòng ban cho người dùng '{Username}': từ {OldDeptId} sang {NewDeptId} bởi '{AdminId}'.",
            user.Username, oldDeptId, request.DepartmentId, currentUserId);

        return await GetUserByIdAsync(user.Id, ct);
    }

    /// <summary>
    /// Đồng bộ / Cập nhật toàn bộ vai trò cho người dùng (TASK-37).
    /// </summary>
    public async Task<UserDto> UpdateUserRolesAsync(Guid targetUserId, UpdateUserRolesRequest request, Guid currentUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == targetUserId, ct);

        if (user == null)
        {
            throw new NotFoundException("Người dùng", targetUserId);
        }

        var requestedRoleCodes = request.RoleCodes
            .Select(r => r.Trim().ToUpperInvariant())
            .Distinct()
            .ToList();

        if (requestedRoleCodes.Count == 0)
        {
            throw new ValidationAppException("roleCodes", "Người dùng phải có ít nhất một vai trò hợp lệ.");
        }

        var existingRoles = await _context.Roles
            .Where(r => requestedRoleCodes.Contains(r.Code.ToUpper()))
            .ToListAsync(ct);

        var existingCodes = existingRoles.Select(r => r.Code.ToUpper()).ToHashSet();
        var invalidCodes = requestedRoleCodes.Where(c => !existingCodes.Contains(c)).ToList();

        if (invalidCodes.Count > 0)
        {
            throw new ValidationAppException("roleCodes", $"Mã vai trò không tồn tại trong hệ thống: {string.Join(", ", invalidCodes)}");
        }

        // Chống tự tước quyền: Nếu Admin đang sửa vai trò của chính mình và bỏ ADMIN, kiểm tra xem còn Admin nào khác không
        var isCallerAdmin = user.UserRoles.Any(ur => ur.Role?.Code == RoleConstants.Admin);
        var willRemainAdmin = requestedRoleCodes.Contains(RoleConstants.Admin);

        if (currentUserId == targetUserId && isCallerAdmin && !willRemainAdmin)
        {
            var adminRole = await _context.Roles.FirstOrDefaultAsync(r => r.Code == RoleConstants.Admin, ct);
            var otherAdminCount = await _context.UserRoles
                .Where(ur => ur.RoleId == adminRole!.Id && ur.UserId != targetUserId && ur.User!.IsActive)
                .CountAsync(ct);

            if (otherAdminCount == 0)
            {
                throw new ConflictException("Không thể tự gỡ vai trò Quản trị viên (ADMIN) khi bạn là quản trị viên đang hoạt động duy nhất.");
            }
        }

        // Cập nhật quan hệ UserRoles
        user.UserRoles.Clear();
        foreach (var role in existingRoles)
        {
            user.UserRoles.Add(new UserRole
            {
                UserId = user.Id,
                RoleId = role.Id
            });
        }

        user.UpdatedBy = currentUserId;
        user.UpdatedAt = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(ct);

        _logger.LogInformation("Đã cập nhật danh sách vai trò cho '{Username}' thành: [{Roles}] bởi '{AdminId}'.",
            user.Username, string.Join(", ", requestedRoleCodes), currentUserId);

        return await GetUserByIdAsync(user.Id, ct);
    }

    /// <summary>
    /// Gán thêm một vai trò cho người dùng (TASK-37).
    /// </summary>
    public async Task<UserDto> AssignRoleAsync(Guid targetUserId, string roleCode, Guid currentUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(roleCode))
        {
            throw new ValidationAppException("roleCode", "Mã vai trò không được để trống.");
        }

        var normalizedCode = roleCode.Trim().ToUpperInvariant();

        var user = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == targetUserId, ct);

        if (user == null)
        {
            throw new NotFoundException("Người dùng", targetUserId);
        }

        var role = await _context.Roles
            .FirstOrDefaultAsync(r => r.Code.ToUpper() == normalizedCode, ct);

        if (role == null)
        {
            throw new NotFoundException("Vai trò", roleCode);
        }

        if (user.UserRoles.Any(ur => ur.RoleId == role.Id))
        {
            return await GetUserByIdAsync(user.Id, ct); // Đã có vai trò này
        }

        user.UserRoles.Add(new UserRole
        {
            UserId = user.Id,
            RoleId = role.Id
        });

        user.UpdatedBy = currentUserId;
        user.UpdatedAt = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(ct);

        _logger.LogInformation("Đã gán vai trò '{Role}' cho người dùng '{Username}' bởi '{AdminId}'.",
            role.Code, user.Username, currentUserId);

        return await GetUserByIdAsync(user.Id, ct);
    }

    /// <summary>
    /// Gỡ bỏ một vai trò khỏi người dùng (TASK-37).
    /// </summary>
    public async Task<UserDto> RemoveRoleAsync(Guid targetUserId, string roleCode, Guid currentUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(roleCode))
        {
            throw new ValidationAppException("roleCode", "Mã vai trò không được để trống.");
        }

        var normalizedCode = roleCode.Trim().ToUpperInvariant();

        var user = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == targetUserId, ct);

        if (user == null)
        {
            throw new NotFoundException("Người dùng", targetUserId);
        }

        var userRole = user.UserRoles
            .FirstOrDefault(ur => ur.Role != null && ur.Role.Code.ToUpper() == normalizedCode);

        if (userRole == null)
        {
            return await GetUserByIdAsync(user.Id, ct); // Người dùng vốn không có vai trò này
        }

        if (user.UserRoles.Count <= 1)
        {
            throw new ValidationAppException("roleCode", "Không thể gỡ vai trò duy nhất. Người dùng phải có ít nhất 1 vai trò.");
        }

        // Chống tự gỡ Admin duy nhất
        if (currentUserId == targetUserId && normalizedCode == RoleConstants.Admin)
        {
            var otherAdminCount = await _context.UserRoles
                .Where(ur => ur.RoleId == userRole.RoleId && ur.UserId != targetUserId && ur.User!.IsActive)
                .CountAsync(ct);

            if (otherAdminCount == 0)
            {
                throw new ConflictException("Không thể tự gỡ vai trò Quản trị viên (ADMIN) khi bạn là quản trị viên đang hoạt động duy nhất.");
            }
        }

        user.UserRoles.Remove(userRole);
        user.UpdatedBy = currentUserId;
        user.UpdatedAt = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(ct);

        _logger.LogInformation("Đã gỡ vai trò '{Role}' khỏi người dùng '{Username}' bởi '{AdminId}'.",
            normalizedCode, user.Username, currentUserId);

        return await GetUserByIdAsync(user.Id, ct);
    }

    /// <summary>
    /// Lấy thông tin chi tiết một người dùng theo ID (TASK-37).
    /// </summary>
    public async Task<UserDto> GetUserByIdAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _context.Users
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role!)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission!)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (user == null)
        {
            throw new NotFoundException("Người dùng", userId);
        }

        var roles = user.UserRoles
            .Where(ur => ur.Role != null)
            .Select(ur => ur.Role!.Code)
            .Distinct()
            .ToList();

        var permissions = user.UserRoles
            .Where(ur => ur.Role != null)
            .SelectMany(ur => ur.Role!.RolePermissions)
            .Where(rp => rp.Permission != null)
            .Select(rp => rp.Permission!.Code)
            .Distinct()
            .ToList();

        return MapToDto(user, roles, permissions);
    }

    /// <summary>
    /// Lấy danh sách người dùng có hỗ trợ tìm kiếm và lọc đa tiêu chí (TASK-37 / TASK-38).
    /// </summary>
    public async Task<IReadOnlyList<UserDto>> GetUsersAsync(UserFilterQuery? query = null, CancellationToken ct = default)
    {
        var usersQuery = _context.Users
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role!)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission!)
            .AsQueryable();

        if (query != null)
        {
            if (!string.IsNullOrWhiteSpace(query.SearchTerm))
            {
                var search = query.SearchTerm.Trim().ToLower();
                usersQuery = usersQuery.Where(u =>
                    u.FullName.ToLower().Contains(search) ||
                    u.Username.ToLower().Contains(search) ||
                    u.Email.ToLower().Contains(search) ||
                    (u.Phone != null && u.Phone.Contains(search)));
            }

            if (query.DepartmentId.HasValue)
            {
                usersQuery = usersQuery.Where(u => u.DepartmentId == query.DepartmentId.Value);
            }

            if (query.IsActive.HasValue)
            {
                usersQuery = usersQuery.Where(u => u.IsActive == query.IsActive.Value);
            }

            if (!string.IsNullOrWhiteSpace(query.RoleCode))
            {
                var roleCode = query.RoleCode.Trim().ToUpper();
                usersQuery = usersQuery.Where(u =>
                    u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code.ToUpper() == roleCode));
            }
        }

        var users = await usersQuery
            .OrderBy(u => u.FullName)
            .ThenBy(u => u.Username)
            .ToListAsync(ct);

        return users.Select(u =>
        {
            var roles = u.UserRoles
                .Where(ur => ur.Role != null)
                .Select(ur => ur.Role!.Code)
                .Distinct()
                .ToList();

            var permissions = u.UserRoles
                .Where(ur => ur.Role != null)
                .SelectMany(ur => ur.Role!.RolePermissions)
                .Where(rp => rp.Permission != null)
                .Select(rp => rp.Permission!.Code)
                .Distinct()
                .ToList();

            return MapToDto(u, roles, permissions);
        }).ToList();
    }

    private static UserDto MapToDto(User user, IReadOnlyList<string> roles, IReadOnlyList<string> permissions)
    {
        return new UserDto
        {
            Id = user.Id,
            Username = user.Username,
            FullName = user.FullName,
            Email = user.Email,
            Phone = user.Phone,
            IsActive = user.IsActive,
            CreatedAt = user.CreatedAt,
            LastLoginAt = user.LastLoginAt,
            Department = user.Department == null ? null : new DepartmentDto
            {
                Id = user.Department.Id,
                Code = user.Department.Code,
                Name = user.Department.Name
            },
            Roles = roles,
            Permissions = permissions
        };
    }
}
