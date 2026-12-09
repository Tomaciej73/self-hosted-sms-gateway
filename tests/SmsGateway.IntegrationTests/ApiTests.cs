using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SmsGateway.Domain;
using SmsGateway.Infrastructure.Persistence;
using SmsGateway.Infrastructure.Security;
using SmsGateway.Web.Api;

namespace SmsGateway.IntegrationTests;

public sealed class ApiTests
{
    [Fact]
    public async Task KeyAuthenticationAndIsolationAreEnforced()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var first = await CreateCredentialAsync(gateway, ct);
        var second = await CreateCredentialAsync(gateway, ct);
        using var owner = ApiClient(gateway, first);
        using var other = ApiClient(gateway, second);
        using var anonymous = gateway.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var missing = await anonymous.GetAsync("/api/v1/messages", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        anonymous.DefaultRequestHeaders.Add(ClientAuthentication.ApiKeyHeader, first.Secret[..^1] + (first.Secret[^1] == '0' ? '1' : '0'));
        using var invalid = await anonymous.GetAsync("/api/v1/messages", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);

        using var accepted = await SubmitAsync(owner, "order-1", "Pierwsza wiadomość", ct);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.NotNull(accepted.Headers.Location);
        using var inaccessible = await other.GetAsync(accepted.Headers.Location, ct);
        Assert.Equal(HttpStatusCode.NotFound, inaccessible.StatusCode);
        var list = await other.GetFromJsonAsync<JsonElement>("/api/v1/messages", ct);
        Assert.Equal(0, list.GetProperty("total").GetInt32());
        var usage = await owner.GetFromJsonAsync<JsonElement>("/api/v1/usage", ct);
        Assert.Equal(1, usage.GetProperty("daily").GetProperty("messages").GetInt32());

        await using var scope = gateway.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var savedKey = await db.ApiCredentials.SingleAsync(x => x.Id == first.Id, ct);
        Assert.NotEqual(first.Secret, savedKey.KeyHash);
        Assert.Equal(64, savedKey.KeyHash.Length);
        await scope.ServiceProvider.GetRequiredService<ApiCredentials>().RevokeAsync(first.Id, "test-admin", ct);
        using var revoked = await owner.GetAsync("/api/v1/messages", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }

    [Fact]
    public async Task IdempotencyHandlesParallelRetriesAndRejectsChangedPayload()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var key = await CreateCredentialAsync(gateway, ct);
        using var client = ApiClient(gateway, key);
        var result = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SubmitAsync(client, "parallel", "Ta sama treść", ct)));
        try
        {
            Assert.Single(result, response => response.StatusCode == HttpStatusCode.Accepted);
            Assert.Equal(4, result.Count(response => response.StatusCode == HttpStatusCode.OK));
            using var changed = await SubmitAsync(client, "parallel", "Inna treść", ct);
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            Assert.Equal("application/problem+json", changed.Content.Headers.ContentType?.MediaType);
            await using var scope = gateway.Services.CreateAsyncScope();
            Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().SmsMessages.CountAsync(ct));
        }
        finally
        {
            foreach (var response in result) response.Dispose();
        }
    }

    [Fact]
    public async Task AndroidCompatibilityUsesBasicAuthAndExposesStateAfterConflict()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var key = await CreateCredentialAsync(gateway, ct);
        using var client = AndroidClient(gateway, key);
        var id = Guid.NewGuid().ToString();
        var body = new { id, textMessage = new { text = "KoleoWatch: test" }, phoneNumbers = new[] { "+48500000000" }, ttl = 120 };
        using var first = await client.PostAsJsonAsync("/3rdparty/v1/messages", body, ct);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        using var duplicate = await client.PostAsJsonAsync("/3rdparty/v1/messages", body, ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var state = await client.GetFromJsonAsync<AndroidState>($"/3rdparty/v1/messages/{id}", ct);
        Assert.NotNull(state);
        Assert.Equal(id, state.Id);
        Assert.Equal("Pending", state.State);
        using var other = AndroidClient(gateway, await CreateCredentialAsync(gateway, ct));
        using var forbidden = await other.GetAsync($"/3rdparty/v1/messages/{id}", ct);
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        using var http = AndroidClient(gateway, key, secure: false);
        using var unsafeRequest = await http.PostAsJsonAsync("/3rdparty/v1/messages", body, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, unsafeRequest.StatusCode);
    }

    [Fact]
    public async Task CancelPreventsDispatchAndOpenApiListsAuthentication()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var gateway = QueueTests.EnabledGateway();
        var key = await CreateCredentialAsync(gateway, ct);
        using var client = ApiClient(gateway, key);
        using var sending = await SubmitAsync(client, "cancel", "Treść testowa", ct);
        var body = await sending.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var id = body.GetProperty("id").GetGuid();
        using var cancelled = await client.PostAsync($"/api/v1/messages/{id}/cancel", null, ct);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        var cancelledBody = await cancelled.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        Assert.Equal("Cancelled", cancelledBody.GetProperty("status").GetString());
        var openApi = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json", ct);
        var schemes = openApi.GetProperty("components").GetProperty("securitySchemes");
        Assert.Equal("X-API-Key", schemes.GetProperty(ClientAuthentication.ApiScheme).GetProperty("name").GetString());
        Assert.Equal("basic", schemes.GetProperty(ClientAuthentication.BasicScheme).GetProperty("scheme").GetString());
    }

    internal static async Task<NewApiCredential> CreateCredentialAsync(GatewayFactory gateway, CancellationToken ct, Guid? applicationId = null)
    {
        var appId = applicationId ?? await QueueTests.CreateApplicationAsync(gateway, ct);
        await using var scope = gateway.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApiCredentials>().CreateAsync(appId, "integration", null, "test-admin", ct);
    }

    internal static HttpClient ApiClient(GatewayFactory gateway, NewApiCredential key)
    {
        var client = gateway.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add(ClientAuthentication.ApiKeyHeader, key.Secret);
        return client;
    }

    internal static HttpClient AndroidClient(GatewayFactory gateway, NewApiCredential key, bool secure = true)
    {
        var client = gateway.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri(secure ? "https://localhost" : "http://localhost")
        });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{key.Prefix}:{key.Secret}")));
        return client;
    }

    internal static async Task<HttpResponseMessage> SubmitAsync(HttpClient client, string key, string text, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/messages")
        {
            Content = JsonContent.Create(new { recipient = "+48500000000", message = text })
        };
        request.Headers.Add(MessageEndpoints.IdempotencyHeader, key);
        return await client.SendAsync(request, ct);
    }
}
