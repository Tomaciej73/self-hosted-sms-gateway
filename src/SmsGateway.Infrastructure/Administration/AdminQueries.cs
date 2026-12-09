using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Administration;

public sealed record HistoryFilter(Guid? Application, Guid? Provider, SmsStatus? Status, DateOnly? From, DateOnly? To,
    string? Recipient, string? Text);
public sealed record StatusCount(SmsStatus Status, int Count);
public sealed record DailyCount(DateTime Day, int Count);
public sealed record AppActivity(string Application, int Messages);
public sealed record DashboardSummary(GatewaySettings Settings, UsagePolicy Policy, SmsProvider[] Providers,
    StatusCount[] Statuses, int? Segments, long? DailyCost, long? MonthlyCost, long? ReservedCost,
    DailyCount[] Trend, AppActivity[] Applications);

public sealed class AdminQueries(GatewayDbContext db, GatewayOptions options, TimeProvider clock)
{
    public IQueryable<SmsMessage> History(HistoryFilter filter)
    {
        var query = db.SmsMessages.AsNoTracking().Include(x => x.ClientApplication).Include(x => x.Provider).AsQueryable();
        if (filter.Application is { } app) query = query.Where(x => x.ClientApplicationId == app);
        if (filter.Provider is { } provider) query = query.Where(x => x.ProviderId == provider);
        if (filter.Status is { } status) query = query.Where(x => x.Status == status);
        if (filter.From is { } from)
        {
            var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(x => x.CreatedAt >= start);
        }
        if (filter.To is { } to)
        {
            var end = to == DateOnly.MaxValue ? DateTime.MaxValue : to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            query = query.Where(x => x.CreatedAt < end);
        }
        if (filter.Recipient is { Length: > 0 } recipient)
            query = query.Where(x => x.Recipient != null && x.Recipient.Contains(recipient));
        if (filter.Text is { Length: > 0 } text)
            query = query.Where(x => x.Message != null && x.Message.Contains(text));
        return query;
    }

    public async Task<DashboardSummary> DashboardAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = now.Date;
        var startMonth = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var settings = await db.GatewaySettings.AsNoTracking().SingleAsync(ct);
        var policy = await db.UsagePolicies.AsNoTracking().SingleAsync(x => x.ClientApplicationId == null, ct);
        var providers = await db.SmsProviders.AsNoTracking().OrderBy(x => x.Priority).ToArrayAsync(ct);
        var currentMode = db.SmsMessages.AsNoTracking().Where(x => x.IsSimulated == settings.DryRun);
        var statuses = await currentMode.GroupBy(x => x.Status).Select(x => new StatusCount(x.Key, x.Count())).ToArrayAsync(ct);
        var dayBound = today.AddDays(1);
        var monthly = currentMode.Where(x => x.AccountingAt >= startMonth && x.AccountingAt < startMonth.AddMonths(1) &&
            x.CountsTowardQuota);
        var daily = monthly.Where(x => x.AccountingAt >= today && x.AccountingAt < dayBound);
        var monthlyCost = await KnownCostAsync(monthly, useEstimate: false, ct);
        var dailyCost = await KnownCostAsync(daily, useEstimate: false, ct);
        var reserved = await KnownCostAsync(monthly, useEstimate: true, ct);
        var segments = await currentMode.Where(x => x.ActualSegmentCount != null).GroupBy(_ => 1)
            .Select(group => group.Sum(x => x.ActualSegmentCount)).SingleOrDefaultAsync(ct);
        var trendStart = today.AddDays(1 - options.DashboardDays);
        var trend = await currentMode.Where(x => x.SentAt >= trendStart || x.DeliveredAt >= trendStart)
            .GroupBy(x => (x.SentAt ?? x.DeliveredAt)!.Value.Date).Select(group => new DailyCount(group.Key, group.Count()))
            .ToArrayAsync(ct);
        var activity = await monthly.GroupBy(x => x.ClientApplication.Name)
            .Select(group => new { Name = group.Key, Messages = group.Count() })
            .OrderByDescending(x => x.Messages).ThenBy(x => x.Name).Take(options.MaxPageSize)
            .Select(row => new AppActivity(row.Name, row.Messages)).ToArrayAsync(ct);
        return new DashboardSummary(settings, policy, providers, statuses, segments,
            dailyCost, monthlyCost, reserved, trend, activity);
    }

    private static async Task<long?> KnownCostAsync(IQueryable<SmsMessage> query, bool useEstimate, CancellationToken ct)
    {
        var amounts = useEstimate
            ? query.Select(x => x.ActualCostMinorUnits ?? x.EstimatedCostMinorUnits)
            : query.Select(x => x.ActualCostMinorUnits);
        var result = await amounts.GroupBy(_ => 1).Select(group => new
        {
            Count = group.Count(), Known = group.Count(x => x != null), Total = group.Sum(x => x ?? 0)
        }).SingleOrDefaultAsync(ct);
        return result is null || result.Count != result.Known ? null : result.Total;
    }
}
