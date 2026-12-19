using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Persistence;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

public class WorkflowConfigurationApiTests : IClassFixture<QtkdWebApplicationFactory>
{
    private const string Root = "/api/v1/workflow";
    private readonly QtkdWebApplicationFactory factory;
    private readonly HttpClient client;
    private readonly Guid userId;

    public WorkflowConfigurationApiTests(QtkdWebApplicationFactory factory)
    {
        this.factory = factory;
        client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        userId = identity.Users.First(x => x.IsActive).Id;
        Authenticate("ADMIN");
    }

    private void Authenticate(string? role, bool permission = false)
    {
        using var scope = factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var token = jwt.GenerateAccessToken(new User { Id = userId, Username = "workflow-test", FullName = "Workflow test" },
            role == null ? [] : [role], permission ? ["workflow.configure"] : []);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private JsonObject Draft() => new()
    {
        ["code"] = "WF_" + Guid.NewGuid().ToString("N"), ["entityType"] = "Addendum",
        ["name"] = "Quy trình thử nghiệm", ["version"] = 1, ["isActive"] = false,
        ["steps"] = new JsonArray(new JsonObject
        {
            ["stepOrder"] = 1, ["name"] = "Bước đầu", ["assigneeType"] = "User",
            ["assigneeUserId"] = userId.ToString(), ["assigneeRoleId"] = null,
            ["assigneeDepartmentId"] = null, ["onReject"] = "RevisionRequested"
        })
    };

    private async Task<JsonObject> CreateAsync(JsonObject draft)
    {
        var response = await client.PostAsJsonAsync(Root + "/definitions", draft);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [Fact]
    public async Task ModuleInfo_OnlyAdvertisesImplementedEndpoints()
    {
        var info = await client.GetFromJsonAsync<JsonObject>(Root + "/info");
        var swagger = await client.GetFromJsonAsync<JsonObject>("/swagger/v1/swagger.json");
        var endpoints = info!["endpoints"]!.AsArray();
        Assert.Equal(11, endpoints.Count);
        foreach (var endpoint in endpoints)
        {
            var parts = endpoint!.GetValue<string>().Split(' ', 2);
            Assert.True(swagger!["paths"]![parts[1]]!.AsObject().ContainsKey(parts[0].ToLowerInvariant()), endpoint.ToJsonString());
        }
        Assert.DoesNotContain(endpoints, x => x!.GetValue<string>().Contains("submit"));
    }

    [Fact]
    public async Task Create_Get_List_UseFrontendContract()
    {
        var saved = await CreateAsync(Draft());
        Assert.Equal("Addendum", saved["entityType"]!.GetValue<string>());
        Assert.Equal("User", saved["steps"]![0]!["assigneeType"]!.GetValue<string>());
        Assert.Equal("RevisionRequested", saved["steps"]![0]!["onReject"]!.GetValue<string>());
        Assert.Equal(1, saved["version"]!.GetValue<int>());
        var get = await client.GetAsync($"{Root}/definitions/{saved["id"]}");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var list = await client.GetFromJsonAsync<JsonArray>(Root + "/definitions");
        Assert.Contains(list!, x => x!["id"]!.GetValue<string>() == saved["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Update_CreatesVersion_ReordersAddsRemovesSteps_AndPreservesRunningInstance()
    {
        var draft = Draft();
        var second = draft["steps"]![0]!.DeepClone();
        second["name"] = "Bước hai";
        second["stepOrder"] = 2;
        draft["steps"]!.AsArray().Add(second);
        var saved = await CreateAsync(draft);
        var oldId = Guid.Parse(saved["id"]!.GetValue<string>());
        var oldStepId = Guid.Parse(saved["steps"]![0]!["id"]!.GetValue<string>());
        Guid instanceId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var instance = new WorkflowInstance { DefinitionId = oldId, EntityId = Guid.NewGuid(), StartedByUserId = userId,
                Steps = [new WorkflowStepInstance { StepDefinitionId = oldStepId, AssigneeUserId = userId, StepOrder = 1, Status = WorkflowStepStatus.Pending }] };
            db.WorkflowInstances.Add(instance);
            await db.SaveChangesAsync();
            instanceId = instance.Id;
        }
        // Remove first step, move the second to order 1, then add a fresh step.
        saved["steps"]!.AsArray().RemoveAt(0);
        saved["steps"]![0]!["stepOrder"] = 1;
        var added = Draft()["steps"]![0]!.DeepClone();
        added["stepOrder"] = 2;
        saved["steps"]!.AsArray().Add(added);
        saved["name"] = "Phiên bản mới";
        var response = await client.PutAsJsonAsync($"{Root}/definitions/{oldId}", saved);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.NotEqual(oldId.ToString(), updated["id"]!.GetValue<string>());
        Assert.Equal(2, updated["version"]!.GetValue<int>());
        Assert.Equal("Bước hai", updated["steps"]![0]!["name"]!.GetValue<string>());
        Assert.NotEqual(saved["steps"]![0]!["id"]!.GetValue<string>(), updated["steps"]![0]!["id"]!.GetValue<string>());
        using var verify = factory.Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var running = await context.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == instanceId);
        Assert.Equal(oldId, running.DefinitionId);
        Assert.Equal(oldStepId, running.Steps.Single().StepDefinitionId);
        Assert.Equal("Bước đầu", (await context.WorkflowStepDefinitions.FindAsync(oldStepId))!.Name);
        Assert.Equal(2, await context.WorkflowStepDefinitions.CountAsync(x => x.DefinitionId == oldId));
        var list = await client.GetFromJsonAsync<JsonArray>(Root + "/definitions");
        Assert.DoesNotContain(list!, x => x!["id"]!.GetValue<string>() == oldId.ToString());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Root}/definitions/{oldId}", saved)).StatusCode);
    }

    [Fact]
    public async Task Activation_Deactivation_AndDuplicateActive_ReturnExpectedStatuses()
    {
        // This scenario creates its own active definition instead of using the TASK-91 seed.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            foreach (var existing in await db.WorkflowDefinitions
                .Where(x => x.EntityType == WorkflowEntityType.PaymentStatement && x.IsActive).ToListAsync())
                existing.IsActive = false;
            await db.SaveChangesAsync();
        }
        var first = Draft();
        first["entityType"] = "PaymentStatement";
        first["isActive"] = true;
        var saved = await CreateAsync(first);
        var second = Draft();
        second["entityType"] = "PaymentStatement";
        second["isActive"] = true;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root + "/definitions", second)).StatusCode);
        second["isActive"] = false;
        var inactive = await CreateAsync(second);
        inactive["isActive"] = true;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Root}/definitions/{inactive["id"]}", inactive)).StatusCode);
        saved["isActive"] = false;
        var deactivate = await client.PutAsJsonAsync($"{Root}/definitions/{saved["id"]}", saved);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        var activate = await client.PutAsJsonAsync($"{Root}/definitions/{inactive["id"]}", inactive);
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        var old = await client.GetFromJsonAsync<JsonObject>($"{Root}/definitions/{saved["id"]}");
        Assert.False(old!["isActive"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("name")]
    [InlineData("code")]
    [InlineData("version")]
    [InlineData("emptySteps")]
    [InlineData("nullSteps")]
    [InlineData("stepName")]
    [InlineData("gap")]
    [InlineData("duplicateOrder")]
    [InlineData("mixedAssignee")]
    [InlineData("missingUser")]
    [InlineData("unknownUser")]
    [InlineData("unknownRole")]
    [InlineData("unknownDepartment")]
    [InlineData("entityType")]
    [InlineData("assigneeType")]
    [InlineData("onReject")]
    [InlineData("foreignStepId")]
    public async Task InvalidRequests_Return400ProblemDetails(string field)
    {
        var draft = Draft();
        var step = draft["steps"]![0]!;
        switch (field)
        {
            case "name": case "code": draft[field] = " "; break;
            case "version": draft[field] = 0; break;
            case "emptySteps": draft["steps"] = new JsonArray(); break;
            case "nullSteps": draft["steps"] = null; break;
            case "stepName": step["name"] = " "; break;
            case "gap": step["stepOrder"] = 2; break;
            case "duplicateOrder": draft["steps"]!.AsArray().Add(step.DeepClone()); break;
            case "mixedAssignee": step["assigneeRoleId"] = Guid.NewGuid().ToString(); break;
            case "missingUser": step["assigneeUserId"] = null; break;
            case "unknownUser": step["assigneeUserId"] = Guid.NewGuid().ToString(); break;
            case "unknownRole": case "unknownDepartment":
                using (var scope = factory.Services.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
                    step["assigneeType"] = "RoleInDepartment";
                    step["assigneeUserId"] = null;
                    step["assigneeRoleId"] = (field == "unknownRole" ? Guid.NewGuid() : db.Roles.First().Id).ToString();
                    step["assigneeDepartmentId"] = (field == "unknownDepartment" ? Guid.NewGuid() : db.Departments.First().Id).ToString();
                }
                break;
            case "entityType": draft[field] = "Unknown"; break;
            case "assigneeType": case "onReject": step[field] = "Unknown"; break;
            case "foreignStepId": step["id"] = Guid.NewGuid().ToString(); break;
        }
        var response = await client.PostAsJsonAsync(Root + "/definitions", draft);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(400, problem!["status"]!.GetValue<int>());
        Assert.True(problem.ContainsKey("errors") || problem.ContainsKey("detail"));
    }

    [Fact]
    public async Task Count_ExcludesLockedUsers_BlocksEmptyGroup_AndGetWarnsAfterPersonnelChange()
    {
        Guid roleId, departmentId, lockedId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var department = new Department { Code = Guid.NewGuid().ToString(), Name = "Empty department" };
            var role = new Role { Code = Guid.NewGuid().ToString(), Name = "Approver" };
            var locked = new User { Username = Guid.NewGuid().ToString(), DepartmentId = department.Id, IsActive = false,
                UserRoles = [new UserRole { RoleId = role.Id }] };
            db.Departments.Add(department); db.Roles.Add(role); db.Users.Add(locked);
            await db.SaveChangesAsync();
            roleId = role.Id; departmentId = department.Id; lockedId = locked.Id;
        }
        async Task<int> Count(string query)
        {
            var result = await client.GetFromJsonAsync<JsonObject>(Root + "/count-assignees?" + query);
            return result!["count"]!.GetValue<int>();
        }
        Assert.Equal(1, await Count($"assigneeType=User&userId={userId}"));
        Assert.Equal(0, await Count($"assigneeType=User&userId={Guid.NewGuid()}"));
        Assert.Equal(0, await Count($"assigneeType=User&userId={lockedId}"));
        var groupQuery = $"assigneeType=RoleInDepartment&roleId={roleId}&departmentId={departmentId}";
        Assert.Equal(0, await Count(groupQuery));
        var draft = Draft();
        var step = draft["steps"]![0]!;
        step["assigneeType"] = "RoleInDepartment";
        step["assigneeUserId"] = null;
        step["assigneeRoleId"] = roleId.ToString(); step["assigneeDepartmentId"] = departmentId.ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root + "/definitions", draft)).StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            for (var i = 0; i < 2; i++) db.Users.Add(new User { Username = Guid.NewGuid().ToString(), DepartmentId = departmentId,
                UserRoles = [new UserRole { RoleId = roleId }] });
            await db.SaveChangesAsync();
        }
        Assert.Equal(2, await Count(groupQuery));
        draft["code"] = "WF_" + Guid.NewGuid().ToString("N");
        var saved = await CreateAsync(draft);
        Assert.Empty(saved["warnings"]!.AsArray());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            foreach (var user in await db.Users.Where(x => x.DepartmentId == departmentId).ToListAsync()) user.IsActive = false;
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, await Count(groupQuery));
        var detail = await client.GetFromJsonAsync<JsonObject>($"{Root}/definitions/{saved["id"]}");
        Assert.Single(detail!["warnings"]!.AsArray());
        var list = await client.GetFromJsonAsync<JsonArray>(Root + "/definitions");
        Assert.Single(list!.Single(x => x!["id"]!.GetValue<string>() == saved["id"]!.GetValue<string>())!["warnings"]!.AsArray());
        step["assigneeType"] = "User"; step["assigneeUserId"] = lockedId.ToString();
        step["assigneeRoleId"] = null; step["assigneeDepartmentId"] = null;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root + "/definitions", draft)).StatusCode);
    }

    [Theory]
    [InlineData(false, false, "User")]
    [InlineData(false, true, "User")]
    [InlineData(true, false, "User")]
    [InlineData(true, true, "User")]
    [InlineData(false, false, "RoleInDepartment")]
    [InlineData(false, true, "RoleInDepartment")]
    [InlineData(true, false, "RoleInDepartment")]
    [InlineData(true, true, "RoleInDepartment")]
    public async Task MissingAssignees_PostAndPut_Return400WithoutSaving(bool update, bool active, string mode)
    {
        var draft = Draft();
        JsonObject? original = update ? await CreateAsync(draft) : null;
        var candidate = original?.DeepClone().AsObject() ?? draft;
        candidate["isActive"] = active;
        var missing = Draft()["steps"]![0]!.DeepClone();
        missing["name"] = "Pháp chế";
        missing["stepOrder"] = 2;
        if (mode == "User") missing["assigneeUserId"] = Guid.NewGuid().ToString();
        else
        {
            using var scope = factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var department = new Department { Code = "EMPTY_" + Guid.NewGuid().ToString("N")[..10], Name = "Empty" };
            db.Departments.Add(department);
            await db.SaveChangesAsync();
            missing["assigneeType"] = mode; missing["assigneeUserId"] = null;
            missing["assigneeRoleId"] = db.Roles.First().Id.ToString();
            missing["assigneeDepartmentId"] = department.Id.ToString();
        }
        candidate["steps"]!.AsArray().Add(missing);
        // Report every empty step, even when earlier steps are valid.
        var another = missing.DeepClone(); another["stepOrder"] = 3; another["name"] = "Giám đốc";
        candidate["steps"]!.AsArray().Add(another);
        var response = update
            ? await client.PutAsJsonAsync($"{Root}/definitions/{original!["id"]}", candidate)
            : await client.PostAsJsonAsync(Root + "/definitions", candidate);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Contains("Bước 2 ('Pháp chế')", problem["detail"]!.GetValue<string>());
        Assert.Contains("Bước 3 ('Giám đốc')", problem["detail"]!.GetValue<string>());
        Assert.True(problem["errors"]!.AsObject().ContainsKey("steps[1].assignee"));
        Assert.True(problem["errors"]!.AsObject().ContainsKey("steps[2].assignee"));
        using var verify = factory.Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var code = candidate["code"]!.GetValue<string>();
        Assert.Equal(update ? 1 : 0, await context.WorkflowDefinitions.CountAsync(x => x.Code == code));
        if (update)
        {
            var retained = await client.GetFromJsonAsync<JsonObject>($"{Root}/definitions/{original!["id"]}");
            Assert.True(JsonNode.DeepEquals(original, retained));
        }
    }

    [Theory]
    [InlineData("GET", "/definitions")]
    [InlineData("GET", "/definitions/00000000-0000-0000-0000-000000000001")]
    [InlineData("GET", "/count-assignees?assigneeType=User&userId=00000000-0000-0000-0000-000000000001")]
    [InlineData("POST", "/definitions")]
    [InlineData("PUT", "/definitions/00000000-0000-0000-0000-000000000001")]
    public async Task EveryConfigurationEndpoint_RequiresAuthenticationAndPermission(string method, string path)
    {
        async Task<HttpStatusCode> Send()
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), Root + path);
            if (method != "GET") request.Content = JsonContent.Create(Draft());
            return (await client.SendAsync(request)).StatusCode;
        }
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, await Send());
        Authenticate("STAFF");
        Assert.Equal(HttpStatusCode.Forbidden, await Send());
    }

    [Fact]
    public async Task PermissionClaim_GrantsAccessWithoutAdminRole()
    {
        Authenticate("STAFF", permission: true);
        await CreateAsync(Draft());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Root + "/definitions")).StatusCode);
    }

    [Fact]
    public async Task DuplicateCode_MissingDefinition_MismatchedId_AndStaleVersion()
    {
        var draft = Draft();
        var saved = await CreateAsync(draft);
        var id = saved["id"]!.GetValue<string>();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(Root + "/definitions", draft)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/definitions/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"{Root}/definitions/{Guid.NewGuid()}", draft)).StatusCode);
        saved["id"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/definitions/{id}", saved)).StatusCode);
        saved["id"] = id;
        saved["version"] = 2;
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Root}/definitions/{id}", saved)).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("assigneeType=User")]
    [InlineData("assigneeType=Other")]
    [InlineData("assigneeType=RoleInDepartment&roleId=00000000-0000-0000-0000-000000000001")]
    [InlineData("assigneeType=User&userId=bad")]
    public async Task InvalidCountQuery_Returns400(string query) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Root + "/count-assignees?" + query)).StatusCode);
}
