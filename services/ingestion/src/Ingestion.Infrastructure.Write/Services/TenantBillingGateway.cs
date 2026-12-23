using System.Net.Http.Json;
using System.Text.Json;
using Ingestion.Application.Interfaces.Services;
using Microsoft.Extensions.Logging;

namespace Ingestion.Infrastructure.Write.Services;

public sealed class TenantBillingGateway : ITenantBillingGateway
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<TenantBillingGateway> _logger;
    private readonly TenantQuotaCache _quotaCache;

    public TenantBillingGateway(HttpClient httpClient, ILogger<TenantBillingGateway> logger,
        TenantQuotaCache quotaCache)
    {
        _httpClient = httpClient;
        _logger = logger;
        _quotaCache = quotaCache;
    }

    public async Task<bool> IsEventQuotaExhaustedAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        if (_quotaCache.TryGet(tenantId, out var cached)) return cached;

        var exhausted = false;
        try
        {
            var response = await _httpClient.GetAsync($"/api/v1/tenants-billing/tenants/{tenantId}/quota",
                cancellationToken);
            if (response.IsSuccessStatusCode)
                exhausted = TenantQuotaResponse.IsEventQuotaExhausted(
                    await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken));
            else
                _logger.LogWarning(
                    "Quota of tenant {TenantId} not answered by tenants-billing ({StatusCode}); the collection is accepted",
                    tenantId, (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Fails open: the quota is a billing rule and must not stop risk events when tenants-billing is down.
            _logger.LogWarning(ex, "Quota of tenant {TenantId} could not be read; the collection is accepted", tenantId);
        }

        // An unanswered quota is remembered too, so an outage of tenants-billing does not slow every collection.
        _quotaCache.Set(tenantId, exhausted);
        return exhausted;
    }

    public async Task<bool> ValidateTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"/api/v1/tenants-billing/tenants/{tenantId}", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Tenant validation rejected by billing service for tenant {TenantId}. Status: {StatusCode}", tenantId, response.StatusCode);
                return false;
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            return TenantStatusResponse.IsActive(body);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to validate tenant {TenantId} against Tenants Billing service.", tenantId);
            return false;
        }
    }
}

/// <summary>Reads <c>data.events.status</c> from the v1 quota response of tenants-billing.</summary>
public static class TenantQuotaResponse
{
    public static bool IsEventQuotaExhausted(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object &&
        body.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty("events", out var events) && events.ValueKind == JsonValueKind.Object &&
        events.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.String &&
        string.Equals(status.GetString(), "HardLimit", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads the tenant status returned by tenants-billing (TB-09). The legacy route serializes the status as a number
/// ({"status": 1}); the v1 route wraps a string status in an envelope ({"data": {"status": "Active"}}).
/// </summary>
public static class TenantStatusResponse
{
    // TenantStatus.Active in tenants-billing.
    private const int ActiveStatusValue = 1;

    public static bool IsActive(JsonElement body)
    {
        if (body.ValueKind == JsonValueKind.Object && TryGetProperty(body, "data", out var data) &&
            data.ValueKind == JsonValueKind.Object)
            body = data;

        if (body.ValueKind != JsonValueKind.Object || !TryGetProperty(body, "status", out var status)) return false;

        return status.ValueKind switch
        {
            JsonValueKind.String => string.Equals(status.GetString(), "Active", StringComparison.OrdinalIgnoreCase),
            JsonValueKind.Number => status.TryGetInt32(out var value) && value == ActiveStatusValue,
            _ => false
        };
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            value = property.Value;
            return true;
        }

        value = default;
        return false;
    }
}
