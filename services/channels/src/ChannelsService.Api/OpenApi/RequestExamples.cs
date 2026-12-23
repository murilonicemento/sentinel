using ChannelsService.Api.Controllers;
using ChannelsService.Domain.Enums;
using Sentinel.Http;

namespace ChannelsService.Api.OpenApi;

// Hand-written request examples for the OpenAPI document (api-design.md); the other bodies are generated
// from their schema by Sentinel.Http.OpenApiExamples.

public sealed class SendNotificationExample : IOpenApiExampleProvider
{
    public object GetExample() => new SendNotificationRequest
    {
        EventId = "alert:3fa85f64-5717-4562-b3fc-2c963f66afa6:1",
        TenantId = "tenant-a",
        UserId = "operator-01",
        EventType = "AlertTriggered",
        CorrelationId = "0af7651916cd43dd8448eb211c80319c",
        Priority = NotificationPriorityEnum.High,
        Message = new NotificationMessageRequest
        {
            Title = "Flood alert - SP-CAPITAL",
            Body = "Risk level High in your region. Follow the civil defense guidance."
        },
        Channels = [ChannelTypeEnum.Sms, ChannelTypeEnum.Email]
    };
}
