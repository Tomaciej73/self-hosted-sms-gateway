using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Domain;

namespace SmsGateway.Infrastructure.Providers;

public sealed class SmsikProvider(
    IHttpClientFactory clients, GatewayOptions options, ProviderSecrets secrets, TimeProvider clock) : ISmsProvider
{
    public const string ClientName = "smsik";
    public string Type => ClientName;
    public bool IsSimulation => false;
    public SmsProviderCapabilities Capabilities => SmsProviderCapabilities.Send | SmsProviderCapabilities.Health;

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
        if (http != 200)
            throw Classify(response);

        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number <= 0 ||
                !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String ||
                status.GetString() != "queued" ||
                !root.TryGetProperty("to_number", out var recipient) || recipient.ValueKind != JsonValueKind.String ||
                recipient.GetString() != request.Recipient)
                throw InvalidReceipt(http);

            long? cost = null;
            if (root.TryGetProperty("price_grosze", out var price) && price.ValueKind != JsonValueKind.Null)
            {
                if (price.ValueKind != JsonValueKind.Number || !price.TryGetInt64(out var recorded) || recorded < 0)
                    throw InvalidReceipt(http);
                cost = recorded;
            }

            return new SmsProviderSendResult(number.ToString(CultureInfo.InvariantCulture), SmsStatus.Accepted,
                CostMinorUnits: cost, HttpStatusCode: http);
        }
        catch (JsonException)
        {
            throw InvalidReceipt(http);
        }
    }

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

    private static SmsProviderException InvalidReceipt(int status) =>
        new(ProviderFailureKind.Unknown, "smsik_invalid_receipt", "Odpowiedź SMSIK nie potwierdza jednoznacznie wysyłki.", status);

    private sealed record SendBody(
        [property: JsonPropertyName("to_number")] string ToNumber,
        [property: JsonPropertyName("message")] string Message,
        [property: JsonPropertyName("expires_at")] DateTime ExpiresAt,
        [property: JsonPropertyName("idempotency_key")] string IdempotencyKey);
}
