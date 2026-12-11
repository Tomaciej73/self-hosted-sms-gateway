using System.Globalization;
using SmsGateway.Application;
using SmsGateway.Domain;

namespace SmsGateway.Web.Admin;

public static class Display
{
    private static readonly CultureInfo Polish = CultureInfo.GetCultureInfo("pl-PL");

    public static string Status(SmsStatus status) => status switch
    {
        SmsStatus.Pending => "Oczekuje",
        SmsStatus.Processing => "W trakcie",
        SmsStatus.Accepted => "Przyjęte przez dostawcę",
        SmsStatus.Sent => "Wysłane",
        SmsStatus.Delivered => "Doręczone",
        SmsStatus.Failed => "Nieudane",
        SmsStatus.RetryScheduled => "Zaplanowane ponowienie",
        SmsStatus.Unknown => "Wynik nieznany",
        SmsStatus.Expired => "Wygasłe",
        SmsStatus.Cancelled => "Anulowane",
        _ => status.ToString()
    };

    public static string StatusTone(SmsStatus status) => status switch
    {
        SmsStatus.Delivered => "tone-success",
        SmsStatus.Processing or SmsStatus.Accepted or SmsStatus.Sent => "tone-info",
        SmsStatus.RetryScheduled or SmsStatus.Unknown => "tone-warning",
        SmsStatus.Failed or SmsStatus.Expired => "tone-danger",
        _ => ""
    };

    public static string Cost(long? amount, string currency, GatewayOptions options)
    {
        if (amount is not { } minor)
            return "Brak danych";
        if (currency != options.Currency)
            return $"{minor.ToString("N0", Polish)} j. najmniejsze {currency}";
        var amountInCurrency = minor / (decimal)Math.Pow(10, options.CurrencyMinorDigits);
        return $"{amountInCurrency.ToString($"N{options.CurrencyMinorDigits}", Polish)} {currency}";
    }

    public static string Utc(DateTime? timestamp) =>
        timestamp is { } date ? date.ToString("dd.MM.yyyy HH:mm:ss", Polish) + " UTC" : "Brak danych";
}
