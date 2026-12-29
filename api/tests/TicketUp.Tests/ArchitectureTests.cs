using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using TicketUp.SharedKernel;
using TicketUp.SharedKernel.Data;
using TicketUp.Tests.Support;
using Xunit;

namespace TicketUp.Tests;

public class ArchitectureTests(TestApp app) : IClassFixture<TestApp>
{
    private List<Assembly> Modules => app.Services.GetRequiredService<ModuleRegistry>().Assemblies;

    [Fact]
    public void Modules_only_use_each_other_through_contracts()
    {
        string[] shared = ["TicketUp.SharedKernel", "TicketUp.Exports"];
        foreach (var module in Modules)
        {
            var bad = module.GetReferencedAssemblies().Select(a => a.Name!)
                .Where(n => n.StartsWith("TicketUp.") && !n.EndsWith(".Contracts") && !shared.Contains(n));
            bad.ShouldBeEmpty($"{module.GetName().Name} should not reach into another module.");
        }
    }

    [Fact]
    public void Tables_handlers_and_endpoints_stay_private()
    {
        foreach (var type in Modules.SelectMany(m => m.GetExportedTypes()).Where(t => t.Namespace?.EndsWith(".Migrations") != true))
        {
            type.IsAssignableTo(typeof(DbContext)).ShouldBeFalse(type.FullName);
            type.IsAssignableTo(typeof(IAuditableEntity)).ShouldBeFalse(type.FullName);
            type.IsAssignableTo(typeof(TicketUp.SharedKernel.Http.IEndpoint)).ShouldBeFalse(type.FullName);
            type.Name.EndsWith("Handler").ShouldBeFalse(type.FullName);
        }
    }

    [Fact]
    public async Task Migrations_match_the_code()
    {
        await using var scope = app.Services.CreateAsyncScope();
        foreach (var type in app.Services.GetRequiredService<ModuleRegistry>().DbContexts)
            ((DbContext)scope.ServiceProvider.GetRequiredService(type)).Database.HasPendingModelChanges().ShouldBeFalse($"{type.Name} needs a new migration.");
    }
}
