using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Qtkd.Api.Persistence;
using Qtkd.Modules.Identity.Entities;
using Qtkd.Modules.Identity.Services;
using Qtkd.Modules.Workflow.Entities;
using Qtkd.Modules.Workflow.Persistence;

namespace Qtkd.IntegrationTests;

[Trait("Database", "PostgreSQL")]
public class WorkflowConfigurationPostgresTests : IClassFixture<PostgresWorkflowFixture>
{
    private const string Root = "/api/v1/workflow";
    private readonly PostgresWorkflowFixture fixture;
    private readonly HttpClient client;
    private readonly Guid userId;

    public WorkflowConfigurationPostgresTests(PostgresWorkflowFixture fixture)
    {
        this.fixture = fixture;
        client = fixture.Factory.CreateClient();
        using var scope = fixture.Factory.Services.CreateScope();
        userId = scope.ServiceProvider.GetRequiredService<QtkdDbContext>().Users.First(x => x.IsActive).Id;
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateAccessToken(new User { Id = userId, Username = "task43-postgres" }, ["ADMIN"], []));
    }

    private JsonObject Draft(bool active = false, string type = "Addendum") => new()
    {
        ["code"] = "PG_" + Guid.NewGuid().ToString("N"), ["entityType"] = type,
        ["name"] = "PostgreSQL workflow", ["version"] = 1, ["isActive"] = active,
        ["steps"] = new JsonArray(new JsonObject
        {
            ["stepOrder"] = 1, ["name"] = "Review", ["assigneeType"] = "User",
            ["assigneeUserId"] = userId.ToString(), ["onReject"] = "RevisionRequested"
        })
    };

    private async Task<JsonObject> CreateAsync(JsonObject draft)
    {
        var response = await client.PostAsJsonAsync(Root + "/definitions", draft);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    [PostgresWorkflowFact]
    public async Task Migrations_ApplyCleanly_AndLiveWorkflowSchemaMatchesModel()
    {
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(db.GetService<IMigrationsAssembly>().Migrations.Keys.Order(),
            (await db.Database.GetAppliedMigrationsAsync()).Order());
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        var model = db.GetService<IDesignTimeModel>().Model;
        foreach (var entity in model.GetEntityTypes().Where(x => x.ClrType.Namespace == typeof(WorkflowDefinition).Namespace))
        {
            await using var columns = new NpgsqlCommand(
                """
                SELECT a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull
                FROM pg_attribute a
                JOIN pg_class t ON a.attrelid = t.oid
                JOIN pg_namespace n ON t.relnamespace = n.oid
                WHERE n.nspname = 'public' AND t.relname = @table AND a.attnum > 0 AND NOT a.attisdropped
                """, connection);
            columns.Parameters.AddWithValue("table", entity.GetTableName()!);
            var actual = new Dictionary<string, (string Type, bool Required)>();
            await using (var reader = await columns.ExecuteReaderAsync())
                while (await reader.ReadAsync()) actual.Add(reader.GetString(0), (reader.GetString(1), reader.GetBoolean(2)));
            var expected = entity.GetProperties().Select(x => x.GetColumnName()).Where(x => x != "xmin").ToHashSet();
            Assert.True(expected.SetEquals(actual.Keys), $"Columns differ for {entity.GetTableName()}");
            foreach (var property in entity.GetProperties().Where(x => x.GetColumnName() != "xmin"))
            {
                var column = actual[property.GetColumnName()!];
                Assert.Equal(property.GetColumnType(), column.Type);
                Assert.Equal(!property.IsNullable, column.Required);
            }
            foreach (var index in entity.GetIndexes())
            {
                await using var query = new NpgsqlCommand("SELECT indexdef FROM pg_indexes WHERE schemaname='public' AND indexname=@name", connection);
                query.Parameters.AddWithValue("name", index.GetDatabaseName()!);
                var sql = Assert.IsType<string>(await query.ExecuteScalarAsync());
                if (index.IsUnique) Assert.Contains("UNIQUE INDEX", sql);
                Assert.Contains("(" + string.Join(", ", index.Properties.Select(x => x.GetColumnName())) + ")", sql);
                if (index.GetFilter() is { } filter)
                {
                    Assert.Contains("WHERE", sql);
                    var actualFilter = sql[(sql.IndexOf(" WHERE ", StringComparison.Ordinal) + 7)..];
                    static string Normalize(string expression) => System.Text.RegularExpressions.Regex
                        .Replace(expression.Replace("::text", ""), "[\\s()\"]", "").ToLowerInvariant();
                    Assert.Equal(Normalize(filter), Normalize(actualFilter));
                }
            }
            foreach (var check in entity.GetCheckConstraints())
            {
                await using var query = new NpgsqlCommand("SELECT COUNT(*) FROM pg_constraint WHERE conname=@name AND contype='c'", connection);
                query.Parameters.AddWithValue("name", check.Name!);
                Assert.Equal(1L, await query.ExecuteScalarAsync());
            }
            foreach (var foreignKey in entity.GetForeignKeys())
            {
                await using var query = new NpgsqlCommand("SELECT COUNT(*) FROM pg_constraint WHERE conname=@name AND contype='f'", connection);
                query.Parameters.AddWithValue("name", foreignKey.GetConstraintName()!);
                Assert.Equal(1L, await query.ExecuteScalarAsync());
            }
        }
    }

    [PostgresWorkflowFact]
    public async Task UpdateActiveDefinition_IsAtomic_AndPreservesRunningInstanceAndOldSteps()
    {
        // TASK-75 seeds an active PriceList workflow. This scenario installs its own definition in the isolated fixture.
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            foreach (var definition in await db.WorkflowDefinitions.Where(x => x.EntityType == WorkflowEntityType.PriceList && x.IsActive).ToListAsync())
                definition.IsActive = false;
            await db.SaveChangesAsync();
        }
        var initial = Draft(true, "PriceList");
        for (var order = 2; order <= 3; order++)
        {
            var step = Draft()["steps"]![0]!.DeepClone();
            step["stepOrder"] = order;
            step["name"] = "Original step " + order;
            initial["steps"]!.AsArray().Add(step);
        }
        var saved = await CreateAsync(initial);
        var oldId = Guid.Parse(saved["id"]!.GetValue<string>());
        var oldStep = Guid.Parse(saved["steps"]![0]!["id"]!.GetValue<string>());
        Guid instanceId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var instance = new WorkflowInstance { DefinitionId = oldId, EntityType = WorkflowEntityType.PriceList,
                EntityId = Guid.NewGuid(), StartedByUserId = userId,
                Steps = [new WorkflowStepInstance { StepDefinitionId = oldStep, StepOrder = 1, AssigneeUserId = userId, Status = WorkflowStepStatus.Pending }] };
            db.WorkflowInstances.Add(instance);
            await db.SaveChangesAsync();
            instanceId = instance.Id;
        }
        // Remove step 2, move step 3 first and step 1 second, then add a new step 3.
        var reordered = new JsonArray(saved["steps"]![2]!.DeepClone(), saved["steps"]![0]!.DeepClone());
        reordered[0]!["stepOrder"] = 1;
        reordered[1]!["stepOrder"] = 2;
        reordered[1]!["name"] = "Revised step";
        saved["steps"] = reordered;
        var added = Draft()["steps"]![0]!.DeepClone();
        added["stepOrder"] = 3;
        saved["steps"]!.AsArray().Add(added);
        var response = await client.PutAsJsonAsync($"{Root}/definitions/{oldId}", saved);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var updated = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        Assert.Equal(2, updated["version"]!.GetValue<int>());
        Assert.Equal("Original step 3", updated["steps"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("Revised step", updated["steps"]![1]!["name"]!.GetValue<string>());
        Assert.NotEqual(oldId.ToString(), updated["id"]!.GetValue<string>());
        using var verify = fixture.Factory.Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.False((await context.WorkflowDefinitions.FindAsync(oldId))!.IsActive);
        Assert.Equal(1, await context.WorkflowDefinitions.CountAsync(x => x.EntityType == WorkflowEntityType.PriceList && x.IsActive));
        Assert.Equal("Review", (await context.WorkflowStepDefinitions.FindAsync(oldStep))!.Name);
        Assert.Equal(3, await context.WorkflowStepDefinitions.CountAsync(x => x.DefinitionId == oldId));
        var running = await context.WorkflowInstances.Include(x => x.Steps).SingleAsync(x => x.Id == instanceId);
        Assert.Equal(oldId, running.DefinitionId);
        Assert.Equal(oldStep, running.Steps.Single().StepDefinitionId);
        var historical = await client.GetAsync($"{Root}/definitions/{oldId}");
        Assert.Equal(HttpStatusCode.OK, historical.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Root}/definitions/{oldId}", saved)).StatusCode);
    }

    [PostgresWorkflowFact]
    public async Task FailedSecondSave_RollsBackDeactivation_AndAllNewRows()
    {
        // TASK-91 seeds an active workflow. This isolated scenario needs its own active definition.
        using (var setup = fixture.Factory.Services.CreateScope())
        {
            var workflow = setup.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            await workflow.WorkflowDefinitions.Where(x => x.EntityType == WorkflowEntityType.PaymentStatement && x.IsActive)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.IsActive, false));
        }
        var saved = await CreateAsync(Draft(true, "PaymentStatement"));
        var oldId = Guid.Parse(saved["id"]!.GetValue<string>());
        var code = saved["code"]!.GetValue<string>();
        fixture.Factory.Writes.FailNextDefinitionInsertWithRealForeignKeyViolation();
        var response = await client.PutAsJsonAsync($"{Root}/definitions/{oldId}", saved);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.True((await db.WorkflowDefinitions.FindAsync(oldId))!.IsActive);
        Assert.Equal(1, await db.WorkflowDefinitions.CountAsync(x => x.Code == code));
        Assert.Equal(1, await db.WorkflowStepDefinitions.CountAsync(x => x.DefinitionId == oldId));
    }

    [PostgresWorkflowFact]
    public async Task ConcurrentCreates_SameEntityType_OnlyOneActiveAndLoserReturns409()
    {
        // TASK-42 now also seeds an active Addendum workflow. The race needs an
        // initially unoccupied type; this fixture database is isolated to this class.
        using (var setupScope = fixture.Factory.Services.CreateScope())
        {
            var setupDb = setupScope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            foreach (var existing in await setupDb.WorkflowDefinitions.Where(x => x.EntityType == WorkflowEntityType.Addendum && x.IsActive).ToListAsync())
                existing.IsActive = false;
            await setupDb.SaveChangesAsync();
        }
        var first = Draft(true);
        var second = Draft(true);
        fixture.Factory.Writes.SynchronizeNextWrites(2);
        var responses = await Task.WhenAll(client.PostAsJsonAsync(Root + "/definitions", first),
            client.PostAsJsonAsync(Root + "/definitions", second));
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(x => x.StatusCode).Order());
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        Assert.Equal(1, await db.WorkflowDefinitions.CountAsync(x => x.EntityType == WorkflowEntityType.Addendum && x.IsActive));
    }

    [PostgresWorkflowFact]
    public async Task ConcurrentCreates_SameCode_UniqueCodeVersionReturns409()
    {
        var draft = Draft();
        var code = draft["code"]!.GetValue<string>();
        fixture.Factory.Writes.SynchronizeNextWrites(2);
        var responses = await Task.WhenAll(client.PostAsJsonAsync(Root + "/definitions", draft),
            client.PostAsJsonAsync(Root + "/definitions", draft.DeepClone()));
        Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(x => x.StatusCode).Order());
        using var scope = fixture.Factory.Services.CreateScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<WorkflowDbContext>().WorkflowDefinitions.CountAsync(x => x.Code == code));
    }

    [PostgresWorkflowFact]
    public async Task ConcurrentUpdates_SameVersion_XminPreventsLostUpdate()
    {
        var saved = await CreateAsync(Draft());
        var id = saved["id"]!.GetValue<string>();
        var code = saved["code"]!.GetValue<string>();
        var other = saved.DeepClone();
        saved["name"] = "Editor A";
        other["name"] = "Editor B";
        fixture.Factory.Writes.SynchronizeNextWrites(2);
        var responses = await Task.WhenAll(client.PutAsJsonAsync($"{Root}/definitions/{id}", saved),
            client.PutAsJsonAsync($"{Root}/definitions/{id}", other));
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(x => x.StatusCode).Order());
        var conflict = await responses.Single(x => x.StatusCode == HttpStatusCode.Conflict).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Contains("người khác cập nhật", conflict!["detail"]!.GetValue<string>());
        using var scope = fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var versions = await db.WorkflowDefinitions.Where(x => x.Code == code).OrderBy(x => x.Version).ToListAsync();
        Assert.Equal(new[] { 1, 2 }, versions.Select(x => x.Version));
    }

    [PostgresWorkflowFact]
    public async Task DatabaseConstraints_RejectInvalidRowsWithoutApiPrechecks()
    {
        var saved = await CreateAsync(Draft());
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        async Task Violation(string sql, string state, string constraint)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("id", Guid.NewGuid());
            command.Parameters.AddWithValue("definition", Guid.Parse(saved["id"]!.GetValue<string>()));
            command.Parameters.AddWithValue("user", userId);
            command.Parameters.AddWithValue("code", saved["code"]!.GetValue<string>());
            var exception = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(state, exception.SqlState);
            Assert.Equal(constraint, exception.ConstraintName);
        }
        await Violation("INSERT INTO public.workflow_definitions(id,code,entity_type,name,version,is_active,created_at) VALUES(@id,@code,'Addendum','Duplicate',1,false,now())",
            PostgresErrorCodes.UniqueViolation, "uq_workflow_definitions_code_version");
        await Violation("INSERT INTO public.workflow_definitions(id,code,entity_type,name,version,is_active,created_at) VALUES(@id,'PG_BAD_VERSION','Addendum','Bad',0,false,now())",
            PostgresErrorCodes.CheckViolation, "ck_workflow_definitions_version");
        await Violation("INSERT INTO public.workflow_definitions(id,code,entity_type,name,version,is_active,created_at) VALUES(@id,'PG_DUP_ACTIVE','Contract','Duplicate',1,true,now())",
            PostgresErrorCodes.UniqueViolation, "uq_workflow_definitions_entity_type_active");
        await Violation("INSERT INTO public.workflow_step_definitions(id,definition_id,step_order,name,assignee_type,assignee_user_id,on_reject,created_at) VALUES(@id,@definition,1,'Duplicate','User',@user,'Rejected',now())",
            PostgresErrorCodes.UniqueViolation, "uq_workflow_step_definitions_definition_id_step_order");
        await Violation("INSERT INTO public.workflow_step_definitions(id,definition_id,step_order,name,assignee_type,on_reject,created_at) VALUES(@id,@definition,2,'No assignee','User','Rejected',now())",
            PostgresErrorCodes.CheckViolation, "ck_workflow_step_definitions_assignee_by_type");
    }

    [PostgresWorkflowFact]
    public async Task CountAssignees_UsesRealIdentityJoins_AndGetWarnsAfterPersonnelChange()
    {
        Guid roleId, departmentId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var department = new Department { Code = "PG_" + Guid.NewGuid().ToString("N")[..12], Name = "Test department" };
            var role = new Role { Code = "PG_" + Guid.NewGuid().ToString("N")[..12], Name = "Reviewer" };
            db.Departments.Add(department); db.Roles.Add(role);
            await db.SaveChangesAsync();
            roleId = role.Id; departmentId = department.Id;
        }
        var query = $"{Root}/count-assignees?assigneeType=RoleInDepartment&roleId={roleId}&departmentId={departmentId}";
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonObject>(query))!["count"]!.GetValue<int>());
        var draft = Draft();
        var step = draft["steps"]![0]!;
        step["assigneeType"] = "RoleInDepartment"; step["assigneeUserId"] = null;
        step["assigneeRoleId"] = roleId.ToString(); step["assigneeDepartmentId"] = departmentId.ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root + "/definitions", draft)).StatusCode);
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            for (var i = 0; i < 3; i++) db.Users.Add(new User { Username = "PG_" + Guid.NewGuid().ToString("N"),
                Email = Guid.NewGuid().ToString("N") + "@test.local", FullName = "Test", PasswordHash = "unused",
                DepartmentId = departmentId, IsActive = i < 2, UserRoles = [new UserRole { RoleId = roleId }] });
            await db.SaveChangesAsync();
        }
        Assert.Equal(2, (await client.GetFromJsonAsync<JsonObject>(query))!["count"]!.GetValue<int>());
        var saved = await CreateAsync(draft);
        Assert.Empty(saved["warnings"]!.AsArray());
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            foreach (var user in await db.Users.Where(x => x.DepartmentId == departmentId).ToListAsync()) user.IsActive = false;
            await db.SaveChangesAsync();
        }
        Assert.Equal(0, (await client.GetFromJsonAsync<JsonObject>(query))!["count"]!.GetValue<int>());
        var detail = await client.GetFromJsonAsync<JsonObject>($"{Root}/definitions/{saved["id"]}");
        Assert.Single(detail!["warnings"]!.AsArray());
        var list = await client.GetFromJsonAsync<JsonArray>(Root + "/definitions");
        Assert.Single(list!.Single(x => x!["id"]!.GetValue<string>() == saved["id"]!.GetValue<string>())!["warnings"]!.AsArray());
    }

    [PostgresWorkflowFact]
    public async Task MissingAssignees_PostAndPut_ActiveAndInactive_Return400WithoutAnyWrites()
    {
        Guid departmentId, roleId;
        using (var scope = fixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();
            var department = new Department { Code = "EMPTY_" + Guid.NewGuid().ToString("N")[..10], Name = "Empty department" };
            db.Departments.Add(department);
            await db.SaveChangesAsync();
            departmentId = department.Id; roleId = db.Roles.First().Id;
        }
        foreach (var update in new[] { false, true })
        foreach (var active in new[] { false, true })
        foreach (var mode in new[] { "User", "RoleInDepartment" })
        {
            var draft = Draft();
            var original = update ? await CreateAsync(draft) : null;
            var candidate = original?.DeepClone().AsObject() ?? draft;
            candidate["isActive"] = active;
            var missing = Draft()["steps"]![0]!.DeepClone();
            missing["name"] = "Pháp chế"; missing["stepOrder"] = 2;
            if (mode == "User") missing["assigneeUserId"] = Guid.NewGuid().ToString();
            else
            {
                missing["assigneeType"] = mode; missing["assigneeUserId"] = null;
                missing["assigneeRoleId"] = roleId.ToString(); missing["assigneeDepartmentId"] = departmentId.ToString();
            }
            candidate["steps"]!.AsArray().Add(missing);
            var another = missing.DeepClone(); another["stepOrder"] = 3; another["name"] = "Giám đốc";
            candidate["steps"]!.AsArray().Add(another);
            using var scope = fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<WorkflowDbContext>();
            var beforeDefinitions = await db.WorkflowDefinitions.CountAsync();
            var beforeSteps = await db.WorkflowStepDefinitions.CountAsync();
            var response = update
                ? await client.PutAsJsonAsync($"{Root}/definitions/{original!["id"]}", candidate)
                : await client.PostAsJsonAsync(Root + "/definitions", candidate);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
            Assert.Contains("Bước 2 ('Pháp chế')", problem["detail"]!.GetValue<string>());
            Assert.Contains("Bước 3 ('Giám đốc')", problem["detail"]!.GetValue<string>());
            Assert.True(problem["errors"]!.AsObject().ContainsKey("steps[1].assignee"));
            Assert.True(problem["errors"]!.AsObject().ContainsKey("steps[2].assignee"));
            Assert.Equal(beforeDefinitions, await db.WorkflowDefinitions.CountAsync());
            Assert.Equal(beforeSteps, await db.WorkflowStepDefinitions.CountAsync());
            if (update)
            {
                var retained = await client.GetFromJsonAsync<JsonObject>($"{Root}/definitions/{original!["id"]}");
                Assert.True(JsonNode.DeepEquals(original, retained));
            }
        }
        // A rejected PUT must also leave an already-active definition and its xmin untouched.
        using var verify = fixture.Factory.Services.CreateScope();
        var context = verify.ServiceProvider.GetRequiredService<WorkflowDbContext>();
        var current = await context.WorkflowDefinitions.AsNoTracking().FirstAsync(x => x.EntityType == WorkflowEntityType.Contract && x.IsActive);
        var invalidUpdate = Draft();
        invalidUpdate["id"] = current.Id.ToString(); invalidUpdate["code"] = current.Code;
        invalidUpdate["entityType"] = "Contract"; invalidUpdate["version"] = current.Version; invalidUpdate["isActive"] = false;
        invalidUpdate["steps"]![0]!["assigneeUserId"] = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"{Root}/definitions/{current.Id}", invalidUpdate)).StatusCode);
        var after = await context.WorkflowDefinitions.AsNoTracking().SingleAsync(x => x.Id == current.Id);
        Assert.True(after.IsActive);
        Assert.Equal(current.RowVersion, after.RowVersion);
        Assert.Equal(current.UpdatedAt, after.UpdatedAt);
    }

    [PostgresWorkflowFact]
    public async Task HttpContract_Enforces401_403_400_404_AndReturnsDefinitionList()
    {
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Root + "/definitions")).StatusCode);
        using var scope = fixture.Factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateAccessToken(new User { Id = userId, Username = "reviewer" }, ["STAFF"], []));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Root + "/definitions", Draft())).StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            jwt.GenerateAccessToken(new User { Id = userId, Username = "admin" }, ["ADMIN"], []));
        var invalid = Draft();
        invalid["code"] = new string('X', 51);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(Root + "/definitions", invalid)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Root}/definitions/{Guid.NewGuid()}")).StatusCode);
        var created = await CreateAsync(Draft());
        var list = await client.GetFromJsonAsync<JsonArray>(Root + "/definitions");
        Assert.Contains(list!, x => x!["id"]!.GetValue<string>() == created["id"]!.GetValue<string>());
    }
}
