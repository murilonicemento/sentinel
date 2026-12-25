using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Sentinel.Security;

/// <summary>
/// Attaches this service's access token to calls made to other Sentinel services. When a call is refused with
/// <c>401</c>, the token is dropped and the call is sent once more with a new one: a cached token stops being valid
/// before it expires when the identity provider changes its signing keys (a recreated Keycloak) or the client's secret.
/// </summary>
public sealed class ServiceTokenHandler : DelegatingHandler
{
    private readonly ServiceTokenProvider _tokenProvider;

    public ServiceTokenHandler(ServiceTokenProvider tokenProvider)
    {
        _tokenProvider = tokenProvider;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var token = await _tokenProvider.GetTokenAsync(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized || !CanResend(request.Content)) return response;

        _tokenProvider.Invalidate(token);
        var renewed = await _tokenProvider.GetTokenAsync(cancellationToken);
        if (string.Equals(renewed, token, StringComparison.Ordinal)) return response;

        response.Dispose();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", renewed);
        return await base.SendAsync(request, cancellationToken);
    }

    // Buffered and JSON bodies can be read again; a stream body may already be consumed.
    private static bool CanResend(HttpContent? content) => content is null or ByteArrayContent or JsonContent;
}
