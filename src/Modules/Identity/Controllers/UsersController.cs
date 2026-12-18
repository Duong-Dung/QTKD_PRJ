using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Qtkd.BuildingBlocks.Exceptions;
using Qtkd.Modules.Identity.Constants;
using Qtkd.Modules.Identity.DTOs;
using Qtkd.Modules.Identity.Services;

namespace Qtkd.Modules.Identity.Controllers;

/// <summary>
/// Phân hệ Quản trị người dùng & Phân bổ vai trò (TASK-37).
/// Tất cả các thao tác thay đổi dữ liệu yêu cầu quyền 'users.manage' hoặc vai trò 'ADMIN'.
/// </summary>
[ApiController]
[Route("api/v1/identity/users")]
[Authorize]
[Tags("Users")]
public class UsersController : ControllerBase
{
    private readonly IUserService _userService;

    public UsersController(IUserService userService)
    {
        _userService = userService;
    }

    /// <summary>
    /// Lấy danh sách người dùng có hỗ trợ tìm kiếm và lọc đa tiêu chí (TASK-37 / TASK-38)
    /// </summary>
    /// <param name="query">Tiêu chí tìm kiếm (tên, email, username), phòng ban, vai trò, trạng thái</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Danh sách người dùng</returns>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<UserDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetList([FromQuery] UserFilterQuery query, CancellationToken ct)
    {
        EnsureCanViewUsers();
        var users = await _userService.GetUsersAsync(query, ct);
        return Ok(users);
    }

    /// <summary>
    /// Lấy thông tin chi tiết một người dùng theo ID (TASK-37)
    /// </summary>
    /// <param name="id">Mã định danh người dùng (UUID)</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Thông tin người dùng chi tiết</returns>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        EnsureCanViewUsers();
        var user = await _userService.GetUserByIdAsync(id, ct);
        return Ok(user);
    }

    /// <summary>
    /// Tạo mới tài khoản người dùng với mật khẩu tạm được băm theo chuẩn BCrypt (TASK-37)
    /// </summary>
    /// <param name="request">Thông tin tài khoản mới cần khởi tạo</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Tài khoản vừa được khởi tạo</returns>
    [HttpPost]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest request, CancellationToken ct)
    {
        EnsureUserManagePermission();
        var currentUserId = GetCurrentUserId();

        var created = await _userService.CreateUserAsync(request, currentUserId, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>
    /// Khóa hoặc mở khóa tài khoản người dùng; không cho phép tự khóa chính mình (TASK-37)
    /// </summary>
    /// <param name="id">Mã định danh người dùng cần khóa/mở khóa</param>
    /// <param name="request">Trạng thái IsActive mới và lý do</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Thông tin tài khoản sau cập nhật</returns>
    [HttpPut("{id:guid}/status")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateStatus(
        [FromRoute] Guid id,
        [FromBody] UpdateUserStatusRequest request,
        CancellationToken ct)
    {
        EnsureUserManagePermission();
        var currentUserId = GetCurrentUserId();

        var updated = await _userService.UpdateUserStatusAsync(id, request, currentUserId, ct);
        return Ok(updated);
    }

    /// <summary>
    /// Điều chuyển người dùng sang phòng ban mới (TASK-37)
    /// </summary>
    /// <param name="id">Mã định danh người dùng</param>
    /// <param name="request">Mã phòng ban mới</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Thông tin tài khoản sau khi chuyển phòng ban</returns>
    [HttpPut("{id:guid}/department")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ChangeDepartment(
        [FromRoute] Guid id,
        [FromBody] ChangeDepartmentRequest request,
        CancellationToken ct)
    {
        EnsureUserManagePermission();
        var currentUserId = GetCurrentUserId();

        var updated = await _userService.ChangeDepartmentAsync(id, request, currentUserId, ct);
        return Ok(updated);
    }

    /// <summary>
    /// Đồng bộ / Cập nhật toàn bộ danh sách vai trò cho người dùng (TASK-37)
    /// </summary>
    /// <param name="id">Mã định danh người dùng</param>
    /// <param name="request">Danh sách mã vai trò mới (RoleCodes)</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Thông tin tài khoản sau cập nhật vai trò</returns>
    [HttpPut("{id:guid}/roles")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateRoles(
        [FromRoute] Guid id,
        [FromBody] UpdateUserRolesRequest request,
        CancellationToken ct)
    {
        EnsureUserManagePermission();
        var currentUserId = GetCurrentUserId();

        var updated = await _userService.UpdateUserRolesAsync(id, request, currentUserId, ct);
        return Ok(updated);
    }

    /// <summary>
    /// Gán thêm một vai trò cho người dùng (TASK-37)
    /// </summary>
    /// <param name="id">Mã định danh người dùng</param>
    /// <param name="request">Mã vai trò cần gán</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Thông tin tài khoản sau khi gán vai trò</returns>
    [HttpPost("{id:guid}/roles")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AssignRole(
        [FromRoute] Guid id,
        [FromBody] AssignRoleRequest request,
        CancellationToken ct)
    {
        EnsureUserManagePermission();
        var currentUserId = GetCurrentUserId();

        var updated = await _userService.AssignRoleAsync(id, request.RoleCode, currentUserId, ct);
        return Ok(updated);
    }

    /// <summary>
    /// Gỡ bỏ một vai trò khỏi người dùng (TASK-37)
    /// </summary>
    /// <param name="id">Mã định danh người dùng</param>
    /// <param name="roleCode">Mã vai trò cần gỡ bỏ</param>
    /// <param name="ct">CancellationToken</param>
    /// <returns>Thông tin tài khoản sau khi gỡ vai trò</returns>
    [HttpDelete("{id:guid}/roles/{roleCode}")]
    [ProducesResponseType(typeof(UserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RemoveRole(
        [FromRoute] Guid id,
        [FromRoute] string roleCode,
        CancellationToken ct)
    {
        EnsureUserManagePermission();
        var currentUserId = GetCurrentUserId();

        var updated = await _userService.RemoveRoleAsync(id, roleCode, currentUserId, ct);
        return Ok(updated);
    }

    #region Private Security Helpers

    /// <summary>
    /// Kiểm tra người dùng có quyền quản trị tài khoản ('users.manage' hoặc vai trò 'ADMIN').
    /// Người không có quyền sẽ nhận ngay 403 Forbidden.
    /// </summary>
    private void EnsureUserManagePermission()
    {
        var hasPermission = User.HasClaim("permission", "users.manage")
            || User.HasClaim("permission", "user.manage")
            || User.IsInRole(RoleConstants.Admin);

        if (!hasPermission)
        {
            throw new ForbiddenException("Bạn không có quyền quản trị người dùng (yêu cầu quyền users.manage hoặc vai trò ADMIN).");
        }
    }

    /// <summary>
    /// Kiểm tra người dùng có quyền xem danh sách người dùng.
    /// </summary>
    private void EnsureCanViewUsers()
    {
        var canView = User.HasClaim("permission", "users.manage")
            || User.HasClaim("permission", "user.manage")
            || User.HasClaim("permission", "users.view")
            || User.IsInRole(RoleConstants.Admin)
            || User.IsInRole(RoleConstants.Manager)
            || User.IsInRole(RoleConstants.Director);

        if (!canView)
        {
            throw new ForbiddenException("Bạn không có quyền xem danh sách người dùng.");
        }
    }

    /// <summary>
    /// Lấy ID của người dùng đang thực hiện request từ JWT Token.
    /// </summary>
    private Guid GetCurrentUserId()
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (string.IsNullOrEmpty(userIdClaim) || !Guid.TryParse(userIdClaim, out var userId))
        {
            throw new UnauthorizedException("Phiên làm việc không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.");
        }
        return userId;
    }

    #endregion
}
