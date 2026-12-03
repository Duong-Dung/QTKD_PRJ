using System.ComponentModel.DataAnnotations;

namespace Qtkd.Modules.Identity.DTOs;

/// <summary>
/// Yêu cầu tạo mới tài khoản người dùng (TASK-37).
/// </summary>
public class CreateUserRequest
{
    [Required(ErrorMessage = "Tên đăng nhập không được để trống.")]
    [StringLength(50, MinimumLength = 3, ErrorMessage = "Tên đăng nhập từ 3 đến 50 ký tự.")]
    [RegularExpression(@"^[a-zA-Z0-9_\.]+$", ErrorMessage = "Tên đăng nhập chỉ bao gồm chữ, số, dấu gạch dưới và dấu chấm.")]
    public string Username { get; set; } = string.Empty;

    [Required(ErrorMessage = "Họ và tên không được để trống.")]
    [StringLength(150, ErrorMessage = "Họ và tên tối đa 150 ký tự.")]
    public string FullName { get; set; } = string.Empty;

    [Required(ErrorMessage = "Email không được để trống.")]
    [EmailAddress(ErrorMessage = "Định dạng email không hợp lệ.")]
    [StringLength(150, ErrorMessage = "Email tối đa 150 ký tự.")]
    public string Email { get; set; } = string.Empty;

    [Phone(ErrorMessage = "Định dạng số điện thoại không hợp lệ.")]
    [StringLength(20, ErrorMessage = "Số điện thoại tối đa 20 ký tự.")]
    public string? Phone { get; set; }

    /// <summary>
    /// Mật khẩu tạm. Nếu để trống, hệ thống sẽ tự sinh mật khẩu tạm mặc định "Password123!".
    /// </summary>
    [StringLength(100, MinimumLength = 6, ErrorMessage = "Mật khẩu tạm tối thiểu 6 ký tự.")]
    public string? TemporaryPassword { get; set; }

    [Required(ErrorMessage = "Phòng ban không được để trống.")]
    public Guid DepartmentId { get; set; }

    /// <summary>
    /// Danh sách mã vai trò được gán (ADMIN, DIRECTOR, MANAGER, STAFF).
    /// Nếu để trống, mặc định gán vai trò STAFF.
    /// </summary>
    public List<string>? RoleCodes { get; set; }
}

/// <summary>
/// Yêu cầu khóa hoặc mở khóa tài khoản người dùng (TASK-37).
/// </summary>
public class UpdateUserStatusRequest
{
    [Required(ErrorMessage = "Trạng thái hoạt động không được để trống.")]
    public bool IsActive { get; set; }

    [StringLength(500, ErrorMessage = "Lý do tối đa 500 ký tự.")]
    public string? Reason { get; set; }
}

/// <summary>
/// Yêu cầu điều chuyển / đổi phòng ban cho người dùng (TASK-37).
/// </summary>
public class ChangeDepartmentRequest
{
    [Required(ErrorMessage = "Mã định danh phòng ban mới không được để trống.")]
    public Guid DepartmentId { get; set; }
}

/// <summary>
/// Yêu cầu đồng bộ / cập nhật toàn bộ vai trò cho người dùng (TASK-37).
/// </summary>
public class UpdateUserRolesRequest
{
    [Required(ErrorMessage = "Danh sách vai trò không được để trống.")]
    [MinLength(1, ErrorMessage = "Người dùng phải có ít nhất 1 vai trò.")]
    public List<string> RoleCodes { get; set; } = [];
}

/// <summary>
/// Yêu cầu gán thêm một vai trò cho người dùng (TASK-37).
/// </summary>
public class AssignRoleRequest
{
    [Required(ErrorMessage = "Mã vai trò không được để trống.")]
    public string RoleCode { get; set; } = string.Empty;
}

/// <summary>
/// Tham số tìm kiếm và lọc danh sách người dùng (TASK-37 / TASK-38).
/// </summary>
public class UserFilterQuery
{
    public string? SearchTerm { get; set; }
    public Guid? DepartmentId { get; set; }
    public bool? IsActive { get; set; }
    public string? RoleCode { get; set; }
}
