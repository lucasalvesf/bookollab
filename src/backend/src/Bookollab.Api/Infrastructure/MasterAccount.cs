using Bookollab.Api.Domain.Users;
using Microsoft.AspNetCore.Identity;

namespace Bookollab.Api.Infrastructure;

/// <summary>Platform-wide roles (Identity roles, carried in the JWT).</summary>
public static class GlobalRoles
{
    /// <summary>The platform owner's account: full access to every community, outside the common rules.</summary>
    public const string Master = "Master";
}

/// <summary>
/// Creates (or repairs) the master account at startup from configuration: <c>Master:Email</c>, <c>Master:UserName</c>
/// and <c>Master:Password</c> (dev: user-secrets; production: environment variables). Without them nothing happens.
/// The password is never stored in the repository.
/// </summary>
public sealed class MasterAccountSeeder(IServiceScopeFactory scopes, IConfiguration config, ILogger<MasterAccountSeeder> log) : IHostedService
{
    public async Task StartAsync(CancellationToken ct)
    {
        var email = config["Master:Email"];
        var password = config["Master:Password"];
        var handle = (config["Master:UserName"] ?? "master").Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)) return;

        await using var scope = scopes.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();

        if (!await roles.RoleExistsAsync(GlobalRoles.Master))
            await roles.CreateAsync(new IdentityRole<Guid>(GlobalRoles.Master));

        var user = await users.FindByEmailAsync(email);
        if (user is null)
        {
            user = new User
            {
                UserName = handle,
                Email = email.Trim(),
                EmailConfirmed = true,
                DisplayName = config["Master:DisplayName"] ?? "Master",
                BirthDate = new DateOnly(1990, 1, 1),
            };
            var created = await users.CreateAsync(user, password);
            if (!created.Succeeded)
            {
                log.LogError("Could not create the master account: {Errors}", string.Join("; ", created.Errors.Select(e => e.Description)));
                return;
            }
            log.LogInformation("Master account created.");
        }
        if (!await users.IsInRoleAsync(user, GlobalRoles.Master))
            await users.AddToRoleAsync(user, GlobalRoles.Master);
    }

    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
}
