using ChannelsService.Application.DTOs;
using ChannelsService.Application.Interfaces;
using ChannelsService.Domain.Entities;
using ChannelsService.Domain.Enums;
using ChannelsService.Domain.Events;

namespace ChannelsService.Application.Services;

public sealed class FallbackExecutor : IFallbackExecutor
{
    public IReadOnlyList<ChannelTypeEnum> GetFallbackOrder(NotificationEvent notification, TenantChannelDTO dto)
    {
        var requestedChannels = notification.Channels?.Distinct().ToList() ?? new List<ChannelTypeEnum>();
        var enabledChannels = dto.EnabledChannels.Any() ? dto.EnabledChannels : Enum.GetValues<ChannelTypeEnum>().Cast<ChannelTypeEnum>().ToList();

        var candidateChannels = requestedChannels.Any()
            ? requestedChannels.Where(dto.EnabledChannels.Contains).ToList()
            : enabledChannels;

        var byPriority = candidateChannels
            .Distinct()
            .OrderBy(channel => dto.PriorityOrder.GetValueOrDefault(channel, int.MaxValue))
            .ToList();

        if (!dto.FallbackOrder.Any() || !notification.FallbackEnabled)
            return byPriority;

        // FallbackOrder only orders the candidates: every candidate is still tried, and the ones it does not list go
        // after it, by priority, instead of being dropped.
        var ordered = dto.FallbackOrder.Where(candidateChannels.Contains).Distinct().ToList();
        ordered.AddRange(byPriority.Where(channel => !ordered.Contains(channel)));
        return ordered;
    }
}