using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.Options;
using Xunit;

namespace Sentinel.Security.Tests;

/// <summary>Client credentials against the identity provider's token endpoint (ADR-0020).</summary>
public class ServiceTokenProviderTests
{
    private static readonly ServiceTokenOptions Options = new()
    {
        TokenEndpoint = "http://idp.test/realms/sentinel/protocol/openid-connect/token",
        ClientId = "ingestion",
        ClientSecret = "unit-test-secret"
    };

    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero));
    private readonly TokenEndpoint _endpoint = new();

    private ServiceTokenProvider CreateProvider() =>
        new(new SingleClientFactory(_endpoint), Microsoft.Extensions.Options.Options.Create(Options), _time);

    [Fact]
    public async Task GetToken_PostsClientCredentialsToTheTokenEndpoint()
    {
        var token = await CreateProvider().GetTokenAsync();

        Assert.Equal("token-1", token);
        var request = Assert.Single(_endpoint.Requests);
        Assert.Equal(Options.TokenEndpoint, request.Uri);
        Assert.Contains("grant_type=client_credentials", request.Body);
        Assert.Contains("client_id=ingestion", request.Body);
        Assert.Contains("client_secret=unit-test-secret", request.Body);
    }

    [Fact]
    public async Task GetToken_ReusesTheTokenUntilAMinuteBeforeItExpires()
    {
        var provider = CreateProvider();

        var first = await provider.GetTokenAsync();
        _time.Advance(TimeSpan.FromSeconds(239));
        var reused = await provider.GetTokenAsync();
        _time.Advance(TimeSpan.FromSeconds(1));
        var renewed = await provider.GetTokenAsync();

        Assert.Equal(first, reused);
        Assert.Equal("token-2", renewed);
        Assert.Equal(2, _endpoint.Requests.Count);
    }

    [Fact]
    public async Task GetToken_ConcurrentCallers_ShareOneRequest()
    {
        var provider = CreateProvider();
        _endpoint.Delay = TimeSpan.FromMilliseconds(50);

        var tokens = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => provider.GetTokenAsync()));

        Assert.All(tokens, token => Assert.Equal("token-1", token));
        Assert.Single(_endpoint.Requests);
    }

    [Fact]
    public async Task GetToken_RefusedRequest_ThrowsWithTheStatusAndWithoutTheBody()
    {
        _endpoint.Status = HttpStatusCode.Unauthorized;

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => CreateProvider().GetTokenAsync());

        Assert.Equal(HttpStatusCode.Unauthorized, exception.StatusCode);
        Assert.DoesNotContain("invalid_client", exception.Message);
    }

    [Fact]
    public async Task Handler_AttachesTheBearerToken()
    {
        var downstream = new RecordingHandler();
        using var client = new HttpClient(new ServiceTokenHandler(CreateProvider()) { InnerHandler = downstream });

        await client.GetAsync("http://tenants-billing/api/v1/tenants-billing/tenants/x");

        Assert.Equal("Bearer token-1", downstream.Authorization);
    }

    [Fact]
    public async Task Handler_RefusedToken_IsRenewedAndTheCallSentOnceMore()
    {
        var downstream = new RecordingHandler { RefuseFirst = 1 };
        using var client = new HttpClient(new ServiceTokenHandler(CreateProvider()) { InnerHandler = downstream });

        var response = await client.PostAsJsonAsync("http://tenants-billing/api/v1/x", new { value = 1 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], downstream.Authorizations);
        Assert.Equal(["{\"value\":1}", "{\"value\":1}"], downstream.Bodies);
    }

    [Fact]
    public async Task Handler_AStillRefusedCall_IsAnsweredWithTheSecond401()
    {
        var downstream = new RecordingHandler { RefuseFirst = 5 };
        using var client = new HttpClient(new ServiceTokenHandler(CreateProvider()) { InnerHandler = downstream });

        var response = await client.GetAsync("http://tenants-billing/api/v1/x");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(2, downstream.Authorizations.Count);
    }

    [Fact]
    public async Task Handler_AStreamBody_IsResentWithTheSameBytesAndHeaders()
    {
        var downstream = new RecordingHandler { RefuseFirst = 1 };
        using var client = new HttpClient(new ServiceTokenHandler(CreateProvider()) { InnerHandler = downstream });
        var body = new StreamContent(new ReadOnceStream("payload"u8.ToArray()));
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

        var response = await client.PostAsync("http://tenants-billing/api/v1/x", body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], downstream.Authorizations);
        Assert.Equal(["payload", "payload"], downstream.Bodies);
        Assert.Equal(["application/octet-stream", "application/octet-stream"], downstream.ContentTypes);
    }

    [Fact]
    public async Task Handler_AStreamBodyOverTheLimit_IsSentWholeOnceAndThe401Returned()
    {
        var downstream = new RecordingHandler { RefuseFirst = 1 };
        using var client = new HttpClient(new ServiceTokenHandler(CreateProvider()) { InnerHandler = downstream });
        var payload = Enumerable.Repeat((byte)'a', ServiceTokenHandler.MaxResendableBodyBytes + 1).ToArray();

        var response = await client.PostAsync("http://tenants-billing/api/v1/x",
            new StreamContent(new ReadOnceStream(payload)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Single(downstream.Authorizations);
        Assert.Equal(payload.Length, Assert.Single(downstream.Bodies).Length);
    }

    [Fact]
    public async Task Handler_AStreamBodyAtTheLimit_IsResent()
    {
        var downstream = new RecordingHandler { RefuseFirst = 1 };
        using var client = new HttpClient(new ServiceTokenHandler(CreateProvider()) { InnerHandler = downstream });
        var payload = Enumerable.Repeat((byte)'a', ServiceTokenHandler.MaxResendableBodyBytes).ToArray();

        var response = await client.PostAsync("http://tenants-billing/api/v1/x",
            new StreamContent(new ReadOnceStream(payload)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.All(downstream.Bodies, sent => Assert.Equal(payload.Length, sent.Length));
        Assert.Equal(2, downstream.Bodies.Count);
    }

    [Fact]
    public async Task Invalidate_KeepsATokenRenewedInTheMeantime()
    {
        var provider = CreateProvider();
        var first = await provider.GetTokenAsync();
        provider.Invalidate(first);
        var second = await provider.GetTokenAsync();

        provider.Invalidate(first);

        Assert.Equal(second, await provider.GetTokenAsync());
        Assert.Equal(2, _endpoint.Requests.Count);
    }

    private sealed class TokenEndpoint : HttpMessageHandler
    {
        private int _issued;

        public List<(string Uri, string Body)> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public TimeSpan Delay { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            lock (Requests) Requests.Add((request.RequestUri!.ToString(), body));
            if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
            if (Status != HttpStatusCode.OK)
                return new HttpResponseMessage(Status) { Content = new StringContent("{\"error\":\"invalid_client\"}") };

            var token = $"token-{Interlocked.Increment(ref _issued)}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{{\"access_token\":\"{token}\",\"expires_in\":300,\"token_type\":\"Bearer\"}}",
                    Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string? Authorization => Authorizations.LastOrDefault();
        public List<string> Authorizations { get; } = [];
        public List<string> Bodies { get; } = [];
        public List<string> ContentTypes { get; } = [];

        /// <summary>How many calls are refused with 401 before the others succeed.</summary>
        public int RefuseFirst { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Authorizations.Add(request.Headers.Authorization?.ToString() ?? "");
            if (request.Content is not null)
            {
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
                ContentTypes.Add(request.Content.Headers.ContentType?.MediaType ?? "");
            }
            return new HttpResponseMessage(Authorizations.Count <= RefuseFirst
                ? HttpStatusCode.Unauthorized
                : HttpStatusCode.OK);
        }
    }

    /// <summary>A network-like stream: no seeking, and its bytes can be read only once.</summary>
    private sealed class ReadOnceStream(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
