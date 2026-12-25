using ChannelsService.Domain.Enums;
using ChannelsService.Domain.Events;
using ChannelsService.Infrastructure.Options;
using ChannelsService.Infrastructure.Providers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ChannelsService.UnitTests.Providers;

/// <summary>
/// Local environments run without provider credentials: a provider must still be constructible and report a permanent
/// failure, so the notification follows fallback and dead-letter instead of failing as a whole.
/// </summary>
public class UnconfiguredProviderTests
{
    private static readonly NotificationEvent Notification = new()
    {
        EventId = "alert:window:1",
        TenantId = "tenant-1",
        UserId = "+5511999999999",
        Channels = new List<ChannelTypeEnum> { ChannelTypeEnum.Email, ChannelTypeEnum.Sms },
        Metadata = new Dictionary<string, string> { ["recipientEmail"] = "ops@example.com" }
    };

    [Fact]
    public async Task SendGridWithoutApiKeyFailsPermanently()
    {
        var provider = new SendGridEmailChannelProvider(NullLogger<SendGridEmailChannelProvider>.Instance,
            Microsoft.Extensions.Options.Options.Create(new ChannelProviderSettings<SendGridProviderOptions>()));

        var result = await provider.SendAsync(Notification, CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.IsTransient);
        Assert.Equal("SendGrid", result.ProviderName);
    }

    [Fact]
    public async Task TwilioSmsWithoutCredentialsFailsPermanently()
    {
        var provider = new TwilioSmsChannelProvider(NullLogger<TwilioSmsChannelProvider>.Instance,
            Microsoft.Extensions.Options.Options.Create(new ChannelProviderSettings<TwilioProviderOptions>()));

        var result = await provider.SendAsync(Notification, CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.IsTransient);
        Assert.Equal("Twilio", result.ProviderName);
    }

    [Fact]
    public async Task TwilioWhatsAppWithoutCredentialsFailsPermanently()
    {
        var provider = new TwilioWhatsAppChannelProvider(NullLogger<TwilioWhatsAppChannelProvider>.Instance,
            Microsoft.Extensions.Options.Options.Create(new ChannelProviderSettings<TwilioProviderOptions>()));

        var result = await provider.SendAsync(Notification, CancellationToken.None);

        Assert.False(result.Success);
        Assert.False(result.IsTransient);
        Assert.Equal("TwilioWhatsApp", result.ProviderName);
    }
}
