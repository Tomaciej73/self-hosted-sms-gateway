namespace SmsGateway.Domain;

public sealed class EmailSettings
{
    public const int MaxDailyRecipientLimit = 100_000;

    public int Id { get; set; } = 1;
    public bool Enabled { get; set; }
    public string Hostname { get; set; } = "";
    public int DailyRecipientLimit { get; set; }
    public Guid ListenerRevision { get; set; }
    public string? PublicAuthority { get; set; }
    public byte[]? ProtectedAuthority { get; set; }
    public DateTime? AuthorityExpiresAt { get; set; }
}

public sealed class EmailTransport
{
    public const int MaxAuthorityLength = 8192;

    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; }
    public bool ImplicitTls { get; set; }
    public string? Username { get; set; }
    public string? ProtectedPassword { get; set; }
    public string? TrustedAuthority { get; set; }
    public bool Enabled { get; set; }
}

public sealed class EmailApplication
{
    public Guid Id { get; set; }
    public string Login { get; set; } = "";
    public string Sender { get; set; } = "";
    public Guid TransportId { get; set; }
    public EmailTransport Transport { get; set; } = null!;
    public int DailyRecipientLimit { get; set; }
    public bool Enabled { get; set; }
    public string? KeyHash { get; set; }
}

public enum EmailState { Queued, Sending, Accepted, Failed, Unknown, Expired }

public sealed class EmailMessage
{
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public EmailApplication Application { get; set; } = null!;
    public Guid TransportId { get; set; }
    public EmailTransport Transport { get; set; } = null!;
    public int RecipientCount { get; set; }
    public byte[]? ProtectedPayload { get; set; }
    public EmailState State { get; set; }
    public DateTime EnqueuedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public int Attempts { get; set; }
    public string? ResultCode { get; set; }
}
