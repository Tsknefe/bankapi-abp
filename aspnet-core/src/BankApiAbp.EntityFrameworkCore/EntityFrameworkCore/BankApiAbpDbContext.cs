using BankApiAbp.Banking;
using BankApiAbp.Banking.Messaging;
using BankApiAbp.Cards;
using BankApiAbp.Entities;
using Microsoft.EntityFrameworkCore;
using Volo.Abp.AuditLogging.EntityFrameworkCore;
using Volo.Abp.BackgroundJobs.EntityFrameworkCore;
using Volo.Abp.Data;
using Volo.Abp.DependencyInjection;
using Volo.Abp.EntityFrameworkCore;
using Volo.Abp.EntityFrameworkCore.DistributedEvents;
using Volo.Abp.EntityFrameworkCore.Modeling;
using Volo.Abp.FeatureManagement.EntityFrameworkCore;
using Volo.Abp.Identity;
using Volo.Abp.Identity.EntityFrameworkCore;
using Volo.Abp.OpenIddict.EntityFrameworkCore;
using Volo.Abp.PermissionManagement.EntityFrameworkCore;
using Volo.Abp.SettingManagement.EntityFrameworkCore;
using Volo.Abp.TenantManagement;
using Volo.Abp.TenantManagement.EntityFrameworkCore;

namespace BankApiAbp.EntityFrameworkCore;

[ReplaceDbContext(typeof(IIdentityDbContext))]
[ReplaceDbContext(typeof(ITenantManagementDbContext))]
[ConnectionStringName("Default")]
public class BankApiAbpDbContext :
    AbpDbContext<BankApiAbpDbContext>,
    IIdentityDbContext,
    ITenantManagementDbContext,
    IHasEventInbox,
    IHasEventOutbox
{
    public DbSet<IdentityUser> Users { get; set; }
    public DbSet<IdentityRole> Roles { get; set; }
    public DbSet<IdentityClaimType> ClaimTypes { get; set; }
    public DbSet<OrganizationUnit> OrganizationUnits { get; set; }
    public DbSet<IdentitySecurityLog> SecurityLogs { get; set; }
    public DbSet<IdentityLinkUser> LinkUsers { get; set; }
    public DbSet<IdentityUserDelegation> UserDelegations { get; set; }
    public DbSet<IdentitySession> Sessions { get; set; }

    public DbSet<Customer> Customers { get; set; }
    public DbSet<Account> Accounts { get; set; }
    public DbSet<DebitCard> DebitCards { get; set; }
    public DbSet<CreditCard> CreditCards { get; set; }
    public DbSet<BankApiAbp.Transactions.Transaction> Transactions { get; set; }

    public DbSet<Tenant> Tenants { get; set; }
    public DbSet<TenantConnectionString> TenantConnectionStrings { get; set; }
    public DbSet<BankingIdempotencyRecord> BankingIdempotencyRecords { get; set; }
    public DbSet<LedgerEntry> LedgerEntries { get; set; }
    public DbSet<BankApiAbp.Payments.TopUpRequest> TopUpRequests { get; set; }
    public DbSet<BankApiAbp.Payments.PaymentWebhookEvent> PaymentWebhookEvents { get; set; }
    public DbSet<BankApiAbp.Reconciliation.ReconciliationRun> ReconciliationRuns { get; set; }
    public DbSet<BankApiAbp.Reconciliation.LedgerAdjustment> LedgerAdjustments { get; set; }
    public DbSet<BankApiAbp.Reconciliation.LedgerChainBreakAcknowledgement> LedgerChainBreakAcknowledgements { get; set; }

    public DbSet<IncomingEventRecord> IncomingEvents { get; set; }
    public DbSet<OutgoingEventRecord> OutgoingEvents { get; set; }

    public DbSet<InboxMessage> InboxMessages { get; set; }

    public DbSet<TransferAuditLog> TransferAuditLogs { get; set; }

    public DbSet<TransferNotificationLog> TransferNotificationLogs { get; set; }

    public BankApiAbpDbContext(DbContextOptions<BankApiAbpDbContext> options)
        : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.ConfigurePermissionManagement();
        builder.ConfigureSettingManagement();
        builder.ConfigureBackgroundJobs();
        builder.ConfigureAuditLogging();
        builder.ConfigureIdentity();
        builder.ConfigureOpenIddict();
        builder.ConfigureFeatureManagement();
        builder.ConfigureTenantManagement();

        builder.ConfigureEventInbox();
        builder.ConfigureEventOutbox();

        builder.ConfigureBankApiAbp();
        builder.ConfigureBanking();

        builder.Entity<LedgerEntry>(b =>
        {
            b.ToTable("AppLedgerEntries");

            b.ConfigureByConvention();

            b.Property(x => x.Description).HasMaxLength(256);
            b.Property(x => x.Amount).HasColumnType("numeric(18,2)");
            b.Property(x => x.BalanceAfter).HasColumnType("numeric(18,2)");
        });

        builder.Entity<BankApiAbp.Payments.TopUpRequest>(b =>
        {
            b.ToTable("AppTopUpRequests");
            b.ConfigureByConvention();

            b.Property(x => x.Amount).HasColumnType("numeric(18,2)");
            b.Property(x => x.Currency).IsRequired().HasMaxLength(3);
            b.Property(x => x.Provider).IsRequired().HasMaxLength(64);
            b.Property(x => x.Status).IsRequired().HasMaxLength(32);
            b.Property(x => x.ProviderPaymentId).HasMaxLength(128);
            b.Property(x => x.FailureReason).HasMaxLength(256);

            b.HasIndex(x => x.UserId);
            b.HasIndex(x => x.AccountId);

            b.HasOne<Account>()
                .WithMany()
                .HasForeignKey(x => x.AccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<BankApiAbp.Payments.PaymentWebhookEvent>(b =>
        {
            b.ToTable("AppPaymentWebhookEvents");
            b.ConfigureByConvention();

            b.Property(x => x.Provider).IsRequired().HasMaxLength(64);
            b.Property(x => x.ProviderEventId).IsRequired().HasMaxLength(128);
            b.Property(x => x.EventType).IsRequired().HasMaxLength(64);
            b.Property(x => x.PayloadHash).IsRequired().HasMaxLength(64);
            b.Property(x => x.Outcome).IsRequired().HasMaxLength(32);
            b.Property(x => x.Detail).HasMaxLength(256);

            // Aynı olay iki kez işlenemez: veritabanı seviyesinde garanti.
            b.HasIndex(x => new { x.Provider, x.ProviderEventId }).IsUnique();
            b.HasIndex(x => x.TopUpId);
        });

        builder.Entity<BankApiAbp.Reconciliation.ReconciliationRun>(b =>
        {
            b.ToTable("AppReconciliationRuns");
            b.ConfigureByConvention();

            b.Property(x => x.Trigger).IsRequired().HasMaxLength(128);
            b.Ignore(x => x.IsClean);
            b.HasIndex(x => x.StartedAt);
        });

        builder.Entity<BankApiAbp.Reconciliation.LedgerAdjustment>(b =>
        {
            b.ToTable("AppLedgerAdjustments");
            b.ConfigureByConvention();

            b.Property(x => x.Reason).IsRequired().HasMaxLength(BankApiAbp.Reconciliation.LedgerAdjustment.MaxReasonLength);
            b.Property(x => x.Difference).HasColumnType("numeric(18,2)");
            b.HasIndex(x => x.AccountId);
            b.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<BankApiAbp.Reconciliation.LedgerChainBreakAcknowledgement>(b =>
        {
            b.ToTable("AppLedgerChainBreakAcknowledgements");
            b.ConfigureByConvention();

            b.Property(x => x.Expected).HasColumnType("numeric(18,2)");
            b.Property(x => x.Actual).HasColumnType("numeric(18,2)");
            b.HasIndex(x => x.LedgerEntryId);
            b.HasOne<BankApiAbp.Reconciliation.LedgerAdjustment>().WithMany().HasForeignKey(x => x.AdjustmentId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}