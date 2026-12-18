using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Qtkd.Api.Controllers;
using Qtkd.Api.Persistence;
using Qtkd.BuildingBlocks.Workflow;
using Qtkd.Modules.Contracts.DTOs;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Customers.DTOs;
using Qtkd.Modules.Identity.Configuration;
using Qtkd.Modules.Identity.Constants;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Services;
using Xunit;

namespace Qtkd.IntegrationTests;

public class ContractSprint2IntegrationTests : IClassFixture<QtkdWebApplicationFactory>
{
    private readonly QtkdWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public ContractSprint2IntegrationTests(QtkdWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<ContractDto> CreateDraftContractAsync(Guid? ownerUserId = null)
    {
        var customerResp = await _client.PostAsJsonAsync("/api/v1/customers", new CreateCustomerRequest
        {
            Code = $"KH{Random.Shared.Next(10000, 99999)}",
            Name = "Khách hàng Sprint 2",
            TaxCode = $"03{Random.Shared.Next(10000000, 99999999)}",
            Address = "TP.HCM",
            RepresentativeName = "Nguyễn Văn A"
        });
        customerResp.EnsureSuccessStatusCode();
        var customer = await customerResp.Content.ReadFromJsonAsync<CustomerDto>(JsonOptions);
        Assert.NotNull(customer);

        var contractResp = await _client.PostAsJsonAsync("/api/v1/contracts", new CreateContractRequest
        {
            CustomerId = customer!.Id,
            Title = "Hợp đồng tích hợp Sprint 2",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 300_000_000m,
            Currency = "VND",
            PaymentTerms = "Thanh toán 30 ngày",
            OwnerUserId = ownerUserId
        });
        contractResp.EnsureSuccessStatusCode();
        var contract = await contractResp.Content.ReadFromJsonAsync<ContractDto>(JsonOptions);
        Assert.NotNull(contract);
        return contract!;
    }

    private void AttachPdf(Guid contractId, Guid? addendumId = null)
    {
        using var scope = _factory.Services.CreateScope();
        var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
        contractsDb.ContractAttachments.Add(new ContractAttachment
        {
            Id = Guid.CreateVersion7(),
            ContractId = contractId,
            AddendumId = addendumId,
            FileName = addendumId.HasValue ? "addendum-scan.pdf" : "scan.pdf",
            ContentType = "application/pdf",
            SizeBytes = 2048,
            StoragePath = addendumId.HasValue ? "contracts/addendum-scan.pdf" : "contracts/scan.pdf",
            IsMainDocument = true
        });
        contractsDb.SaveChanges();
    }

    [Fact]
    public async Task ContractEditAndDeleteGuards_ShouldEnforceStateMachineRules()
    {
        var draft = await CreateDraftContractAsync();

        // 1. Update thành công ở Draft
        var updateResp = await _client.PutAsJsonAsync($"/api/v1/contracts/{draft.Id}", new UpdateContractRequest
        {
            Title = "Hợp đồng đã cập nhật HTTP",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 350_000_000m,
            Currency = "VND"
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);

        // 2. Chuyển trạng thái sang Active -> chặn Update và chặn Delete (409 Conflict)
        using (var scope = _factory.Services.CreateScope())
        {
            var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
            var entity = await contractsDb.Contracts.FindAsync(draft.Id);
            entity!.Status = ContractStatus.Active;
            await contractsDb.SaveChangesAsync();
        }

        var blockedUpdate = await _client.PutAsJsonAsync($"/api/v1/contracts/{draft.Id}", new UpdateContractRequest
        {
            Title = "Sửa trái phép",
            EffectiveFrom = new DateOnly(2026, 1, 1),
            EffectiveTo = new DateOnly(2026, 12, 31),
            ContractValue = 400_000_000m,
            Currency = "VND"
        });
        Assert.Equal(HttpStatusCode.Conflict, blockedUpdate.StatusCode);

        var blockedDelete = await _client.DeleteAsync($"/api/v1/contracts/{draft.Id}");
        Assert.Equal(HttpStatusCode.Conflict, blockedDelete.StatusCode);
    }

    [Fact]
    public async Task SubmitAndTimelineAndSync_EndToEndFlow_ShouldWork()
    {
        // Seed master users & workflow definitions vào InMemory DB của factory
        using (var scope = _factory.Services.CreateScope())
        {
            var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            await QtkdDataSeeder.SeedAsync(qtkdDb);
        }

        var contract = await CreateDraftContractAsync();

        // 1. Gửi duyệt khi thiếu file đính kèm (empty body) -> 422 UnprocessableEntity
        var failSubmit = await _client.PostAsync($"/api/v1/contracts/{contract.Id}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failSubmit.StatusCode);

        // 2. Thêm attachment rồi gửi duyệt với Idempotency-Key -> 200 OK
        AttachPdf(contract.Id);

        var sharedIdempotencyKey = $"submit-{contract.Id}";
        var req = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/contracts/{contract.Id}/submit")
        {
            Content = JsonContent.Create(new SubmitContractRequest { Comment = "Trình duyệt hợp đồng" })
        };
        req.Headers.Add("Idempotency-Key", sharedIdempotencyKey);
        var submitResp = await _client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);

        var submitResult = await submitResp.Content.ReadFromJsonAsync<ContractSubmitResultDto>(JsonOptions);
        Assert.NotNull(submitResult);
        Assert.False(submitResult!.IsIdempotentReplay);
        Assert.Equal(ContractStatus.UnderReview, submitResult.Contract.Status);

        // 2b. Replay cùng hợp đồng với cùng Idempotency-Key -> 200 OK + IsIdempotentReplay = true
        var replayReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/contracts/{contract.Id}/submit");
        replayReq.Headers.Add("Idempotency-Key", sharedIdempotencyKey);
        var replayResp = await _client.SendAsync(replayReq);
        Assert.Equal(HttpStatusCode.OK, replayResp.StatusCode);
        var replayResult = await replayResp.Content.ReadFromJsonAsync<ContractSubmitResultDto>(JsonOptions);
        Assert.True(replayResult!.IsIdempotentReplay);
        Assert.Equal(submitResult.WorkflowInstanceId, replayResult.WorkflowInstanceId);

        // 2c. Dùng lại Idempotency-Key đó cho hợp đồng khác đang UnderReview -> 409 Conflict
        var secondContract = await CreateDraftContractAsync();
        AttachPdf(secondContract.Id);
        var secondSubmit = await _client.PostAsync($"/api/v1/contracts/{secondContract.Id}/submit", content: null);
        Assert.Equal(HttpStatusCode.OK, secondSubmit.StatusCode);

        var collidingReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/contracts/{secondContract.Id}/submit");
        collidingReq.Headers.Add("Idempotency-Key", sharedIdempotencyKey);
        var collidingResp = await _client.SendAsync(collidingReq);
        Assert.Equal(HttpStatusCode.Conflict, collidingResp.StatusCode);

        // 3. Kiểm tra API tiến độ GET /api/v1/workflow/Contract/{id}/timeline (3 bước theo TASK-42)
        var timelineResp = await _client.GetAsync($"/api/v1/workflow/Contract/{contract.Id}/timeline");
        Assert.Equal(HttpStatusCode.OK, timelineResp.StatusCode);
        var timeline = await timelineResp.Content.ReadFromJsonAsync<WorkflowTimelineDto>(JsonOptions);
        Assert.NotNull(timeline);
        Assert.Empty(timeline!.CompletedSteps);
        Assert.Single(timeline.InProgressSteps);
        Assert.Equal(2, timeline.RemainingSteps.Count);

        // 4. Đồng bộ kết quả Approved -> Tạo, đọc, sửa, xóa và submit phụ lục hợp đồng
        using (var scope = _factory.Services.CreateScope())
        {
            var syncService = scope.ServiceProvider.GetRequiredService<IContractStatusSyncService>();
            await syncService.SyncStatusAsync(new WorkflowOutcomeSyncRequest(
                "Contract", contract.Id, "Approved", QtkdDataSeeder.Ids.UserGiamDoc));
        }

        var addendumResp = await _client.PostAsJsonAsync($"/api/v1/contracts/{contract.Id}/addenda", new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.ExtendTerm,
            Description = "Gia hạn thêm 6 tháng",
            EffectiveFrom = new DateOnly(2026, 12, 31),
            NewEffectiveTo = new DateOnly(2027, 6, 30)
        });
        Assert.Equal(HttpStatusCode.Created, addendumResp.StatusCode);
        Assert.NotNull(addendumResp.Headers.Location);
        var createdAddendum = await addendumResp.Content.ReadFromJsonAsync<ContractAddendumDto>(JsonOptions);
        Assert.NotNull(createdAddendum);

        // Location header từ CreatedAtAction trả 200 OK
        var getCreatedAddendumResp = await _client.GetAsync(addendumResp.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, getCreatedAddendumResp.StatusCode);

        // PUT cập nhật phụ lục
        var putAddendumResp = await _client.PutAsJsonAsync(
            $"/api/v1/contracts/{contract.Id}/addenda/{createdAddendum!.Id}",
            new UpdateAddendumRequest
            {
                ChangeType = AddendumChangeType.ExtendTerm,
                Description = "Gia hạn thêm 9 tháng",
                EffectiveFrom = new DateOnly(2026, 12, 31),
                NewEffectiveTo = new DateOnly(2027, 9, 30)
            });
        Assert.Equal(HttpStatusCode.OK, putAddendumResp.StatusCode);

        // Submit phụ lục khi thiếu attachment -> 422
        var missingAttachmentSubmit = await _client.PostAsync(
            $"/api/v1/contracts/{contract.Id}/addenda/{createdAddendum.Id}/submit", content: null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingAttachmentSubmit.StatusCode);

        // Đính kèm tệp phụ lục rồi submit với Idempotency-Key -> 200 OK
        AttachPdf(contract.Id, createdAddendum.Id);

        var addendumSubmitReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/contracts/{contract.Id}/addenda/{createdAddendum.Id}/submit");
        addendumSubmitReq.Headers.Add("Idempotency-Key", $"addendum-{createdAddendum.Id}");
        var addendumSubmitResp = await _client.SendAsync(addendumSubmitReq);
        Assert.Equal(HttpStatusCode.OK, addendumSubmitResp.StatusCode);

        // Idempotent replay cho SubmitAddendum -> 200 OK
        var addendumReplayReq = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/contracts/{contract.Id}/addenda/{createdAddendum.Id}/submit");
        addendumReplayReq.Headers.Add("Idempotency-Key", $"addendum-{createdAddendum.Id}");
        var addendumReplayResp = await _client.SendAsync(addendumReplayReq);
        Assert.Equal(HttpStatusCode.OK, addendumReplayResp.StatusCode);

        // Tạo thêm phụ lục Draft và kiểm tra DELETE thành công
        var draftAddendumResp = await _client.PostAsJsonAsync($"/api/v1/contracts/{contract.Id}/addenda", new CreateAddendumRequest
        {
            ChangeType = AddendumChangeType.PriceChange,
            Description = "Phụ lục nháp để xóa",
            EffectiveFrom = new DateOnly(2026, 8, 1)
        });
        Assert.Equal(HttpStatusCode.Created, draftAddendumResp.StatusCode);
        var draftAddendum = await draftAddendumResp.Content.ReadFromJsonAsync<ContractAddendumDto>(JsonOptions);
        var deleteDraftAddendumResp = await _client.DeleteAsync($"/api/v1/contracts/{contract.Id}/addenda/{draftAddendum!.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteDraftAddendumResp.StatusCode);

        // Kiểm tra effective-terms
        var effectiveResp = await _client.GetAsync($"/api/v1/contracts/{contract.Id}/effective-terms");
        Assert.Equal(HttpStatusCode.OK, effectiveResp.StatusCode);

        var addendaListResp = await _client.GetAsync($"/api/v1/contracts/{contract.Id}/addenda");
        Assert.Equal(HttpStatusCode.OK, addendaListResp.StatusCode);
        var addenda = await addendaListResp.Content.ReadFromJsonAsync<List<ContractAddendumDto>>(JsonOptions);
        Assert.NotNull(addenda);
        Assert.Single(addenda!);
    }

    [Fact]
    public async Task AddendumAttachmentUploadAndList_ShouldWorkEndToEndWithJwt()
    {
        var tempStorage = Path.Combine(Path.GetTempPath(), $"qtkd_att_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempStorage);
        try
        {
            using var customFactory = _factory.WithWebHostBuilder(b =>
                b.UseSetting("Attachments:StorageRoot", tempStorage));
            using var client = customFactory.CreateClient();

            using (var seedScope = customFactory.Services.CreateScope())
            {
                var qtkdDb = seedScope.ServiceProvider.GetRequiredService<QtkdDbContext>();
                await QtkdDataSeeder.SeedAsync(qtkdDb);
            }

            var custResp = await client.PostAsJsonAsync("/api/v1/customers", new CreateCustomerRequest
            {
                Code = $"KH{Random.Shared.Next(10000, 99999)}",
                Name = "Khách hàng Upload Phụ lục",
                TaxCode = $"03{Random.Shared.Next(10000000, 99999999)}",
                Address = "TP.HCM",
                RepresentativeName = "Nguyễn Văn A"
            });
            custResp.EnsureSuccessStatusCode();
            var customer = await custResp.Content.ReadFromJsonAsync<CustomerDto>(JsonOptions);

            var contractResp = await client.PostAsJsonAsync("/api/v1/contracts", new CreateContractRequest
            {
                CustomerId = customer!.Id,
                Title = "Hợp đồng kiểm tra upload phụ lục",
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = new DateOnly(2026, 12, 31),
                ContractValue = 200_000_000m,
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh
            });
            contractResp.EnsureSuccessStatusCode();
            var contract = await contractResp.Content.ReadFromJsonAsync<ContractDto>(JsonOptions);

            using (var scope = customFactory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
                var tracked = await db.Contracts.FindAsync(contract!.Id);
                tracked!.Status = ContractStatus.Active;
                await db.SaveChangesAsync();
            }

            var addendumResp = await client.PostAsJsonAsync($"/api/v1/contracts/{contract!.Id}/addenda", new CreateAddendumRequest
            {
                ChangeType = AddendumChangeType.PriceChange,
                Description = "Cập nhật giá dịch vụ",
                EffectiveFrom = new DateOnly(2026, 5, 1),
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh
            });
            addendumResp.EnsureSuccessStatusCode();
            var addendum = await addendumResp.Content.ReadFromJsonAsync<ContractAddendumDto>(JsonOptions);

            using var jwtScope = customFactory.Services.CreateScope();
            var jwtOptions = jwtScope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>();
            var jwtService = new JwtTokenService(jwtOptions);
            var ownerToken = jwtService.GenerateAccessToken(new User
            {
                Id = QtkdDataSeeder.Ids.UserNvKinhDoanh,
                Username = "nv_kinhdoanh",
                FullName = "Phạm Nhân Viên KD",
                Email = "staff.kd@qtkd.com",
                DepartmentId = QtkdDataSeeder.Ids.DeptKinhDoanh
            }, [RoleConstants.Staff], []);

            using var multipart = new MultipartFormDataContent();
            var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n%test");
            multipart.Add(new ByteArrayContent(pdfBytes), "File", "phu-luc-scan.pdf");
            multipart.Add(new StringContent("true"), "IsMainDocument");

            using var uploadReq = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/v1/contracts/{contract.Id}/addenda/{addendum!.Id}/attachments")
            {
                Content = multipart
            };
            uploadReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var uploadResp = await client.SendAsync(uploadReq);
            Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);

            using var listReq = new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/v1/contracts/{contract.Id}/addenda/{addendum.Id}/attachments");
            listReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            var listResp = await client.SendAsync(listReq);
            Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
            var attachments = await listResp.Content.ReadFromJsonAsync<List<AttachmentResponse>>(JsonOptions);
            Assert.Single(attachments!);

            using var submitReq = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/v1/contracts/{contract.Id}/addenda/{addendum.Id}/submit");
            submitReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
            submitReq.Headers.Add("Idempotency-Key", $"att-submit-{addendum.Id}");
            var submitResp = await client.SendAsync(submitReq);
            Assert.Equal(HttpStatusCode.OK, submitResp.StatusCode);
        }
        finally
        {
            if (Directory.Exists(tempStorage))
            {
                Directory.Delete(tempStorage, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AuthenticatedNonOwnerStaff_ShouldGet403OnMutatingAnotherUsersContract()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var qtkdDb = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            await QtkdDataSeeder.SeedAsync(qtkdDb);
        }

        var ownerContract = await CreateDraftContractAsync(QtkdDataSeeder.Ids.UserNvKinhDoanh);

        using var jwtScope = _factory.Services.CreateScope();
        var jwtOptions = jwtScope.ServiceProvider.GetRequiredService<IOptions<JwtOptions>>();
        var jwtService = new JwtTokenService(jwtOptions);
        var otherStaffToken = jwtService.GenerateAccessToken(new User
        {
            Id = QtkdDataSeeder.Ids.UserNvKhaiThac,
            Username = "nv_khaithac",
            FullName = "Vũ Khai Thác",
            Email = "staff.kt@qtkd.com",
            DepartmentId = QtkdDataSeeder.Ids.DeptKhaiThac
        }, [RoleConstants.Staff], []);

        var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/contracts/{ownerContract.Id}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", otherStaffToken);
        var resp = await _client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }
}
