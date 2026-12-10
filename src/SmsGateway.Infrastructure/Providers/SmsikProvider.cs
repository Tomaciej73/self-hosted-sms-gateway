using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Providers;

public sealed class SmsikProvider(
    IHttpClientFactory clients, GatewayOptions options, ProviderSecrets secrets, TimeProvider clock) : ISmsProvider, ISmsWebhookProvider
{
    public const string ClientName = "smsik";
    public string Type => ClientName;
    public bool IsSimulation => false;
    public SmsProviderCapabilities Capabilities =>
        SmsProviderCapabilities.Send | SmsProviderCapabilities.Health | SmsProviderCapabilities.Webhook;
    public bool HasSignedEventTimestamp => true;

    public string? ConfigurationProblem(SmsProvider provider)
    {
        if (provider.ProtectedApiKey is null && !options.Smsik.ContractApproved)
            return "smsik_contract_not_approved";
        // The confirmed SMSIK profile reports prices in Polish grosze.
        if (provider.Currency != "PLN")
            return "smsik_currency_mismatch";
        if (!IsAllowedBaseUrl(provider.BaseUrl, options.Smsik.AllowedHosts))
            return "smsik_base_url_rejected";
        if (string.IsNullOrWhiteSpace(secrets.GetApiKey(provider)))
            return provider.ProtectedApiKey is null ? "smsik_api_key_missing" : "smsik_api_key_unreadable";
        return null;
    }

    public static bool IsAllowedBaseUrl(string? value, IReadOnlyCollection<string> allowedHosts)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.Port == 443 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
            uri.HostNameType == UriHostNameType.Dns && uri.AbsolutePath.TrimEnd('/') == "/api/v1" &&
            allowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<SmsProviderSendResult> SendAsync(
        SmsProvider provider, SmsProviderSendRequest request, CancellationToken cancellationToken)
    {
        if (provider.ProtectedApiKey is null && !options.AllowLiveProviders)
            throw new SmsProviderException(ProviderFailureKind.Configuration, "live_sending_disabled", "Wysyłka na żywo jest wyłączona.");
        if (!ProviderIdentity.IsE164(request.Recipient) || request.Recipient.Length != options.Smsik.RecipientLength ||
            !options.Smsik.RecipientPrefixes.Any(prefix => request.Recipient.StartsWith(prefix, StringComparison.Ordinal)) ||
            request.Text.Length > options.Smsik.MaxMessageLength || string.IsNullOrWhiteSpace(request.Text) ||
            request.ExpiresAt <= clock.GetUtcNow().UtcDateTime)
            throw new SmsProviderException(ProviderFailureKind.Validation, "smsik_payload_rejected", "Wiadomość nie spełnia wymagań SMSIK.");

        using var message = CreateRequest(provider, HttpMethod.Post, "sms/send");
        message.Content = JsonContent.Create(new SendBody(request.Recipient, request.Text, request.ExpiresAt, request.IdempotencyKey));
        using var response = await SendHttpAsync(message, cancellationToken);
        var http = (int)response.StatusCode;
        if (!response.IsSuccessStatusCode)
            throw Classify(response);

        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidReceipt(http);

            var id = ReadMessageId(root, "id");
            var smsId = ReadMessageId(root, "sms_id");
            var messageId = id ?? smsId;
            if (messageId is null || (id is not null && smsId is not null && id != smsId) ||
                !MatchesRecipient(root, "to_number", request.Recipient) || !MatchesRecipient(root, "to", request.Recipient))
                throw InvalidReceipt(http);

            var status = ReadString(root, "status") switch
            {
                "queued" or "scheduled" => SmsStatus.Accepted,
                "sent" => SmsStatus.Sent,
                "delivered" => SmsStatus.Delivered,
                "failed" => throw new SmsProviderException(ProviderFailureKind.Permanent, "smsik_reported_failed",
                    "SMSIK zgłosił nieudaną wysyłkę.", http, providerMessageId: messageId),
                _ => throw InvalidReceipt(http, messageId)
            };
            return new SmsProviderSendResult(messageId, status, ReadSegments(root), ReadCost(root), http);
        }
        catch (JsonException)
        {
            throw InvalidReceipt(http);
        }
    }

    public IReadOnlyList<ProviderStatusItem> DecodeWebhook(ReadOnlyMemory<byte> signedBody)
    {
        using var document = JsonDocument.Parse(signedBody);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || ReadString(root, "event") is not { } eventName)
            throw new JsonException();

        var status = eventName switch
        {
            "sms.sent" => SmsStatus.Sent,
            "sms.delivered" => SmsStatus.Delivered,
            "sms.failed" => SmsStatus.Failed,
            _ => (SmsStatus?)null
        };
        if (status is null)
            return [];

        if (!root.TryGetProperty("timestamp", out var timestamp) || timestamp.ValueKind != JsonValueKind.String ||
            !timestamp.TryGetDateTimeOffset(out var eventTime) ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            ReadMessageId(data, "sms_id") is not { } messageId)
            throw new JsonException();

        var eventKey = FormattableString.Invariant($"smsik:{messageId}:{eventName}:{eventTime.UtcDateTime.Ticks}");
        return [new(eventKey, messageId, status.Value, eventTime.UtcDateTime, ReadSegments(data), ReadCost(data))];
    }

    private static string? ReadMessageId(JsonElement body, string field)
    {
        if (!body.TryGetProperty(field, out var value))
            return null;

        var parsed = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture,
                out var parsedText) => parsedText,
            _ => 0
        };
        return parsed > 0 ? parsed.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static string? ReadString(JsonElement body, string field) =>
        body.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static bool MatchesRecipient(JsonElement body, string field, string expected) =>
        !body.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null ||
        (value.ValueKind == JsonValueKind.String && string.Equals(value.GetString(), expected, StringComparison.Ordinal));

    private static long? ReadCost(JsonElement body) =>
        body.TryGetProperty("price_grosze", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out var price) && price >= 0 ? price : null;

    private static int? ReadSegments(JsonElement body) =>
        body.TryGetProperty("parts", out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var count) && count > 0 ? count : null;

    public async Task<ProviderHealth> CheckHealthAsync(SmsProvider provider, CancellationToken cancellationToken)
    {
        if (ConfigurationProblem(provider) is { } problem)
            return new ProviderHealth(null, problem);
        using var request = CreateRequest(provider, HttpMethod.Get, "balance");
        using var response = await SendHttpAsync(request, cancellationToken);
        return new ProviderHealth(response.IsSuccessStatusCode,
            response.IsSuccessStatusCode ? "smsik_authenticated" : "smsik_http_error");
    }

    private HttpRequestMessage CreateRequest(SmsProvider provider, HttpMethod method, string path)
    {
        if (ConfigurationProblem(provider) is { } problem)
            throw new SmsProviderException(ProviderFailureKind.Configuration, problem, "Zweryfikuj konfigurację SMSIK.");

        var key = secrets.GetApiKey(provider);
        if (key is null || key.Any(character => char.IsControl(character) || char.IsWhiteSpace(character)))
            throw new SmsProviderException(ProviderFailureKind.Configuration, "smsik_api_key_invalid", "Klucz SMSIK ma nieprawidłowy format.");

        var uri = new Uri(new Uri(provider.BaseUrl!.TrimEnd('/') + "/"), path);
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Add("X-API-Key", key);
        return request;
    }

    private async Task<HttpResponseMessage> SendHttpAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var client = clients.CreateClient(ClientName);
        try
        {
            return await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SmsProviderException(ProviderFailureKind.Unknown, "smsik_timeout", "SMSIK nie odpowiedział w wyznaczonym czasie.");
        }
        catch (HttpRequestException)
        {
            throw new SmsProviderException(ProviderFailureKind.Unknown, "smsik_transport", "Nie udało się potwierdzić wyniku żądania SMSIK.");
        }
    }

    private SmsProviderException Classify(HttpResponseMessage response)
    {
        var code = (int)response.StatusCode;
        var retry = response.Headers.RetryAfter;
        var retryAfter = retry?.Delta ?? retry?.Date - clock.GetUtcNow();
        return code switch
        {
            400 or 422 => new(ProviderFailureKind.Validation, "smsik_validation", "SMSIK odrzucił dane wiadomości.", code),
            401 or 403 => new(ProviderFailureKind.Authentication, "smsik_authentication", "SMSIK odrzucił uwierzytelnienie lub dostęp.", code),
            402 => new(ProviderFailureKind.InsufficientFunds, "smsik_payment_required", "SMSIK zgłosił wymaganą płatność lub brak środków.", code),
            429 => new(ProviderFailureKind.RateLimited, "smsik_rate_limit", "SMSIK ograniczył częstotliwość żądań.", code, retryAfter),
            408 or 409 or >= 500 => new(ProviderFailureKind.Unknown, "smsik_outcome_unknown", "SMSIK nie potwierdził wyniku wysyłki.", code),
            _ => new(ProviderFailureKind.Permanent, "smsik_http_error", "SMSIK odrzucił żądanie.", code)
        };
    }

    private static SmsProviderException InvalidReceipt(int status, string? messageId = null) =>
        new(ProviderFailureKind.Unknown, "smsik_invalid_receipt", "Odpowiedź SMSIK nie potwierdza jednoznacznie wysyłki.",
            status, providerMessageId: messageId);

    private sealed record SendBody(
        [property: JsonPropertyName("to_number")] string ToNumber,
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("expires_at")] DateTime ExpiresAt,
        [property: JsonPropertyName("idempotency_key")] string IdempotencyKey);
}
