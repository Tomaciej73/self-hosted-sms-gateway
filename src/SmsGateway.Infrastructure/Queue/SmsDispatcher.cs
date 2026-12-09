using Microsoft.Extensions.Logging;
using SmsGateway.Application.Providers;

namespace SmsGateway.Infrastructure.Queue;

public sealed class SmsDispatcher(SmsQueue queue, SmsProviderRegistry registry, TimeProvider clock, ILogger<SmsDispatcher> logger)
{
    public async Task<bool> DispatchOneAsync(CancellationToken cancellationToken)
    {
        var lease = await queue.TryClaimAsync(cancellationToken);
        if (lease is null)
            return false;

        SmsProviderSendResult? receipt = null;
        SmsProviderException? failure = null;
        try
        {
            if (lease.Request.ExpiresAt <= clock.GetUtcNow().UtcDateTime)
                throw new SmsProviderException(ProviderFailureKind.Validation, "ttl_elapsed", "Wygasł termin wysyłki.");
            var implementation = registry.Find(lease.Provider.Type) ?? throw SmsProviderException.Unsupported();
            receipt = await implementation.SendAsync(lease.Provider, lease.Request, cancellationToken);
        }
        catch (SmsProviderException exception)
        {
            failure = exception;
            logger.LogWarning("Wynik dostawcy dla wiadomości {MessageId}: {ProviderCode}", lease.MessageId, failure.Code);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("Nieznany wynik wiadomości {MessageId}: {ErrorType}", lease.MessageId, exception.GetType().Name);
        }

        await queue.CompleteAsync(lease, receipt, failure, cancellationToken);
        return true;
    }
}
