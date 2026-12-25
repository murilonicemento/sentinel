using ChannelsService.Application.DTOs;
using ChannelsService.Application.Interfaces;
using ChannelsService.Domain.Entities;
using ChannelsService.Domain.Enums;
using ChannelsService.Domain.Events;
using Microsoft.Extensions.Logging;

namespace ChannelsService.Infrastructure.Providers;

public abstract class ChannelProviderBase : IChannelProvider, IResilientChannelProvider
{
    protected readonly ILogger _logger;

    protected ChannelProviderBase(ILogger logger, ProviderResilienceDTO? resilienceOptions = null)
    {
        _logger = logger;
        ResilienceDto = resilienceOptions ?? new();
    }

    public ProviderResilienceDTO ResilienceDto { get; }

    public abstract ChannelTypeEnum ChannelTypeEnum { get; }
    public virtual string ProviderName => ChannelTypeEnum.ToString();

    public abstract Task<DeliveryResultDTO> SendAsync(NotificationEvent notification,
        CancellationToken cancellationToken);

    public ProviderResilienceDTO ResilienceOptions => ResilienceDto;

    /// <summary>
    /// A permanent failure for a provider whose credentials are not configured, so the delivery follows the normal
    /// fallback and dead-letter path instead of failing the whole notification.
    /// </summary>
    protected DeliveryResultDTO ProviderNotConfigured(NotificationEvent notification, string missingSetting)
    {
        _logger.LogWarning("{Provider} is not configured ({MissingSetting} missing); event {EventId} not sent.",
            ProviderName, missingSetting, notification.EventId);
        return new DeliveryResultDTO
        {
            Success = false,
            IsTransient = false,
            Error = $"{ProviderName} is not configured.",
            ProviderName = ProviderName
        };
    }
}