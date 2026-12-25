using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Sentinel.Security;

/// <summary>
/// Gets this service's access token with client credentials and reuses it until shortly before it expires. Callers
/// waiting for a renewal share a single request.
/// </summary>
public sealed class ServiceTokenProvider
{
    public const string HttpClientName = "Sentinel.ServiceToken";

    private static readonly TimeSpan RenewBeforeExpiry = TimeSpan.FromSeconds(60);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ServiceTokenOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _renewal = new(1, 1);
    private string? _token;
    private DateTimeOffset _renewAt;

    public ServiceTokenProvider(IHttpClientFactory httpClientFactory, IOptions<ServiceTokenOptions> options,
        TimeProvider timeProvider)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _timeProvider = timeProvider;
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentToken() is { } token) return token;

        await _renewal.WaitAsync(cancellationToken);
        try
        {
            if (CurrentToken() is { } renewed) return renewed;

            var response = await RequestTokenAsync(cancellationToken);
            var lifetime = TimeSpan.FromSeconds(Math.Max(response.ExpiresIn, 1));
            _token = response.AccessToken;
            _renewAt = _timeProvider.GetUtcNow() + (lifetime > RenewBeforeExpiry * 2 ? lifetime - RenewBeforeExpiry : lifetime / 2);
            return _token;
        }
        finally
        {
            _renewal.Release();
        }
    }

    /// <summary>
    /// Drops <paramref name="token"/> from the cache when a service refused it (for example after the identity
    /// provider was recreated with new signing keys), so the next call requests a new one. A token renewed in the
    /// meantime is kept.
    /// </summary>
    public void Invalidate(string token)
    {
        // A reference write is atomic; a caller racing with this gets either the old token (refused once more) or a
        // new one.
        if (string.Equals(_token, token, StringComparison.Ordinal)) _token = null;
    }

    private string? CurrentToken() => _token is not null && _timeProvider.GetUtcNow() < _renewAt ? _token : null;

    private async Task<TokenResponse> RequestTokenAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = _options.ClientId,
                ["client_secret"] = _options.ClientSecret
            })
        };

        // The response body is not read on failure: it may echo client details and is useless to the caller.
        using var response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(
                $"The identity provider refused the token request of client '{_options.ClientId}'.",
                inner: null, response.StatusCode);

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
        if (token is not { AccessToken.Length: > 0 })
            throw new HttpRequestException("The identity provider answered without an access token.");

        return token;
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
