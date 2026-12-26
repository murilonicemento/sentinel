using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ChannelsService.Domain.Entities;
using ChannelsService.Domain.Enums;
using ChannelsService.IntegrationTests.Support;

namespace ChannelsService.IntegrationTests;

/// <summary><c>Platform.Read</c> reads the delivery attempts of every tenant and sends nothing (ADR-0022).</summary>
public class ChannelsPlatformReadTests : IClassFixture<ChannelsApiFactory>
{
    private const string BasePath = "/api/v1/channels";
    private const string PlatformRead = "Platform.Read";

    private readonly ChannelsApiFactory _factory;

    public ChannelsPlatformReadTests(ChannelsApiFactory factory)
    {
        _factory = factory;
    }

    private static object Notification(string tenantId, string eventId) => new
    {
        eventId,
        tenantId,
        priority = "High",
        message = new { title = "Flood alert", body = "Leave the area" },
        channels = new[] { "Sms" }
    };

    [Fact]
    public async Task GetAttempts_WithPlatformRead_ReturnsTheAttemptsOfEveryTenant()
    {
        var eventId = $"evt-{Guid.NewGuid():N}";
        var start = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        await _factory.Attempts.AddAsync(new DeliveryAttempt
        { AttemptId = "a", EventId = eventId, TenantId = "tenant-a", Channel = ChannelTypeEnum.Sms, Timestamp = start });
        await _factory.Attempts.AddAsync(new DeliveryAttempt
        { AttemptId = "b", EventId = eventId, TenantId = "tenant-b", Channel = ChannelTypeEnum.Email, Timestamp = start.AddSeconds(1) });

        var body = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .GetFromJsonAsync<JsonElement>($"{BasePath}/notifications/{eventId}/attempts");

        var data = body.GetProperty("data");
        Assert.Equal(["a", "b"], data.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("attemptId").GetString()));
    }

    [Theory]
    [InlineData("/api/v1/channels/notifications")]
    [InlineData("/api/v1/channels/dead-letters/reprocess")]
    public async Task Writes_WithOnlyPlatformRead_Return403AndSendNothing(string path)
    {
        var eventId = $"evt-{Guid.NewGuid():N}";

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead]))
            .PostAsJsonAsync(path, Notification("tenant-a", eventId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(eventId, _factory.Dispatch.Dispatched);
        Assert.DoesNotContain(_factory.Publisher.Published, published => published.EventId == eventId);
    }

    [Theory]
    [InlineData("/api/v1/channels/notifications")]
    [InlineData("/api/v1/channels/dead-letters/reprocess")]
    public async Task Writes_WithPlatformReadAndWrite_AreDeniedOnAnotherTenant(string path)
    {
        var eventId = $"evt-{Guid.NewGuid():N}";

        var response = await _factory.CreateClientWithToken(TestTokens.User([PlatformRead, "Channels.Write"], ["tenant-a"]))
            .PostAsJsonAsync(path, Notification("tenant-b", eventId));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(eventId, _factory.Dispatch.Dispatched);
        Assert.DoesNotContain(_factory.Publisher.Published, published => published.EventId == eventId);
    }
}
