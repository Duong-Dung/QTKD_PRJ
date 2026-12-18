using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.DTOs;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

/// <summary>
/// TASK-55: Kiểm thử tích hợp phân quyền theo ngữ cảnh người được giao
/// (Manager A không duyệt được hồ sơ giao cho Manager B) và seed quyền vai trò.
/// </summary>
[Trait("Task", "55")]
public class WorkflowContextAuthorizationTask55Tests(QtkdWebApplicationFactory factory)
    : IClassFixture<QtkdWebApplicationFactory>
{
    private async Task<HttpClient> LoginAsAsync(string username)
    {
        var client = factory.CreateClient();
        var loginResp = await client.PostAsJsonAsync("/api/v1/identity/login", new LoginRequest
        {
            Username = username,
            Password = QtkdDataSeeder.DefaultPassword
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        var auth = (await loginResp.Content.ReadFromJsonAsync<LoginResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private async Task<Guid> CreateDraftContractAsync()
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
        var contract = new Contract
        {
            Code = "T55-" + Guid.NewGuid().ToString("N")[..20],
            Title = "Hợp đồng kiểm thử phân quyền ngữ cảnh TASK-55",
            CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
            OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
            Status = ContractStatus.Draft,
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2027, 1, 1),
            ContractValue = 100_000_000m
        };
        contract.Attachments.Add(new ContractAttachment
        {
            FileName = "task55.pdf",
            ContentType = "application/pdf",
            SizeBytes = 256,
            StoragePath = "task55/task55.pdf",
            IsMainDocument = true
        });
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    [Fact]
    public async Task SeededPermissions_ShouldContainSprint2RolePermissions()
    {
        // Đảm bảo host đã seed
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var idDb = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();

        var rolePerms = await idDb.RolePermissions
            .Include(rp => rp.Role)
            .Include(rp => rp.Permission)
            .ToListAsync();

        bool HasPerm(string roleCode, string permCode) =>
            rolePerms.Any(rp => rp.Role?.Code == roleCode && rp.Permission?.Code == permCode);

        Assert.True(HasPerm("ADMIN", "user.manage"));
        Assert.True(HasPerm("ADMIN", "workflow.configure"));
        Assert.True(HasPerm("ADMIN", "contract.submit"));
        Assert.True(HasPerm("ADMIN", "contract.approve"));
        Assert.True(HasPerm("DIRECTOR", "contract.approve"));
        Assert.True(HasPerm("MANAGER", "contract.approve"));
        Assert.True(HasPerm("MANAGER", "contract.submit"));
        Assert.True(HasPerm("STAFF", "contract.submit"));
    }

    [Fact]
    public async Task ManagerA_CannotApproveOrRejectOrRequestRevision_WhenStepIsAssignedToManagerB()
    {
        // 1. Tạo hợp đồng và gửi duyệt:
        //    Đảm bảo hồ sơ được giao cho Manager B (tp_kinhdoanh_2) bằng cách để Manager A (tp_kinhdoanh)
        //    đã có bước Pending nhiều hơn, hoặc lấy đúng cặp (assignedUsername, otherUsername).
        var contractId = await CreateDraftContractAsync();
        using var staffClient = await LoginAsAsync("nv_kinhdoanh");

        var submitRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/contracts/{contractId}/submit")
        {
            Content = JsonContent.Create(new { comment = "Trình duyệt TASK-55" })
        };
        submitRequest.Headers.Add("Idempotency-Key", "t55-submit-" + Guid.NewGuid());
        var submitResp = await staffClient.SendAsync(submitRequest);
        Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);
        var submitResult = (await submitResp.Content.ReadFromJsonAsync<ContractSubmitResultDto>())!;

        Guid stepId;
        using (var scope = factory.Services.CreateScope())
        {
            var wfDb = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var pendingStep = await wfDb.WorkflowStepInstances
                .SingleAsync(s => s.InstanceId == submitResult.WorkflowInstanceId && s.Status == WorkflowStepStatus.Pending);
            stepId = pendingStep.Id;
        }

        // Xác định Manager được giao và Manager còn lại (cùng vai trò MANAGER + phòng KD)
        var isAssignedToManagerA = submitResult.CurrentAssigneeUserId == QtkdDataSeeder.Ids.UserTpKinhDoanh;
        var assignedManagerUsername = isAssignedToManagerA ? "tp_kinhdoanh" : "tp_kinhdoanh_2";
        var otherManagerUsername = isAssignedToManagerA ? "tp_kinhdoanh_2" : "tp_kinhdoanh";

        // 2. Manager còn lại (cùng vai trò MANAGER) không được phép duyệt/từ chối/yêu cầu sửa -> 403 Forbidden
        using var otherManagerClient = await LoginAsAsync(otherManagerUsername);

        var otherApproveResp = await otherManagerClient.PostAsJsonAsync(
            $"/api/v1/workflow/{submitResult.WorkflowInstanceId}/approve",
            new { stepInstanceId = stepId, comment = "Duyệt thay" });
        Assert.Equal(HttpStatusCode.Forbidden, otherApproveResp.StatusCode);

        var otherRejectResp = await otherManagerClient.PostAsJsonAsync(
            $"/api/v1/workflow/{submitResult.WorkflowInstanceId}/reject",
            new { stepInstanceId = stepId, comment = "Từ chối thay" });
        Assert.Equal(HttpStatusCode.Forbidden, otherRejectResp.StatusCode);

        var otherRevResp = await otherManagerClient.PostAsJsonAsync(
            $"/api/v1/workflow/{submitResult.WorkflowInstanceId}/request-revision",
            new { stepInstanceId = stepId, comment = "Yêu cầu sửa thay" });
        Assert.Equal(HttpStatusCode.Forbidden, otherRevResp.StatusCode);

        // 3. Admin (role ADMIN) cũng không thể vượt quyền duyệt thay người được giao -> 403 Forbidden
        using var adminClient = await LoginAsAsync("admin");
        var adminApproveResp = await adminClient.PostAsJsonAsync(
            $"/api/v1/workflow/{submitResult.WorkflowInstanceId}/approve",
            new { stepInstanceId = stepId, comment = "Admin duyệt thay" });
        Assert.Equal(HttpStatusCode.Forbidden, adminApproveResp.StatusCode);

        // 4. Chính Manager được giao bước duyệt thành công -> 200 OK
        using var assignedClient = await LoginAsAsync(assignedManagerUsername);
        var assignedApproveResp = await assignedClient.PostAsJsonAsync(
            $"/api/v1/workflow/{submitResult.WorkflowInstanceId}/approve",
            new { stepInstanceId = stepId, comment = "Đồng ý duyệt đúng người được giao" });
        Assert.Equal(HttpStatusCode.OK, assignedApproveResp.StatusCode);
    }
}
