using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Persistence;

public sealed class GatewayDbContext(DbContextOptions<GatewayDbContext> options)
    : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<ClientApplication> ClientApplications => Set<ClientApplication>();
    public DbSet<ApiCredential> ApiCredentials => Set<ApiCredential>();
    public DbSet<SmsProvider> SmsProviders => Set<SmsProvider>();
    public DbSet<SmsMessage> SmsMessages => Set<SmsMessage>();
    public DbSet<SmsDeliveryAttempt> SmsDeliveryAttempts => Set<SmsDeliveryAttempt>();
    public DbSet<SmsStatusChange> SmsStatusChanges => Set<SmsStatusChange>();
    public DbSet<ProviderDeliveryEvent> ProviderDeliveryEvents => Set<ProviderDeliveryEvent>();
    public DbSet<UsagePolicy> UsagePolicies => Set<UsagePolicy>();
    public DbSet<GatewaySettings> GatewaySettings => Set<GatewaySettings>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<EmailSettings> EmailSettings => Set<EmailSettings>();
    public DbSet<EmailTransport> EmailTransports => Set<EmailTransport>();
    public DbSet<EmailApplication> EmailApplications => Set<EmailApplication>();
    public DbSet<EmailMessage> EmailMessages => Set<EmailMessage>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder)
    {
        builder.Properties<DateTime>().HaveConversion<UtcValueConverter>();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<EmailSettings>().Property(row => row.Hostname).HasMaxLength(253);
        builder.Entity<ClientApplication>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(100).UseCollation("NOCASE");
            entity.HasIndex(x => x.Name).IsUnique();
            entity.Property(x => x.Description).HasMaxLength(500);
        });
        builder.Entity<ApiCredential>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(100);
            entity.Property(x => x.KeyPrefix).HasMaxLength(32);
            entity.Property(x => x.KeyHash).HasMaxLength(64);
            entity.HasIndex(x => x.KeyPrefix).IsUnique();
            entity.HasOne(x => x.ClientApplication).WithMany().OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<SmsProvider>(entity =>
        {
            entity.Property(x => x.Name).HasMaxLength(100).UseCollation("NOCASE");
            entity.HasIndex(x => x.Name).IsUnique();
            entity.Property(x => x.Type).HasMaxLength(32);
            entity.Property(x => x.CredentialReference).HasMaxLength(64);
            entity.Property(x => x.ApiKeyPreview).HasMaxLength(10);
            entity.Property(x => x.BaseUrl).HasMaxLength(512);
            entity.Property(x => x.Currency).HasMaxLength(3);
        });
        builder.Entity<SmsMessage>(entity =>
        {
            entity.Property(x => x.IdempotencyKey).HasMaxLength(128);
            entity.Property(x => x.PayloadHash).HasMaxLength(64);
            entity.Property(x => x.Recipient).HasMaxLength(16);
            entity.Property(x => x.RecipientFingerprint).HasMaxLength(64);
            entity.Property(x => x.ProviderMessageId).HasMaxLength(128);
            entity.Property(x => x.Currency).HasMaxLength(3);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.Property(x => x.Encoding).HasConversion<string>().HasMaxLength(10);
            entity.HasIndex(x => new { x.ClientApplicationId, x.IdempotencyKey }).IsUnique();
            entity.HasIndex(x => new { x.ProviderId, x.ProviderMessageId }).IsUnique();
            entity.HasIndex(x => new { x.Status, x.NextRetryAt });
            entity.HasIndex(x => new { x.Status, x.LeaseUntil });
            entity.HasIndex(x => new { x.IsSimulated, x.AccountingAt });
            entity.HasIndex(x => new { x.ClientApplicationId, x.CreatedAt });
            entity.HasIndex(x => new { x.RecipientFingerprint, x.IsSimulated, x.AccountingAt });
            entity.HasOne(x => x.ClientApplication).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Provider).WithMany().OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SmsDeliveryAttempt>(entity =>
        {
            entity.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(x => new { x.SmsMessageId, x.AttemptNumber }).IsUnique();
            entity.HasOne<SmsMessage>().WithMany().HasForeignKey(x => x.SmsMessageId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<SmsProvider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<SmsStatusChange>(entity =>
        {
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(x => new { x.SmsMessageId, x.Timestamp });
            entity.HasOne<SmsMessage>().WithMany().HasForeignKey(x => x.SmsMessageId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<ProviderDeliveryEvent>(entity =>
        {
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            entity.HasIndex(x => new { x.ProviderId, x.EventKey }).IsUnique();
            entity.HasIndex(x => new { x.ProviderId, x.ProviderMessageId, x.AppliedAt });
            entity.HasOne<SmsProvider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<UsagePolicy>(entity =>
        {
            entity.HasIndex(x => x.ClientApplicationId).IsUnique();
            entity.HasOne<ClientApplication>().WithOne().HasForeignKey<UsagePolicy>(x => x.ClientApplicationId)
                .OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<AuditEvent>().HasIndex(x => x.Timestamp);
        builder.Entity<EmailTransport>().HasIndex(x => x.Name).IsUnique();
        builder.Entity<EmailApplication>(entity =>
        {
            entity.HasIndex(x => x.Login).IsUnique();
            entity.HasOne(x => x.Transport).WithMany().OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<EmailMessage>(entity =>
        {
            entity.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
            entity.HasOne(x => x.Application).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Transport).WithMany().OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.ApplicationId, x.EnqueuedAt });
            entity.HasIndex(x => x.EnqueuedAt);
            entity.HasIndex(x => new { x.State, x.NextAttemptAt });
        });
    }

    private sealed class UtcValueConverter() : ValueConverter<DateTime, DateTime>(
        value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
