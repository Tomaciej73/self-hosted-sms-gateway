using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Security;

namespace SmsGateway.Infrastructure.Queue;

public sealed class QuotaService(GatewayDbContext db, GatewayOptions options, PrivacyHashes hashes)
{
    public GatewayException? CheckRoute(SmsProvider provider, GatewaySettings settings, string recipient)
    {
        if (!string.Equals(provider.Currency, options.Currency, StringComparison.Ordinal))
            return new GatewayException(GatewayError.Unavailable, "provider_currency", "Dostawca używa innej waluty rozliczeń.");
        var allowed = Prefixes(settings.AllowedRecipientPrefixes);
        var blocked = Prefixes(settings.BlockedRecipientPrefixes);
        if (blocked.Any(Matches) || allowed.Length > 0 && !allowed.Any(Matches))
            return SubmissionRules.Invalid("recipient_not_allowed", "Numer odbiorcy jest poza dozwolonym zakresem.");
        return null;

        bool Matches(string prefix) => recipient.StartsWith(prefix, StringComparison.Ordinal);
    }

    public async Task<GatewayException?> CheckAsync(
        SmsMessage candidate, DateTime time, long? estimatedCost, CancellationToken ct)
    {
        var policies = await db.UsagePolicies.AsNoTracking().Where(policy => policy.Enabled &&
            (policy.ClientApplicationId == null || policy.ClientApplicationId == candidate.ClientApplicationId)).ToArrayAsync(ct);
        var reservations = db.SmsMessages.AsNoTracking().Where(row => row.Id != candidate.Id && row.CountsTowardQuota &&
            row.IsSimulated == candidate.IsSimulated);
        var day = time.Date;
        var month = day.AddDays(1 - day.Day);
        foreach (var policy in policies)
        {
            if (candidate.EstimatedSegmentCount > policy.MaxSegmentsPerMessage)
                return SubmissionRules.Invalid("too_many_segments", "Wiadomość przekracza dozwoloną liczbę segmentów.");

            var scoped = policy.ClientApplicationId is null
                ? reservations
                : reservations.Where(row => row.ClientApplicationId == candidate.ClientApplicationId);
            var (daily, monthly) = await TotalsAsync(scoped, day, month, ct);
            if (daily.Messages >= policy.DailyMessageLimit || monthly.Messages >= policy.MonthlyMessageLimit)
                return Limit("message_limit", "Osiągnięto limit liczby wiadomości.");
            if (daily.Segments + candidate.EstimatedSegmentCount > policy.DailySegmentLimit ||
                monthly.Segments + candidate.EstimatedSegmentCount > policy.MonthlySegmentLimit)
                return Limit("segment_limit", "Osiągnięto limit segmentów SMS.");

            var dailyError = CheckCost(daily, estimatedCost, policy.DailyBudgetMinorUnits);
            var monthlyError = CheckCost(monthly, estimatedCost, policy.MonthlyBudgetMinorUnits);
            if (dailyError is not null || monthlyError is not null)
                return dailyError ?? monthlyError;
            if (policy.MaxMessagesPerRecipient is { } limit &&
                await RecipientLimitExceededAsync(scoped, candidate, time, policy.RecipientRateLimitWindowSeconds, limit, ct))
                return Limit("recipient_limit", "Osiągnięto limit wysyłek dla odbiorcy.");
        }
        return null;
    }

    private static async Task<(Totals Daily, Totals Monthly)> TotalsAsync(
        IQueryable<SmsMessage> messages, DateTime day, DateTime month, CancellationToken ct)
    {
        var tomorrow = day.AddDays(1);
        var endMonth = month.AddMonths(1);
        var rows = messages.Where(row => row.AccountingAt >= month && row.AccountingAt < endMonth)
            .Select(row => new
            {
                IsToday = row.AccountingAt >= day && row.AccountingAt < tomorrow,
                Segments = row.ActualSegmentCount ?? row.EstimatedSegmentCount,
                Cost = row.ActualCostMinorUnits ?? row.EstimatedCostMinorUnits
            });
        var daily = new Totals();
        var monthly = new Totals();
        await foreach (var row in rows.AsAsyncEnumerable().WithCancellation(ct))
        {
            monthly.Add(row.Segments, row.Cost);
            if (row.IsToday)
                daily.Add(row.Segments, row.Cost);
        }
        return (daily, monthly);
    }

    private async Task<bool> RecipientLimitExceededAsync(IQueryable<SmsMessage> messages, SmsMessage candidate,
        DateTime time, int windowSeconds, int limit, CancellationToken ct)
    {
        if (limit == 0)
            return true;
        var from = time.AddSeconds(-windowSeconds);
        var to = time.AddSeconds(windowSeconds);
        var legacyHash = PrivacyHashes.LegacyRecipient(candidate.Recipient!);
        var recipientHash = hashes.Protect("recipient", candidate.Recipient!);
        var times = await messages.Where(row => (row.RecipientFingerprint == recipientHash ||
                row.RecipientFingerprint == legacyHash) &&
                row.AccountingAt > from && row.AccountingAt < to)
            .OrderBy(row => row.AccountingAt).Select(row => row.AccountingAt).ToArrayAsync(ct);
        if (times.Length < limit)
            return false;

        // A newly scheduled message may fall inside a window ending at a later reservation.
        var left = 0;
        var right = Array.BinarySearch(times, time);
        if (right < 0)
            right = ~right - 1;
        else
            while (right + 1 < times.Length && times[right + 1] == time)
                right++;
        if (right + 1 >= limit)
            return true;
        for (right++; right < times.Length; right++)
        {
            var start = times[right].AddSeconds(-windowSeconds);
            while (times[left] <= start)
                left++;
            if (right - left + 1 >= limit)
                return true;
        }
        return false;
    }

    private static GatewayException? CheckCost(Totals totals, long? cost, long? budget)
    {
        if (budget is null)
            return null;
        if (cost is null || totals.HasUnknownCost)
            return new GatewayException(GatewayError.Unavailable, "price_unavailable",
                "Ustaw cennik dostawcy, aby można było zarezerwować budżet.");
        return totals.Cost + cost.Value > budget
            ? Limit("budget_limit", "Osiągnięto limit kosztów wysyłki.") : null;
    }

    private static GatewayException Limit(string code, string message) => new(GatewayError.Limit, code, message);
    private static string[] Prefixes(string input) => input.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private sealed class Totals
    {
        public long Messages { get; private set; }
        public long Segments { get; private set; }
        public decimal Cost { get; private set; }
        public bool HasUnknownCost { get; private set; }

        public void Add(int segments, long? cost)
        {
            Messages++;
            Segments += segments;
            Cost += cost.GetValueOrDefault();
            HasUnknownCost |= cost is null;
        }
    }
}
