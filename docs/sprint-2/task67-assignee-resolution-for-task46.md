# Tài liệu Thiết kế & Bàn giao TASK-67: Chọn người xử lý khi giao bước duyệt (Hỗ trợ TASK-46)

Tài liệu này mô tả chi tiết phần đã triển khai của **TASK-67** để **Huy** nắm rõ dữ liệu, service có thể tái sử dụng và các ràng buộc cần tuân thủ khi triển khai **TASK-46 (API Duyệt / Từ chối / Chuyển bước)**.

---

## 1. Phạm vi & Các file đã triển khai cho TASK-67

1. **`IWorkflowAssigneeResolver` & `WorkflowAssigneeResolver`**  
   - Đường dẫn: `src/Modules/Workflow/Services/WorkflowAssigneeResolver.cs`
   - Đã đăng ký DI (`AddScoped<IWorkflowAssigneeResolver, WorkflowAssigneeResolver>()`) trong `src/Modules/Workflow/Extensions/WorkflowModuleExtensions.cs`.
2. **Tích hợp vào luồng Gửi duyệt (`WorkflowSubmissionService`)**  
   - Đường dẫn: `src/Modules/Workflow/Services/WorkflowSubmissionService.cs`
   - Khi `SubmitAsync` chạy, toàn bộ các bước của `WorkflowDefinition` được tạo thành `WorkflowStepInstance` và **chốt sẵn đúng MỘT `AssigneeUserId`** cho từng bước.
3. **Tra cứu tên Vai trò & Phòng ban (`IUserDirectoryLookup`)**  
   - `src/BuildingBlocks/Workflow/WorkflowContracts.cs` bổ sung `GetRoleAndDepartmentNamesAsync(Guid roleId, Guid departmentId)` (có default implementation để tương thích ngược với các mock cũ).
   - `src/Modules/Identity/Services/UserDirectoryLookup.cs` triển khai truy vấn tên vai trò & phòng ban thật từ `IdentityDbContext` để hiển thị rõ trong thông báo lỗi `422`.
4. **Unit Tests cho TASK-67**  
   - Đường dẫn: `tests/UnitTests/WorkflowAssigneeResolverUnitTests.cs`

---

## 2. Quy tắc chọn người xử lý đã cài đặt (`WorkflowAssigneeResolver`)

### 2.1. Trường hợp cấu hình theo người cụ thể (`AssigneeType.User`)
- Kiểm tra `stepDef.AssigneeUserId` khác `null` và khác `Guid.Empty`.
- Kiểm tra qua `IUserDirectoryLookup.GetUsersByIdsAsync(...)`: người dùng phải **tồn tại** và **`IsActive == true`**.
- Nếu không tồn tại hoặc đang bị khóa -> ném **`UnprocessableEntityException` (HTTP 422)**.

### 2.2. Trường hợp cấu hình theo Vai trò + Phòng ban (`AssigneeType.RoleInDepartment`)
1. Gọi `IUserDirectoryLookup.GetActiveUsersByRoleAndDepartmentAsync(roleId, departmentId)` và lọc lại `u.IsActive == true`.
2. **Nếu không có ai phù hợp (`activeCandidates.Count == 0`)**:
   - Gọi `GetRoleAndDepartmentNamesAsync(roleId, departmentId)` lấy tên hiển thị (ví dụ: `Trưởng phòng (MANAGER)` và `Phòng Tài chính (FIN)`).
   - Ném **`UnprocessableEntityException` (HTTP 422)** nêu rõ tên **vai trò** và **phòng ban** đang thiếu người.
3. **Nếu có 1 người phù hợp**: chọn ngay người đó.
4. **Nếu có nhiều người phù hợp**:
   - Đếm số bước đang ở trạng thái `WorkflowStepStatus.Pending` của từng ứng viên trong bảng `workflow_step_instances` (`LoadPendingCountsAsync`).
   - Sắp xếp tăng dần theo số bước `Pending` (ít việc chờ nhất đứng đầu).
   - Nếu số bước `Pending` bằng nhau: chọn theo `Username` tăng dần từ `A -> Z` (`StringComparer.OrdinalIgnoreCase`).
   - Trả về đúng **MỘT `Guid`** để lưu vào `WorkflowStepInstance.AssigneeUserId`.

### 2.3. Trạng thái các bước khi `SubmitAsync` tạo `WorkflowInstance`
- **Bước 1 (`index == 0`)**: `Status = WorkflowStepStatus.Pending`, `Instance.CurrentStepOrder = firstStep.StepOrder`. Hệ thống cộng `+1` vào bộ đếm `Pending` tạm trong phiên để các bước sau (nếu cùng người) được tính tải chính xác.
- **Bước 2..N (`index > 0`)**: `Status = WorkflowStepStatus.Waiting`, vẫn đã chốt sẵn `AssigneeUserId`.

---

## 3. Hướng dẫn cho Huy khi triển khai TASK-46 (Approve / Reject)

### 3.1. Kiểm tra đúng người được giao bước hiện tại (APR-01)
- Khi nhận request Approve/Reject cho `workflowInstanceId` (hoặc `stepInstanceId`):
  1. Lấy `WorkflowInstance` đang ở trạng thái `Running`, tìm `WorkflowStepInstance` có `StepOrder == instance.CurrentStepOrder` và `Status == WorkflowStepStatus.Pending`.
  2. **Bắt buộc kiểm tra**:
     ```csharp
     if (currentStep.AssigneeUserId != currentUserId)
     {
         throw new ForbiddenException("Bạn không phải người được giao xử lý bước duyệt hiện tại.");
     }
     ```
     *(Lưu ý: không kiểm tra theo Role vì yêu cầu APR-01 bắt buộc đúng người được chốt trong `workflow_step_instances`, ví dụ Quản lý A không thể duyệt hồ sơ đã giao cho Quản lý B).*

### 3.2. Khi Approve (Chuyển bước tiếp theo hoặc Hoàn tất quy trình)
1. Cập nhật bước hiện tại:
   - `Status = WorkflowStepStatus.Approved`
   - `ActedByUserId = currentUserId`
   - `ActedAt = DateTimeOffset.UtcNow`
   - `Comment = request.Comment`
2. Ghi `WorkflowHistory` với `Action = WorkflowAction.Approve`.
3. Tìm bước tiếp theo trong `instance.Steps` có `StepOrder > currentStep.StepOrder` (sắp theo `StepOrder` tăng dần):
   - **Nếu không còn bước nào**:
     - `instance.Status = WorkflowInstanceStatus.Approved`
     - `instance.CompletedAt = now`
     - Gọi `IContractStatusSyncService.SyncStatusAsync(...)` với `Outcome = "Approved"`.
   - **Nếu còn bước tiếp theo (`nextStep`)**:
     - `nextStep.Status = WorkflowStepStatus.Pending`
     - `instance.CurrentStepOrder = nextStep.StepOrder`
     - **Gợi ý xử lý an toàn khi dùng `IWorkflowAssigneeResolver`**: `nextStep.AssigneeUserId` đã được TASK-67 chốt sẵn từ lúc gửi duyệt. Tuy nhiên, nếu muốn xử lý trường hợp người được chốt ở `nextStep` bị Admin khóa tài khoản trong lúc chờ bước trước duyệt, Huy có thể inject `IUserDirectoryLookup` & `IWorkflowAssigneeResolver` để kiểm tra `IsActive` của `nextStep.AssigneeUserId`; nếu không còn active thì gọi `_assigneeResolver.ResolveAssigneeUserIdAsync(nextStep.StepDefinition, ct: ct)` để chọn lại người thay thế (hoặc trả `422` nếu không còn ai).

### 3.3. Khi Reject (Theo cấu hình `OnReject` trên `WorkflowStepDefinition`)
- Đọc `currentStep.StepDefinition!.OnReject` (đã chốt ở Sprint 2):
  - **`OnRejectAction.RevisionRequested`** (mặc định):
    - `currentStep.Status = WorkflowStepStatus.RevisionRequested`
    - `instance.Status = WorkflowInstanceStatus.RevisionRequested`
    - `instance.CompletedAt = now`
    - Ghi `WorkflowHistory` (`Action = WorkflowAction.RequestRevision`) và gọi `IContractStatusSyncService.SyncStatusAsync(...)` để trả hồ sơ về trạng thái yêu cầu chỉnh sửa (khi người gửi sửa xong và bấm Gửi duyệt lại, `SubmitAsync` sẽ tạo `WorkflowInstance` mới và phân công lại qua `IWorkflowAssigneeResolver`).
  - **`OnRejectAction.Rejected`**:
    - `currentStep.Status = WorkflowStepStatus.Rejected`
    - `instance.Status = WorkflowInstanceStatus.Rejected`
    - `instance.CompletedAt = now`
    - Ghi `WorkflowHistory` (`Action = WorkflowAction.Reject`) và gọi `IContractStatusSyncService.SyncStatusAsync(...)` với `Outcome = "Rejected"`.

### 3.4. Lưu ý chống Race Condition (APR-07)
- Đảm bảo kiểm tra `currentStep.Status == WorkflowStepStatus.Pending` và `instance.Status == WorkflowInstanceStatus.Running` trong transaction / concurrency check để hai request Approve/Reject đồng thời không thể xử lý trùng trên cùng một bước.

---

## 4. Các ca kiểm thử đã viết cho TASK-67 (`WorkflowAssigneeResolverUnitTests.cs`)

- `SubmitAsync_WithSingleSpecificUser_ShouldAssignToThatUserInStepInstance`: Bước cấu hình theo người cụ thể đang hoạt động -> chốt đúng người đó vào `workflow_step_instances`.
- `ResolveAssignee_WithSingleActiveRoleInDepartmentUser_ShouldAssignToThatUser`: Bước theo vai trò + phòng ban chỉ có 1 người -> chốt đúng người đó.
- `SubmitAsync_WithDifferentPendingCounts_ShouldPickLeastLoadedUserAndIgnoreNonPendingSteps`: Nhiều người có số bước `Pending` khác nhau -> chọn người ít bước `Pending` nhất, không tính nhầm bước `Waiting`/`Approved`.
- `ResolveAssignee_WithEqualPendingCounts_ShouldTieBreakByUsernameAscending`: Nhiều người có số bước `Pending` bằng nhau -> chọn theo `Username` (`A -> Z`).
- `SubmitAsync_WhenNoEligibleUser_ShouldThrow422WithRoleAndDepartmentDetails`: Không có ai phù hợp -> ném `422` nêu rõ tên vai trò và tên phòng ban còn thiếu người.
- `ResolveAssignee_ShouldIgnoreLockedUsersForBothRoleInDepartmentAndSpecificUser`: Bỏ qua người bị khóa (`IsActive == false`) ở cả 2 chế độ cấu hình.
