using System.Globalization;
using SmsGateway.Application.Queue;

namespace SmsGateway.Web.Admin;

internal static class AdminForms
{
    public static string Text(this IFormCollection form, string name) => form[name].ToString();
    public static string? Optional(this IFormCollection form, string name) =>
        string.IsNullOrWhiteSpace(form.Text(name)) ? null : form.Text(name).Trim();

    public static bool Flag(this IFormCollection form, string name) => form[name].Any(value => value is "on" or "true" or "1");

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
