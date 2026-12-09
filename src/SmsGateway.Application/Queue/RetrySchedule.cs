using SmsGateway.Domain;

namespace SmsGateway.Application.Queue;

public static class RetrySchedule
{
    public static DateTime Next(DateTime now, GatewaySettings settings, int attemptNumber, TimeSpan? retryAfter = null)
    {
        var exponentialSeconds = settings.RetryBaseSeconds * Math.Pow(2, Math.Max(0, attemptNumber - 1));
        var ceiling = Math.Min(exponentialSeconds, settings.RetryMaxSeconds);
        var delay = TimeSpan.FromSeconds(ceiling * (0.5 + Random.Shared.NextDouble() / 2));
        if (retryAfter is { } providerDelay && providerDelay > delay)
            delay = providerDelay;
        return now + delay;
    }
}
