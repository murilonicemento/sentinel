using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Sentinel.Security;

/// <summary>
/// Attaches this service's access token to calls made to other Sentinel services. When a call is refused with
/// <c>401</c>, the token is dropped and the call is sent once more with a new one: a cached token stops being valid
/// before it expires when the identity provider changes its signing keys (a recreated Keycloak) or the client's secret.
/// </summary>
/// <remarks>
/// A body that cannot be read twice (a <see cref="StreamContent"/> over a network or file stream, a multipart body
/// with one) is read into memory before the first send when it holds at most <see cref="MaxResendableBodyBytes"/>, so
/// the second send carries the same bytes. A larger body is sent as it comes, and a <c>401</c> on it is returned
/// without the second send.
/// </remarks>
public sealed class ServiceTokenHandler : DelegatingHandler
{
    /// <summary>Largest body that is buffered so it can be sent again after a <c>401</c>.</summary>
    public const int MaxResendableBodyBytes = 1024 * 1024;

    private readonly ServiceTokenProvider _tokenProvider;

    public ServiceTokenHandler(ServiceTokenProvider tokenProvider)
    {
        _tokenProvider = tokenProvider;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var canResend = await PrepareBodyAsync(request, cancellationToken);
        var token = await _tokenProvider.GetTokenAsync(cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized || !canResend) return response;

        _tokenProvider.Invalidate(token);
        var renewed = await _tokenProvider.GetTokenAsync(cancellationToken);
        if (string.Equals(renewed, token, StringComparison.Ordinal)) return response;

        response.Dispose();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", renewed);
        return await base.SendAsync(request, cancellationToken);
    }

    /// <summary>Makes the body readable twice when it is small enough; returns whether the call may be resent.</summary>
    private static async Task<bool> PrepareBodyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Buffered and JSON bodies are produced again on every send.
        if (request.Content is null or ByteArrayContent or JsonContent or BufferedBodyContent) return true;

        var original = request.Content;
        var source = await original.ReadAsStreamAsync(cancellationToken);
        var prefix = new MemoryStream();
        var chunk = new byte[81920];
        while (prefix.Length <= MaxResendableBodyBytes)
        {
            var read = await source.ReadAsync(chunk, cancellationToken);
            if (read == 0)
            {
                request.Content = new BufferedBodyContent(original, prefix.ToArray(), rest: null);
                return true;
            }

            prefix.Write(chunk, 0, read);
        }

        // Too large to keep: the bytes already read go first, then the rest of the original stream, once.
        request.Content = new BufferedBodyContent(original, prefix.ToArray(), rest: source);
        return false;
    }

    /// <summary>
    /// The body read by <see cref="PrepareBodyAsync"/>, with the original's headers. It owns the original content and
    /// disposes it with itself, as the request would have.
    /// </summary>
    private sealed class BufferedBodyContent : HttpContent
    {
        private readonly HttpContent _original;
        private readonly byte[] _prefix;
        private readonly Stream? _rest;
        private bool _sent;

        public BufferedBodyContent(HttpContent original, byte[] prefix, Stream? rest)
        {
            _original = original;
            _prefix = prefix;
            _rest = rest;
            foreach (var header in original.Headers)
            {
                if (header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) && rest is null) continue;
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            await SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context,
            CancellationToken cancellationToken)
        {
            if (_rest is not null)
            {
                if (_sent) throw new InvalidOperationException("The request body was larger than "
                    + $"{MaxResendableBodyBytes} bytes and has already been sent.");
                _sent = true;
            }

            await stream.WriteAsync(_prefix, cancellationToken);
            if (_rest is not null) await _rest.CopyToAsync(stream, cancellationToken);
        }

        protected override bool TryComputeLength(out long length)
        {
            if (_rest is null)
            {
                length = _prefix.Length;
                return true;
            }

            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _original.Dispose();
            base.Dispose(disposing);
        }
    }
}
