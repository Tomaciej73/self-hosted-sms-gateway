using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using SmsGateway.Application;

namespace SmsGateway.Web.Api;

public sealed class OpenApiSecurity : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info.Title = "SMS Gateway";
        var schemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            [ClientAuthentication.ApiScheme] = new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = ClientAuthentication.ApiKeyHeader
            },
            [ClientAuthentication.BasicScheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "basic" }
        };
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes = schemes;

        foreach (var (path, entry) in document.Paths)
        {
            var scheme = path.StartsWith(GatewayContract.ApiPrefix + "/", StringComparison.Ordinal)
                ? ClientAuthentication.ApiScheme
                : path.StartsWith(AndroidEndpoints.Prefix + "/", StringComparison.Ordinal) ? ClientAuthentication.BasicScheme : null;
            if (scheme is null || entry.Operations is null)
                continue;
            foreach (var operation in entry.Operations.Values)
            {
                operation.Security ??= [];
                operation.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(scheme, document)] = [] });
            }
        }
        return Task.CompletedTask;
    }
}
