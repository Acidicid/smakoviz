using System.Net.Http.Headers;
using System.Text.Json.Serialization;

namespace Platform.Aggregator.Security;

/// <summary>Налаштування клієнта "aggregator" в IdentityServer (Лаб. 09, Ч.2).</summary>
public sealed class ClientCredentialsOptions
{
    /// <summary>https://localhost:5001 — передає AppHost (Authentication__IdentityServer__Authority).</summary>
    public string? Authority { get; set; }
    public string ClientId { get; set; } = "aggregator";
    public string ClientSecret { get; set; } = "aggregator-dev-secret";
    public string Scope { get; set; } = "orders.read products.read reviews.read";
}

/// <summary>
/// Токен Client Credentials (сервіс-до-сервісу, без користувача): POST {authority}/connect/token з
/// grant_type=client_credentials. Токен кешується до закінчення (мінус 60 с запасу) — не ходимо в IdentityServer
/// на кожен виклик. Аналогія: службова перепустка, яку беруть зранку на прохідній і носять увесь день,
/// а не оформлюють заново перед кожними дверима.
/// </summary>
public sealed class ClientCredentialsTokenProvider(
    IHttpClientFactory httpClientFactory,
    Microsoft.Extensions.Options.IOptions<ClientCredentialsOptions> options,
    ILogger<ClientCredentialsTokenProvider> logger)
{
    public const string HttpClientName = "identityserver-token";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTime _expiresAt = DateTime.MinValue;

    public async Task<string?> GetTokenAsync(CancellationToken ct)
    {
        if (_token is not null && DateTime.UtcNow < _expiresAt)
            return _token;

        await _lock.WaitAsync(ct);
        try
        {
            if (_token is not null && DateTime.UtcNow < _expiresAt)
                return _token;

            var settings = options.Value;
            if (string.IsNullOrWhiteSpace(settings.Authority))
            {
                logger.LogWarning("IdentityServer authority is not configured — calls go without a service token");
                return null;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.Authority.TrimEnd('/')}/connect/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = settings.ClientId,
                    ["client_secret"] = settings.ClientSecret,
                    ["scope"] = settings.Scope
                })
            };

            using var response = await httpClientFactory.CreateClient(HttpClientName).SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("Client credentials token request failed: {StatusCode} {Body}",
                    (int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
                return null;
            }

            var token = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
            _token = token?.AccessToken;
            _expiresAt = DateTime.UtcNow.AddSeconds(Math.Max((token?.ExpiresIn ?? 0) - 60, 30));
            logger.LogInformation("Service token for {ClientId} obtained, scopes {Scope}, valid {ExpiresIn} s",
                settings.ClientId, settings.Scope, token?.ExpiresIn);
            return _token;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException { CancellationToken.IsCancellationRequested: false })
        {
            logger.LogError(ex, "IdentityServer is unavailable — calls go without a service token");
            return null;
        }
        finally
        {
            _lock.Release();
        }
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

/// <summary>DelegatingHandler: додає Authorization: Bearer &lt;service token&gt; до кожного gRPC / HTTP виклику мікросервісів.</summary>
public sealed class ClientCredentialsTokenHandler(ClientCredentialsTokenProvider tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Headers.Authorization is null && await tokens.GetTokenAsync(ct) is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await base.SendAsync(request, ct);
    }
}
