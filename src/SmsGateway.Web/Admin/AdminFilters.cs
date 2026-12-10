using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Administration;

namespace SmsGateway.Web.Admin;

public sealed class AdminFilters(IDataProtectionProvider protection, GatewayOptions options)
{
    public HistoryFilter Parse(IFormCollection form)
    {
        var filter = new HistoryFilter(ParseGuid(form.Optional("application")), ParseGuid(form.Optional("provider")),
            Enum.TryParse<SmsStatus>(form.Optional("status"), out var status) && Enum.IsDefined(status) ? status : null,
            ParseDate(form.Optional("from")), ParseDate(form.Optional("to")), form.Optional("recipient"), form.Optional("text"));
        if (filter.Recipient?.Length > 16 || filter.Text?.Length > options.Defaults.MaxMessageLength)
            throw SubmissionRules.Invalid("invalid_search", "Podany filtr jest zbyt długi.");
        return filter;
    }

    public string Protect(ClaimsPrincipal account, HistoryFilter filter) =>
        Protector(account).Protect(JsonSerializer.Serialize(filter), TimeSpan.FromMinutes(options.AdminSessionMinutes));

    public HistoryFilter Read(ClaimsPrincipal account, string? token)
    {
        if (string.IsNullOrEmpty(token))
            return new(null, null, null, null, null, null, null);
        try
        {
            return JsonSerializer.Deserialize<HistoryFilter>(Protector(account).Unprotect(token)) ??
                throw new JsonException();
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            throw SubmissionRules.Invalid("invalid_search", "Filtr wygasł. Otwórz historię i ustaw go ponownie.");
        }
    }

    private ITimeLimitedDataProtector Protector(ClaimsPrincipal account) =>
        protection.CreateProtector("SmsGateway.AdminHistory.v1", account.FindFirstValue(ClaimTypes.NameIdentifier)!)
            .ToTimeLimitedDataProtector();

    private static Guid? ParseGuid(string? value) => Guid.TryParse(value, out var id) ? id : null;
    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
