using System.Net.Http.Headers;

namespace Sentinel.Security;

/// <summary>Attaches this service's access token to calls made to other Sentinel services.</summary>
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
        request.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", await _tokenProvider.GetTokenAsync(cancellationToken));
        return await base.SendAsync(request, cancellationToken);
    }
}
