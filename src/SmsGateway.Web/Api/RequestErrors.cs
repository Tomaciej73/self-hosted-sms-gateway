using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Diagnostics;
using SmsGateway.Application.Queue;

namespace SmsGateway.Web.Api;

public sealed class RequestErrors(ILogger<RequestErrors> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (context.RequestAborted.IsCancellationRequested)
            return true;
        if (exception is AntiforgeryValidationException)
        {
            await Error(context, 400, "csrf_validation", "Odśwież formularz i spróbuj ponownie.").ExecuteAsync(context);
            return true;
        }
        if (exception is GatewayException error)
        {
            var status = error.Kind switch
            {
                GatewayError.Validation => StatusCodes.Status400BadRequest,
                GatewayError.NotFound => StatusCodes.Status404NotFound,
                GatewayError.Conflict => StatusCodes.Status409Conflict,
                GatewayError.Limit => StatusCodes.Status429TooManyRequests,
                _ => StatusCodes.Status503ServiceUnavailable
            };
            await Error(context, status, error.Code, error.Message).ExecuteAsync(context);
            return true;
        }
        if (exception is BadHttpRequestException invalid)
        {
            await Error(context, invalid.StatusCode, "invalid_request", "Nieprawidłowe żądanie.").ExecuteAsync(context);
            return true;
        }

        logger.LogError("Nieobsłużony błąd bramki {ExceptionType} dla {RequestId}", exception.GetType().Name, context.TraceIdentifier);
        await Error(context, 500, "internal_error", "Wewnętrzny błąd bramki.").ExecuteAsync(context);
        return true;
    }

    public static IResult Error(HttpContext context, int status, string code, string message) =>
        context.Request.Path.StartsWithSegments(AndroidEndpoints.Prefix)
            ? Results.Json(new AndroidError(status, message), statusCode: status)
            : Results.Problem(statusCode: status, detail: message, extensions: new Dictionary<string, object?>
            {
                ["code"] = code,
                ["correlationId"] = context.TraceIdentifier
            });
}
