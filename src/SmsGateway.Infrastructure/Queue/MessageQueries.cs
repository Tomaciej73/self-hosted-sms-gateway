using Microsoft.EntityFrameworkCore;
using SmsGateway.Application;
using SmsGateway.Application.Queue;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;

namespace SmsGateway.Infrastructure.Queue;

public sealed record Page<T>(int PageNumber, int PageSize, int Total, IReadOnlyList<T> Items);

public sealed record UsageTotals(int Messages, int Segments, long? CostMinorUnits, long? ReservedMinorUnits);
public sealed record ClientUsage(string Currency, bool Simulated, UsageTotals Daily, UsageTotals Monthly);
public sealed record ClientBalance(string Currency, bool Simulated, long? DailyRemainingMinorUnits, long? MonthlyRemainingMinorUnits);

public sealed class MessageQueries(GatewayDbContext db, GatewayOptions options, TimeProvider clock)
{
    public async Task<SmsMessage> GetAsync(Guid appId, Guid id, CancellationToken cancellationToken) =>
        await ForClient(appId).SingleOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw NotFound();

    public async Task<SmsMessage> GetByClientKeyAsync(Guid appId, string key, CancellationToken cancellationToken) =>
        await ForClient(appId).SingleOrDefaultAsync(x => x.IdempotencyKey == key, cancellationToken) ?? throw NotFound();

    public async Task<Page<SmsMessage>> ListAsync(
        Guid appId, int? page, int? pageSize, SmsStatus? status, DateTimeOffset? from, DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var query = ForClient(appId);
        if (status.HasValue)
        {
            if (!Enum.IsDefined(status.Value))
                throw SubmissionRules.Invalid("invalid_status", "Wybierz prawidłowy status.");
            query = query.Where(message => message.Status == status.Value);
        }
        if (from is not null)
            query = query.Where(message => message.CreatedAt >= from.Value.UtcDateTime);
        if (to is not null)
            query = query.Where(message => message.CreatedAt < to.Value.UtcDateTime);
        return await PaginateAsync(query, page, pageSize, cancellationToken);
    }

    public async Task<Page<SmsMessage>> PaginateAsync(
        IQueryable<SmsMessage> query, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var number = page ?? 1;
        var size = pageSize ?? options.MaxPageSize;
        if (number < 1 || size <= 0 || size > options.MaxPageSize || ((long)number - 1) * size > int.MaxValue)
            throw SubmissionRules.Invalid("invalid_pagination", "Nieprawidłowa strona lub rozmiar strony.");
        var count = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.Id)
            .Skip((number - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new Page<SmsMessage>(number, size, count, rows);
    }

    public async Task<ClientUsage> UsageAsync(Guid appId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = now.Date;
        var monthStart = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var dryRun = await db.GatewaySettings.AsNoTracking().Select(x => x.DryRun).SingleAsync(cancellationToken);
        var query = ForClient(appId).Where(x => x.CountsTowardQuota && x.IsSimulated == dryRun);
        var daily = await TotalsAsync(query.Where(x => x.AccountingAt >= today && x.AccountingAt < today.AddDays(1)), cancellationToken);
        var monthly = await TotalsAsync(query.Where(x => x.AccountingAt >= monthStart && x.AccountingAt < monthStart.AddMonths(1)),
            cancellationToken);
        return new ClientUsage(options.Currency, dryRun, daily, monthly);
    }

    public async Task<ClientBalance> BalanceAsync(Guid appId, CancellationToken cancellationToken)
    {
        var usage = await UsageAsync(appId, cancellationToken);
        var policy = await db.UsagePolicies.AsNoTracking().SingleOrDefaultAsync(x => x.ClientApplicationId == appId && x.Enabled,
            cancellationToken);
        static long? Remaining(long? budget, UsageTotals totals) => budget.HasValue && totals.ReservedMinorUnits.HasValue
            ? Math.Max(0, budget.Value - totals.ReservedMinorUnits.Value)
            : null;

        return new ClientBalance(usage.Currency, usage.Simulated,
            Remaining(policy?.DailyBudgetMinorUnits, usage.Daily),
            Remaining(policy?.MonthlyBudgetMinorUnits, usage.Monthly));
    }

    private IQueryable<SmsMessage> ForClient(Guid appId) => db.SmsMessages.AsNoTracking().Where(x => x.ClientApplicationId == appId);

    private static async Task<UsageTotals> TotalsAsync(IQueryable<SmsMessage> query, CancellationToken cancellationToken)
    {
        var sums = await query.GroupBy(_ => 1).Select(group => new
        {
            Count = group.Count(),
            Segments = group.Sum(x => x.ActualSegmentCount ?? x.EstimatedSegmentCount),
            KnownCostCount = group.Count(x => x.ActualCostMinorUnits != null),
            Cost = group.Sum(x => x.ActualCostMinorUnits ?? 0),
            KnownReservedCount = group.Count(x => x.ActualCostMinorUnits != null || x.EstimatedCostMinorUnits != null),
            Reserved = group.Sum(x => x.ActualCostMinorUnits ?? x.EstimatedCostMinorUnits ?? 0)
        }).SingleOrDefaultAsync(cancellationToken);

        return sums is null ? new UsageTotals(0, 0, null, 0) : new UsageTotals(sums.Count, sums.Segments,
            sums.KnownCostCount == sums.Count ? sums.Cost : null,
            sums.KnownReservedCount == sums.Count ? sums.Reserved : null);
    }

    private static GatewayException NotFound() => new(GatewayError.NotFound, "message_not_found", "Wiadomość nie istnieje.");
}
