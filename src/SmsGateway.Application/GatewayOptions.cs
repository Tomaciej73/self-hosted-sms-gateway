using SmsGateway.Domain;

namespace SmsGateway.Application;

public sealed class GatewayOptions
{
    public string DataDirectory { get; set; } = "";
    public string KeyDirectory { get; set; } = "";
    public string BackupDirectory { get; set; } = "";
    public string FingerprintKeyFile { get; set; } = "";
    public string DatabaseFile { get; set; } = "";
    public int DatabaseTimeoutSeconds { get; set; }
    public bool ApplyMigrationsOnStartup { get; set; }
    public bool WorkerEnabled { get; set; }
    public bool AllowLiveProviders { get; set; }
    public string Currency { get; set; } = "";
    public int CurrencyMinorDigits { get; set; }
    public int MockSendDelayMilliseconds { get; set; }
    public int WorkerPollSeconds { get; set; }
    public int LeaseSeconds { get; set; }
    public int ProviderTimeoutSeconds { get; set; }
    public int ProviderMaxResponseBytes { get; set; }
    public int PollStatusSeconds { get; set; }
    public int WebhookMaxAgeSeconds { get; set; }
    public int WebhookClockSkewSeconds { get; set; }
    public int RetentionCheckSeconds { get; set; }
    public int HistoryRetentionDays { get; set; }
    public int BatchSize { get; set; }
    public int MaxPageSize { get; set; }
    public int DashboardDays { get; set; }
    public int MaxExportRows { get; set; }
    public int MaxRequestBytes { get; set; }
    public int ApiRequestsPerMinute { get; set; }
    public int IpRequestsPerMinute { get; set; }
    public int LoginRequestsPerMinute { get; set; }
    public int AdminSessionMinutes { get; set; }
    public string AdminTotpIssuer { get; set; } = "";
    public int AdminTwoFactorMinutes { get; set; }
    public int AdminRecoveryCodeCount { get; set; }
    public int AdminLockoutMinutes { get; set; }
    public int AdminFailedAttempts { get; set; }
    public int AdminMinimumPasswordLength { get; set; }
    public int LastUsedWriteIntervalSeconds { get; set; }
    public bool AllowLiveTest { get; set; }
    public string? AdminTestRecipient { get; set; }
    public string AdminTestCountryCode { get; set; } = "";
    public int AdminTestNationalNumberLength { get; set; }
    public string[] TrustedProxies { get; set; } = [];
    public GatewaySettings Defaults { get; set; } = new();
    public UsagePolicy GlobalPolicy { get; set; } = new();
    public SmsProvider[] InitialProviders { get; set; } = [];
    public SmsikOptions Smsik { get; set; } = new();
    public MailOptions Mail { get; set; } = new();
}

public sealed class MailOptions
{
    public bool Enabled { get; set; }
    public string BindAddress { get; set; } = "";
    public int Port { get; set; }
    public string Hostname { get; set; } = "";
    public string CertificatePath { get; set; } = "";
    public string? CertificatePassword { get; set; }
    public int MaxMessageBytes { get; set; }
    public int MaxRecipients { get; set; }
    public int MaxQueuedMessages { get; set; }
    public int MaxConnections { get; set; }
    public int SessionTimeoutSeconds { get; set; }
    public int TransportTimeoutSeconds { get; set; }
    public int MessageTtlSeconds { get; set; }
    public int RetryDelaySeconds { get; set; }
    public int MaxAttempts { get; set; }
    public int DailyRecipientLimit { get; set; }
}

public sealed class SmsikOptions
{
    public bool ContractApproved { get; set; }
    public string[] AllowedHosts { get; set; } = [];
    public string[] RecipientPrefixes { get; set; } = [];
    public int RecipientLength { get; set; }
    public int MaxMessageLength { get; set; }
}
