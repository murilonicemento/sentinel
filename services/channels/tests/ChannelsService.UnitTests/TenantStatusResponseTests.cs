using System.Text.Json;
using ChannelsService.Infrastructure.Services;
using Xunit;

namespace ChannelsService.UnitTests;

public class TenantStatusResponseTests
{
    [Theory]
    [InlineData("{\"status\":1}", false)]
    [InlineData("{\"status\":\"Active\"}", false)]
    [InlineData("{\"data\":{\"status\":1}}", false)]
    [InlineData("{\"statusCode\":200,\"success\":true,\"data\":{\"status\":\"Active\"}}", true)]
    [InlineData("{\"data\":{\"status\":\"active\"}}", true)]
    [InlineData("{\"data\":{\"status\":\"Suspended\"}}", false)]
    [InlineData("{\"data\":{\"status\":\"Canceled\"}}", false)]
    [InlineData("{\"name\":\"tenant\"}", false)]
    [InlineData("[]", false)]
    public void IsActive_AcceptsOnlyTheV1EnvelopeWithAStringStatus(string json, bool expected)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Equal(expected, TenantStatusResponse.IsActive(document.RootElement));
    }
}
