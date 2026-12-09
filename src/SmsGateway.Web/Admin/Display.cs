using System.Globalization;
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

    public static string Cost(long? amount, string currency) =>
        amount is { } minor ? $"{(minor / 100m).ToString("N2", Polish)} {currency}" : "Brak danych";

    public static string Utc(DateTime? timestamp) =>
        timestamp is { } date ? date.ToString("dd.MM.yyyy HH:mm:ss", Polish) + " UTC" : "Brak danych";
}
