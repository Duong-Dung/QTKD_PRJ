using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Contracts.Entities;
using Qtkd.Modules.Contracts.Persistence;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Notification.DTOs;
using Qtkd.Modules.Notification.Entities;
using Qtkd.Modules.Notification.Services;

namespace Qtkd.IntegrationTests;

[Trait("Task", "102")]
public sealed class Task102NotificationApiTests : IClassFixture<QtkdWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly QtkdWebApplicationFactory _factory;

    public Task102NotificationApiTests(QtkdWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient CreateAuthenticatedClient(Guid userId)
    {
        var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var identityDb = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var user = identityDb.Users.Single(u => u.Id == userId);
        var token = jwt.GenerateAccessToken(user, ["STAFF"], []);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task NotificationsApi_RequiresAuthentication_AndRejectsSpoofedUserIdQuery()
    {
        using var anonClient = _factory.CreateClient();
        var unauthList = await anonClient.GetAsync("/api/v1/notifications");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthList.StatusCode);

        var unauthCount = await anonClient.GetAsync("/api/v1/notifications/unread-count");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthCount.StatusCode);

        using var authClient = CreateAuthenticatedClient(QtkdDataSeeder.Ids.UserNvKinhDoanh);
        var spoofResp = await authClient.GetAsync($"/api/v1/notifications?userId={QtkdDataSeeder.Ids.UserNvKetoan1}");
        Assert.Equal(HttpStatusCode.BadRequest, spoofResp.StatusCode);
    }

    [Fact]
    public async Task NotificationsApi_ListUnreadCountMarkReadMarkAll_AndOwnershipEnforcement()
    {
        var userA = QtkdDataSeeder.Ids.UserNvKinhDoanh;
        var userB = QtkdDataSeeder.Ids.UserNvKetoan1;

        Guid seededA1Id;
        using (var scope = _factory.Services.CreateScope())
        {
            var notifService = scope.ServiceProvider.GetRequiredService<INotificationService>();
            var uniqueTag = Guid.NewGuid().ToString("N")[..8];
            await notifService.CreateBatchAsync(
            [
                new CreateNotificationRequest(
                    userA, $"TB-{uniqueTag}-1", "Hồ sơ cần xử lý 1", NotificationTypes.WorkflowPending,
                    "Contract", Guid.CreateVersion7(), "/contracts/1", $"test:{uniqueTag}:a1"),
                new CreateNotificationRequest(
                    userA, $"TB-{uniqueTag}-2", "Hồ sơ cần xử lý 2", NotificationTypes.WorkflowApproved,
                    "Contract", Guid.CreateVersion7(), "/contracts/2", $"test:{uniqueTag}:a2"),
                new CreateNotificationRequest(
                    userB, $"TB-{uniqueTag}-B", "Thông báo của User B", NotificationTypes.ESignSigned,
                    "PaymentStatement", Guid.CreateVersion7(), "/payments/1", $"test:{uniqueTag}:b1")
            ]);

            var listA = await notifService.GetForUserAsync(userA, new NotificationQuery { PageIndex = 1, PageSize = 50 });
            seededA1Id = listA.Items.First(i => i.Title == $"TB-{uniqueTag}-1").Id;
        }

        using var clientA = CreateAuthenticatedClient(userA);
        using var clientB = CreateAuthenticatedClient(userB);

        // 1. User A lấy danh sách phân trang + unreadCount
        var listResp = await clientA.GetAsync("/api/v1/notifications?pageIndex=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        var listPayload = (await listResp.Content.ReadFromJsonAsync<NotificationListResponseDto>(JsonOptions))!;
        Assert.True(listPayload.UnreadCount >= 2);
        Assert.All(listPayload.Items, item => Assert.Equal(userA, item.UserId));

        // 2. Endpoint unread-count khớp với listPayload.UnreadCount
        var countResp = await clientA.GetAsync("/api/v1/notifications/unread-count");
        Assert.Equal(HttpStatusCode.OK, countResp.StatusCode);
        var countPayload = (await countResp.Content.ReadFromJsonAsync<UnreadNotificationCountDto>(JsonOptions))!;
        Assert.Equal(listPayload.UnreadCount, countPayload.UnreadCount);

        // 3. User B cố đánh dấu đã đọc thông báo của User A -> 403 Forbidden
        var forbiddenResp = await clientB.PatchAsync($"/api/v1/notifications/{seededA1Id}/read", null);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        // 4. User A đánh dấu đã đọc 1 thông báo -> 200 OK & unreadCount giảm 1
        var readOneResp = await clientA.PatchAsync($"/api/v1/notifications/{seededA1Id}/read", null);
        Assert.Equal(HttpStatusCode.OK, readOneResp.StatusCode);
        var readOnePayload = (await readOneResp.Content.ReadFromJsonAsync<MarkNotificationReadResultDto>(JsonOptions))!;
        Assert.True(readOnePayload.Notification.IsRead);
        Assert.NotNull(readOnePayload.Notification.ReadAt);
        Assert.Equal(countPayload.UnreadCount - 1, readOnePayload.UnreadCount);

        // 5. User A đánh dấu đã đọc tất cả -> unreadCount của User A = 0, User B vẫn còn chưa đọc
        var readAllResp = await clientA.PatchAsync("/api/v1/notifications/read-all", null);
        Assert.Equal(HttpStatusCode.OK, readAllResp.StatusCode);
        var readAllPayload = (await readAllResp.Content.ReadFromJsonAsync<MarkAllNotificationsReadResultDto>(JsonOptions))!;
        Assert.Equal(0, readAllPayload.UnreadCount);
        Assert.True(readAllPayload.MarkedCount >= 1);

        var countBResp = await clientB.GetAsync("/api/v1/notifications/unread-count");
        var countBPayload = (await countBResp.Content.ReadFromJsonAsync<UnreadNotificationCountDto>(JsonOptions))!;
        Assert.True(countBPayload.UnreadCount >= 1);
    }

    [Fact]
    public async Task ContractExpiryReminderHandler_RegisteredInDailyJob_CreatesDeduplicatedNotification()
    {
        var effectiveDate = new DateOnly(2026, 8, 1);
        var contractCode = $"HD-T102-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        Guid contractId;

        using (var scope = _factory.Services.CreateScope())
        {
            var contractsDb = scope.ServiceProvider.GetRequiredService<ContractsDbContext>();
            var contract = new Contract
            {
                Id = Guid.CreateVersion7(),
                Code = contractCode,
                Title = "Hợp đồng sắp hết hạn TASK-102",
                CustomerId = QtkdDataSeeder.Ids.CustomerBienDong,
                OwnerUserId = QtkdDataSeeder.Ids.UserNvKinhDoanh,
                PaymentOwnerUserId = QtkdDataSeeder.Ids.UserNvKetoan1,
                Status = ContractStatus.Active,
                EffectiveFrom = new DateOnly(2026, 1, 1),
                EffectiveTo = effectiveDate.AddDays(7),
                ContractValue = 50_000_000m,
                CreatedBy = QtkdDataSeeder.Ids.UserNvKinhDoanh
            };
            contractsDb.Contracts.Add(contract);
            await contractsDb.SaveChangesAsync();
            contractId = contract.Id;

            var hostedServices = scope.ServiceProvider.GetServices<IHostedService>().ToList();
            Assert.Contains(hostedServices, h => h is ContractExpiryReminderHostedService);

            var expiryService = scope.ServiceProvider.GetRequiredService<IContractExpiryReminderService>();
            var firstRun = await expiryService.ProcessExpiringContractsAsync(effectiveDate);
            Assert.True(firstRun >= 2);

            // Chạy lại cùng ngày -> không gửi trùng cho hợp đồng này
            var secondRun = await expiryService.ProcessExpiringContractsAsync(effectiveDate);
            Assert.Equal(0, secondRun);
        }

        using var salesClient = CreateAuthenticatedClient(QtkdDataSeeder.Ids.UserNvKinhDoanh);
        var resp = await salesClient.GetAsync("/api/v1/notifications?type=ContractExpiring&pageSize=50");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var data = (await resp.Content.ReadFromJsonAsync<NotificationListResponseDto>(JsonOptions))!;
        Assert.Single(data.Items, n => n.EntityId == contractId && n.Type == NotificationTypes.ContractExpiring);
    }
}
