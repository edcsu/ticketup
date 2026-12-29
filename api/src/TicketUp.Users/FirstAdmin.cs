using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TicketUp.SharedKernel;

namespace TicketUp.Users;

/// <summary>Creates the admin named in config, if there isn't one yet. It never changes an existing account.</summary>
internal sealed class FirstAdmin(IServiceScopeFactory scopes, IConfiguration config, ILogger<FirstAdmin> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        var email = config["Admin:Email"];
        var password = config["Admin:Password"];
        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password)) return;

        await using var scope = scopes.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

        if (!await roles.RoleExistsAsync(Roles.Admin))
            await roles.CreateAsync(new IdentityRole<Guid>(Roles.Admin) { Id = Guid.CreateVersion7() });
        if ((await users.GetUsersInRoleAsync(Roles.Admin)).Count > 0) return;

        if (await users.FindByEmailAsync(email) is not null)
        {
            logger.LogWarning("The admin email in config already has a normal account, so no admin was created.");
            return;
        }

        var admin = new AppUser { Id = Guid.CreateVersion7(), FullName = "Admin", UserName = email, Email = email, EmailConfirmed = true };
        var result = await users.CreateAsync(admin, password);
        if (result.Succeeded) result = await users.AddToRoleAsync(admin, Roles.Admin);

        if (result.Succeeded) logger.LogInformation("Created the first admin.");
        else logger.LogError("Could not create the first admin: {Errors}", string.Join(" ", result.Errors.Select(e => e.Description)));
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
