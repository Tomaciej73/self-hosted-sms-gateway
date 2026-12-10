using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Providers;
using SmsGateway.Infrastructure.Queue;

namespace SmsGateway.Infrastructure.Administration;

public sealed class AdminStore(GatewayDbContext db, GatewayOptions options, SmsProviderRegistry registry,
    SmsProviderResolver resolver, ProviderSecrets secrets, TimeProvider clock)
{
    public async Task SaveApplicationAsync(
        Guid? id, string name, string description, bool enabled, string actor, CancellationToken ct)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100 || description.Length > 500)
            throw SubmissionRules.Invalid("invalid_application", "Podaj nazwę aplikacji i krótki opis.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        if (await db.ClientApplications.AnyAsync(x => x.Name == name && x.Id != id, ct))
            throw new GatewayException(GatewayError.Conflict, "application_exists", "Aplikacja o tej nazwie już istnieje.");
        var application = id.HasValue
            ? await db.ClientApplications.FindAsync([id.Value], ct) ?? throw Missing("Aplikacja")
            : new ClientApplication { Id = Guid.NewGuid(), CreatedAt = now };
        application.Name = name;
        application.Description = description;
        application.Enabled = enabled;
        application.UpdatedAt = now;
        if (!id.HasValue)
            db.ClientApplications.Add(application);
        QueueTransitions.Audit(db, "admin", actor, id.HasValue ? "application_updated" : "application_created",
            "application", application.Id.ToString(), now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task SavePolicyAsync(Guid? appId, UsagePolicy input, string actor, CancellationToken ct)
    {
        if (input.RecipientRateLimitWindowSeconds <= 0 ||
            input.DailyMessageLimit is < 0 || input.MonthlyMessageLimit is < 0 ||
            input.DailySegmentLimit is < 0 || input.MonthlySegmentLimit is < 0 ||
            input.DailyBudgetMinorUnits is < 0 || input.MonthlyBudgetMinorUnits is < 0 ||
            input.MaxSegmentsPerMessage is < 0 || input.MaxMessagesPerRecipient is < 0)
            throw SubmissionRules.Invalid("invalid_policy", "Limity muszą być liczbami nieujemnymi, a okno czasowe dodatnie.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (appId is { } id && !await db.ClientApplications.AnyAsync(x => x.Id == id, ct))
            throw Missing("Aplikacja");
        var existing = await db.UsagePolicies.SingleOrDefaultAsync(x => x.ClientApplicationId == appId, ct);
        if (existing is null)
        {
            input.ClientApplicationId = appId;
            db.UsagePolicies.Add(input);
        }
        else
        {
            input.Id = existing.Id;
            input.ClientApplicationId = appId;
            db.Entry(existing).CurrentValues.SetValues(input);
        }
        QueueTransitions.Audit(db, "admin", actor, "usage_policy_updated", "usage_policy", appId?.ToString() ?? "global",
            clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task SaveProviderAsync(SmsProvider input, string actor, CancellationToken ct, string? apiKey = null,
        string? webhookSecret = null)
    {
        input.Name = input.Name.Trim();
        var implementation = registry.Find(input.Type);
        if (input.Name.Length is 0 or > 100 || implementation is null || input.SegmentPriceMinorUnits is < 0)
            throw SubmissionRules.Invalid("invalid_provider", "Podaj nazwę, prawidłowy typ i koszt dostawcy.");
        if (input.CredentialReference is not null && !ProviderIdentity.IsCredentialReference(input.CredentialReference))
            throw SubmissionRules.Invalid("invalid_credential_reference", "Nieprawidłowa nazwa konfiguracji klucza.");
        if (input.Type == SmsikProvider.ClientName && !SmsikProvider.IsAllowedBaseUrl(input.BaseUrl, options.Smsik.AllowedHosts))
            throw SubmissionRules.Invalid("invalid_provider_url", "Podaj zatwierdzony adres HTTPS SMSIK.");
        if (apiKey is not null && input.Type != SmsikProvider.ClientName)
            throw SubmissionRules.Invalid("provider_key_unsupported", "Klucz API SMSIK przypisz do dostawcy SMSIK.");
        if (webhookSecret is not null && implementation is not ISmsWebhookProvider)
            throw SubmissionRules.Invalid("provider_webhook_unsupported", "Ten dostawca nie obsługuje webhooków.");

        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await db.SmsProviders.AnyAsync(x => x.Name == input.Name && x.Id != input.Id, ct))
            throw new GatewayException(GatewayError.Conflict, "provider_exists", "Dostawca o tej nazwie już istnieje.");
        var isNew = input.Id == Guid.Empty;
        var provider = isNew
            ? new SmsProvider { Id = Guid.NewGuid(), Type = input.Type, CreatedAt = now }
            : await db.SmsProviders.FindAsync([input.Id], ct) ?? throw Missing("Dostawca");
        if (provider.Type != input.Type)
            throw SubmissionRules.Invalid("provider_type_immutable", "Dla innego typu utwórz nowego dostawcę.");
        var credentialReference = input.CredentialReference ?? provider.CredentialReference;
        if (!isNew && (provider.BaseUrl != input.BaseUrl || provider.CredentialReference != credentialReference) &&
            await db.SmsMessages.AnyAsync(x => x.ProviderId == provider.Id &&
                x.Status != SmsStatus.Cancelled && x.Status != SmsStatus.Expired, ct))
            throw new GatewayException(GatewayError.Conflict, "provider_has_history",
                "Zmiana konta dostawcy wymaga osobnego wpisu, aby zachować poprawną historię.");
        provider.Name = input.Name;
        provider.Enabled = input.Enabled;
        provider.Priority = input.Priority;
        provider.BaseUrl = implementation.IsSimulation ? null : input.BaseUrl;
        provider.CredentialReference = implementation.IsSimulation ? null : credentialReference;
        provider.SegmentPriceMinorUnits = input.SegmentPriceMinorUnits;
        provider.Currency = options.Currency;
        provider.UpdatedAt = now;
        if (apiKey is not null)
            secrets.SetApiKey(provider, apiKey);
        if (webhookSecret is not null)
            secrets.SetWebhookSecret(provider, webhookSecret);
        if (isNew)
            db.SmsProviders.Add(provider);
        QueueTransitions.Audit(db, "admin", actor, "provider_updated", "provider", provider.Id.ToString(), now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task SaveSettingsAsync(GatewaySettings input, string actor, CancellationToken ct)
    {
        if (input.RetentionDays <= 0 || input.RetentionDays > options.HistoryRetentionDays ||
            input.MaxQueueSize <= 0 || input.MaxMessageLength <= 0 || input.DefaultTtlSeconds <= 0 ||
            input.MaxTtlSeconds < input.DefaultTtlSeconds || input.MaxAttempts <= 0 ||
            input.RetryBaseSeconds <= 0 || input.RetryMaxSeconds < input.RetryBaseSeconds ||
            !ValidPrefixes(input.AllowedRecipientPrefixes) || !ValidPrefixes(input.BlockedRecipientPrefixes))
            throw SubmissionRules.Invalid("invalid_settings", "Sprawdź zakresy TTL, ponowień, retencji, kolejki i prefiksy numerów.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (input.SendingEnabled && !input.DryRun && !options.AllowLiveProviders &&
            resolver.Resolve(await db.SmsProviders.AsNoTracking().ToListAsync(ct), dryRun: false) is null)
            throw SubmissionRules.Invalid("live_sending_disabled", "Włącz dostawcę SMSIK z zapisanym kluczem API.");

        var settings = await db.GatewaySettings.SingleAsync(ct);
        input.Id = settings.Id;
        db.Entry(settings).CurrentValues.SetValues(input);
        QueueTransitions.Audit(db, "admin", actor, "gateway_settings_updated", "settings", "global",
            clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task RecordAsync(string action, string? actor, string resource, string id, CancellationToken ct)
    {
        QueueTransitions.Audit(db, "admin", actor ?? "anonymous", action, resource, id, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
    }

    private static bool ValidPrefixes(string value) => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .All(prefix => prefix.Length is >= 2 and <= 16 && prefix[0] == '+' && prefix[1] != '0' && prefix[1..].All(char.IsAsciiDigit));

    private static GatewayException Missing(string type) =>
        new(GatewayError.NotFound, "resource_not_found", $"{type} nie istnieje.");
}
