using System.Globalization;
using SmsGateway.Application;
using SmsGateway.Application.Providers;
using SmsGateway.Application.Queue;

namespace SmsGateway.Web.Admin;

internal static class AdminForms
{
    public static string Text(this IFormCollection form, string name) => form[name].ToString();
    public static string? Optional(this IFormCollection form, string name) =>
        string.IsNullOrWhiteSpace(form.Text(name)) ? null : form.Text(name).Trim();

    public static bool Flag(this IFormCollection form, string name) => form[name].Any(value => value is "on" or "true" or "1");

    public static string TestPhoneNumber(this IFormCollection form, GatewayOptions options)
    {
        var number = new string(form.Text("recipient").Where(character =>
            !char.IsWhiteSpace(character) && character is not ('-' or '(' or ')')).ToArray());
        var countryCode = options.AdminTestCountryCode;
        var nationalLength = options.AdminTestNationalNumberLength;
        if (number.StartsWith("00", StringComparison.Ordinal))
            number = "+" + number[2..];
        else if (number.Length == nationalLength && number.All(char.IsAsciiDigit))
            number = countryCode + number;

        if (!ProviderIdentity.IsE164(number) ||
            (number.StartsWith(countryCode, StringComparison.Ordinal) && number.Length != countryCode.Length + nationalLength))
            throw SubmissionRules.Invalid("invalid_recipient",
                $"Podaj {nationalLength} cyfr dla numeru {countryCode} lub wpisz pełny numer z kodem kraju.");

        return number;
    }

    public static Guid? OptionalId(this IFormCollection form, string name) =>
        form.Optional(name) is not { } value ? null : Guid.TryParse(value, out var id) ? id : throw Invalid(name);
    public static Guid Id(this IFormCollection form, string name) => form.OptionalId(name) ?? throw Invalid(name);

    public static int Number(this IFormCollection form, string name) => form.OptionalNumber(name) ?? throw Invalid(name);
    public static int? OptionalNumber(this IFormCollection form, string name) =>
        form.Optional(name) is not { } value ? null
            : int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : throw Invalid(name);
    public static long? OptionalAmount(this IFormCollection form, string name) =>
        form.Optional(name) is not { } value ? null
            : long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : throw Invalid(name);
    public static DateTime? OptionalUtcDate(this IFormCollection form, string name) =>
        form.Optional(name) is not { } value ? null
            : DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc) : throw Invalid(name);

    private static GatewayException Invalid(string name) =>
        SubmissionRules.Invalid("invalid_admin_field", $"Sprawdź pole {name}.");
}
