using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;
using Volo.Abp.Uow;
using BankApiAbp.Banking;
namespace BankApiAbp.DbMigrator;

public class TestUserPasswordSeeder : ITransientDependency
{
    private readonly IdentityUserManager _userManager;
    private readonly IdentityRoleManager _roleManager;
    private readonly IPermissionDataSeeder _permissionDataSeeder;
    private readonly ILogger<TestUserPasswordSeeder> _logger;

    public TestUserPasswordSeeder(
        IdentityUserManager userManager,
        IdentityRoleManager roleManager,
        IPermissionDataSeeder permissionDataSeeder,
        ILogger<TestUserPasswordSeeder> logger)
    {
        _userManager = userManager;
        _roleManager = roleManager;
        _permissionDataSeeder = permissionDataSeeder;
        _logger = logger;
    }

    [UnitOfWork]
    public async Task SeedAsync()
    {
        var adminRole = await EnsureAdminRoleAsync();

        await EnsureUserAsync(
            "admin",
            "admin@bankapi.local",
            "Admin123*",
            adminRole.Name!,
            isAdmin: true);

        await EnsureUserAsync(
            "test_basic",
            "test_basic@bankapi.local",
            "Admin123*",
            adminRole.Name!,
            isAdmin: false);

        await EnsureUserAsync(
            "test_ratelimit",
            "test_ratelimit@bankapi.local",
            "Admin123*",
            adminRole.Name!,
            isAdmin: false);

        await EnsureUserAsync(
            "test_concurrent",
            "test_concurrent@bankapi.local",
            "Admin123*",
            adminRole.Name!,
            isAdmin: false);
    }
    private async Task<IdentityRole> EnsureAdminRoleAsync()
    {
        var adminRole =
            await _roleManager.FindByNameAsync("admin")
            ?? await _roleManager.FindByNameAsync("administrator");

        if (adminRole == null)
        {
            adminRole = new IdentityRole(
                Guid.Parse("99999999-9999-9999-9999-999999999999"),
                "admin");

            var createRoleResult = await _roleManager.CreateAsync(adminRole);
            EnsureSucceeded(createRoleResult, "admin rolü oluşturulamadı");
        }

        return adminRole;
    }

    private async Task EnsureUserAsync(
        string username,
        string email,
        string password,
        string roleName,
        bool isAdmin)
    {
        var user =
            await _userManager.FindByNameAsync(username)
            ?? await _userManager.FindByEmailAsync(email);

        if (user == null)
        {
            user = new IdentityUser(Guid.NewGuid(), username, email);

            var createResult = await _userManager.CreateAsync(user, password);
            EnsureSucceeded(createResult, "kullanıcı oluşturulamadı");

            _logger.LogInformation("Runtime user created: {Username}", username);
        }
        else
        {
            var hasPassword = await _userManager.HasPasswordAsync(user);

            if (hasPassword)
            {
                var removePasswordResult = await _userManager.RemovePasswordAsync(user);

                if (!removePasswordResult.Succeeded)
                {
                    throw new Exception(
                        $"Kullanıcının şifresi silinemedi: {username} => " +
                        string.Join(" | ", removePasswordResult.Errors.Select(x => $"{x.Code}:{x.Description}")));
                }
            }

            var addPasswordResult = await _userManager.AddPasswordAsync(user, password);
            EnsureSucceeded(addPasswordResult, "şifre atanamadı");

            _logger.LogInformation("Runtime user password reset: {Username}", username);
        }

        var inRole = await _userManager.IsInRoleAsync(user, roleName);

        if (isAdmin)
        {
            if (!inRole)
            {
                var addRoleResult = await _userManager.AddToRoleAsync(user, roleName);
                EnsureSucceeded(addRoleResult, "kullanıcı role eklenemedi");
            }

            await _permissionDataSeeder.SeedAsync(
                UserPermissionValueProvider.ProviderName,
                user.Id.ToString(),
                new[]
                {
                    BankingPermissions.CreditCards.AdminList,
                    BankingPermissions.DebitCards.AdminList,

                    BankingPermissions.DebitCards.List,
                    BankingPermissions.DebitCards.Read,
                    BankingPermissions.CreditCards.List,
                    BankingPermissions.CreditCards.Read
                });
        }
        else
        {
            await _permissionDataSeeder.SeedAsync(
                UserPermissionValueProvider.ProviderName,
                user.Id.ToString(),
                new[]
                {
                    BankingPermissions.DebitCards.List,
                    BankingPermissions.DebitCards.Read,
                    BankingPermissions.DebitCards.Spend,
                    BankingPermissions.DebitCards.SpendSummary,

                    BankingPermissions.CreditCards.List,
                    BankingPermissions.CreditCards.Read,
                    BankingPermissions.CreditCards.Spend,
                    BankingPermissions.CreditCards.Pay,
                    BankingPermissions.CreditCards.SpendSummary                });
        }
    }

    // Üretim kodunda test kütüphanesi (FluentAssertions) kullanmamak için düz kontrol.
    private static void EnsureSucceeded(Microsoft.AspNetCore.Identity.IdentityResult result, string what)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Seed başarısız, {what}: " +
                string.Join(" | ", result.Errors.Select(x => $"{x.Code}:{x.Description}")));
        }
    }
}
