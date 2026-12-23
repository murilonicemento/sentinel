using TenantsBilling.Domain.Aggregates;
using TenantsBilling.Domain.Enums;
using TenantsBilling.Domain.Repositories;

namespace TenantsBilling.Application.DTOs;

public sealed record TenantDTO(
    Guid Id,
    string Name,
    Guid PlanId,
    string Status,
    string Region,
    string TimeZone,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public static TenantDTO From(Tenant tenant) => new(
        tenant.Id,
        tenant.Name,
        tenant.PlanId,
        tenant.Status.ToString(),
        tenant.Region,
        tenant.TimeZone,
        tenant.CreatedAt,
        tenant.UpdatedAt);
}

public sealed record PlanDTO(
    Guid Id,
    string Name,
    int MaxEventsPerMonth,
    int MaxAlertsPerMonth,
    int MaxApiRequestsPerMonth,
    int MaxChannelsPerMonth,
    int SoftLimitPercentage,
    int HardLimitPercentage,
    bool IsActive)
{
    public static PlanDTO From(Plan plan) => new(
        plan.Id,
        plan.Name,
        plan.MaxEventsPerMonth,
        plan.MaxAlertsPerMonth,
        plan.MaxApiRequestsPerMonth,
        plan.MaxChannelsPerMonth,
        plan.SoftLimitPercentage,
        plan.HardLimitPercentage,
        plan.IsActive);
}

public sealed record UsageResultDTO(Guid TenantId, string QuotaStatus)
{
    public static UsageResultDTO From(Guid tenantId, TenantQuotaStatus status) => new(tenantId, status.ToString());
}

/// <summary>Consumption of the tenant's current billing period (<c>yyyy-MM</c>, in the tenant's time zone).</summary>
public sealed record TenantQuotaDTO(Guid TenantId, string Period, string Status, ResourceQuotaDTO Events,
    ResourceQuotaDTO Alerts, ResourceQuotaDTO ApiRequests, ResourceQuotaDTO Channels)
{
    public static TenantQuotaDTO From(Guid tenantId, TenantQuota quota) => new(tenantId, quota.Period,
        quota.Status.ToString(), ResourceQuotaDTO.From(quota.Events), ResourceQuotaDTO.From(quota.Alerts),
        ResourceQuotaDTO.From(quota.ApiRequests), ResourceQuotaDTO.From(quota.Channels));
}

/// <param name="Status"><c>WithinLimit</c>, <c>SoftLimit</c> or <c>HardLimit</c>, from this resource's percentage.</param>
public sealed record ResourceQuotaDTO(long Used, int Limit, double Percentage, string Status)
{
    public static ResourceQuotaDTO From(ResourceQuota quota) =>
        new(quota.Used, quota.Limit, quota.Percentage, quota.Status.ToString());
}

public sealed record PagedResultDTO<T>
{
    public required IReadOnlyList<T> Items { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
    public long TotalItems { get; init; }
    public int TotalPages { get; init; }

    public static PagedResultDTO<T> From<TSource>(PagedList<TSource> list, int page, int pageSize, Func<TSource, T> map) => new()
    {
        Items = list.Items.Select(map).ToList(),
        Page = page,
        PageSize = pageSize,
        TotalItems = list.TotalItems,
        TotalPages = (int)Math.Ceiling(list.TotalItems / (double)pageSize)
    };
}

public sealed record ResponseBaseDTO<T>
{
    public int StatusCode { get; init; }
    public bool Success { get; init; }
    public required T Data { get; init; }
}
