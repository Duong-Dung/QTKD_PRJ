using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Qtkd.Api.Extensions;
using Qtkd.Api.Persistence;
using Xunit;

namespace Qtkd.IntegrationTests;

public class SeedEnvironmentTests
{
    private static WebApplication BuildTestApp(string environmentName, string dbName, bool seedOnStartup = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environmentName
        });

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:SeedOnStartup"] = seedOnStartup.ToString(),
            ["Database:MigrateOnStartup"] = "true"
        });

        builder.Services.AddDbContext<QtkdDbContext>(options =>
            options.UseInMemoryDatabase(dbName));

        return builder.Build();
    }

    [Fact]
    public async Task SeedQtkdDataAsync_InProduction_ShouldNotSeedSampleData()
    {
        var dbName = $"ProdSeedCheck_{Guid.NewGuid()}";
        await using var app = BuildTestApp(Environments.Production, dbName, seedOnStartup: true);

        await app.SeedQtkdDataAsync();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();

        Assert.Equal(0, await db.Departments.CountAsync());
        Assert.Equal(0, await db.Users.CountAsync());
        Assert.Equal(0, await db.WorkflowDefinitions.CountAsync());
    }

    [Fact]
    public async Task SeedQtkdDataAsync_InDevelopment_ShouldSeedWorkflowAndTwoKdManagers()
    {
        var dbName = $"DevSeedCheck_{Guid.NewGuid()}";
        await using var app = BuildTestApp(Environments.Development, dbName, seedOnStartup: true);

        await app.SeedQtkdDataAsync();

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QtkdDbContext>();

        var wf = await db.WorkflowDefinitions
            .Include(w => w.Steps)
            .SingleAsync(w => w.Code == "CONTRACT_APPROVAL" && w.Version == 1);

        Assert.Equal(3, wf.Steps.Count);

        var kdManagerCount = await db.Users
            .CountAsync(u => u.Department != null && u.Department.Code == "KD"
                && u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code == "MANAGER"));
        Assert.True(kdManagerCount >= 2);
    }
}
