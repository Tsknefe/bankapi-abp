﻿using System.Linq;
using System.Threading.Tasks;
using Volo.Abp;
using Volo.Abp.Authorization.Permissions;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Guids;
using Volo.Abp.Identity;
using Volo.Abp.PermissionManagement;

namespace BankApiAbp.Banking;

public class BankingPermissionDataSeedContributor : IDataSeedContributor, ITransientDependency
{
    public const string CustomerRoleName = "customer";

    private readonly IPermissionDataSeeder _permissionDataSeeder;
    private readonly IIdentityRoleRepository _roleRepository;
    private readonly IdentityRoleManager _roleManager;
    private readonly IGuidGenerator _guidGenerator;

    public BankingPermissionDataSeedContributor(
        IPermissionDataSeeder permissionDataSeeder,
        IIdentityRoleRepository roleRepository,
        IdentityRoleManager roleManager,
        IGuidGenerator guidGenerator)
    {
        _permissionDataSeeder = permissionDataSeeder;
        _roleRepository = roleRepository;
        _roleManager = roleManager;
        _guidGenerator = guidGenerator;
    }

    // Müşterinin kendi verisi üzerinde yapabildiği işlemler.
    // Kart açma serbest ama limit sunucuda belirlenir.
    // Para yaratan (Deposit, SetInitialBalance, SetLimit) ve tüm sistemi gören
    // (AdminList, Events) izinler bilerek bu listede yok.
    public static readonly string[] CustomerPermissions =
    {
        BankingPermissions.Customers.Default,
        BankingPermissions.Customers.Create,
        BankingPermissions.Customers.Read,
        BankingPermissions.Customers.List,

        BankingPermissions.Accounts.Default,
        BankingPermissions.Accounts.Create,
        BankingPermissions.Accounts.Read,
        BankingPermissions.Accounts.List,
        BankingPermissions.Accounts.Transfer,
        BankingPermissions.Accounts.Withdraw,
        BankingPermissions.Accounts.Statement,
        BankingPermissions.Accounts.Summary,
        BankingPermissions.Accounts.TopUp,

        BankingPermissions.DebitCards.Default,
        BankingPermissions.DebitCards.Create,
        BankingPermissions.DebitCards.Read,
        BankingPermissions.DebitCards.List,
        BankingPermissions.DebitCards.Spend,
        BankingPermissions.DebitCards.SpendSummary,

        BankingPermissions.CreditCards.Default,
        BankingPermissions.CreditCards.Create,
        BankingPermissions.CreditCards.Read,
        BankingPermissions.CreditCards.List,
        BankingPermissions.CreditCards.Spend,
        BankingPermissions.CreditCards.Pay,
        BankingPermissions.CreditCards.SpendSummary,

        BankingPermissions.Transactions.Default,
        BankingPermissions.Transactions.List,
        BankingPermissions.Transactions.Read,

        BankingPermissions.Dashboard.Default,
        BankingPermissions.Dashboard.Summary
    };

    public static readonly string[] StaffOnlyPermissions =
    {
        BankingPermissions.Accounts.Deposit,
        BankingPermissions.Accounts.SetInitialBalance,

        BankingPermissions.DebitCards.AdminList,

        BankingPermissions.CreditCards.AdminList,
        BankingPermissions.CreditCards.SetLimit,

        BankingPermissions.Events.Default,
        BankingPermissions.Events.Manage,

        BankingPermissions.Reconciliation.Default,
        BankingPermissions.Reconciliation.Run,
        BankingPermissions.Reconciliation.Adjust
    };

    public async Task SeedAsync(DataSeedContext context)
    {
        await SeedAdminAsync();
        await SeedCustomerRoleAsync(context);
    }

    private async Task SeedAdminAsync()
    {
        var adminRole =
            await _roleRepository.FindByNormalizedNameAsync("ADMIN")
            ?? await _roleRepository.FindByNormalizedNameAsync("ADMINISTRATOR");

        if (adminRole == null)
            return;

        var permissions = new string[CustomerPermissions.Length + StaffOnlyPermissions.Length];
        CustomerPermissions.CopyTo(permissions, 0);
        StaffOnlyPermissions.CopyTo(permissions, CustomerPermissions.Length);

        await _permissionDataSeeder.SeedAsync(
            providerName: RolePermissionValueProvider.ProviderName,
            providerKey: adminRole.Name!,
            grantedPermissions: permissions);
    }

    // Kendi kendine kayıt olan kullanıcılar bu rolü otomatik alır (IsDefault).
    // Böylece bankacılık yapmak için kimseye admin rolü vermek gerekmez.
    private async Task SeedCustomerRoleAsync(DataSeedContext context)
    {
        var role = await _roleRepository.FindByNormalizedNameAsync(CustomerRoleName.ToUpperInvariant());

        if (role == null)
        {
            role = new IdentityRole(_guidGenerator.Create(), CustomerRoleName, context.TenantId)
            {
                IsDefault = true,
                IsPublic = true
            };

            var result = await _roleManager.CreateAsync(role);
            if (!result.Succeeded)
            {
                throw new AbpException(
                    "Customer rolü oluşturulamadı: " +
                    string.Join(" | ", result.Errors.Select(e => $"{e.Code}:{e.Description}")));
            }
        }

        await _permissionDataSeeder.SeedAsync(
            providerName: RolePermissionValueProvider.ProviderName,
            providerKey: role.Name!,
            grantedPermissions: CustomerPermissions,
            tenantId: context.TenantId);
    }
}
