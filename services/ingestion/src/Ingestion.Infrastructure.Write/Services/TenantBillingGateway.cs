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
    public async Task<TenantLookup> FindTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _httpClient.GetAsync($"/api/v1/tenants-billing/tenants/{tenantId}", cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return TenantLookup.NotFound;
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Tenant {TenantId} could not be read from tenants-billing. Status: {StatusCode}",
                    tenantId, response.StatusCode);
                return TenantLookup.Unavailable;
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            return TenantStatusResponse.Read(body);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Failed to read tenant {TenantId} from tenants-billing.", tenantId);
            return TenantLookup.Unavailable;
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
/// Reads the tenant status from the v1 envelope of tenants-billing ({"data": {"status": "Active"}}). The numeric
/// status of the removed legacy route (TB-09) is no longer accepted.
/// </summary>
public static class TenantStatusResponse
{
    public static bool IsActive(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object &&
        TryGetProperty(body, "data", out var data) && data.ValueKind == JsonValueKind.Object &&
        TryGetProperty(data, "status", out var status) && status.ValueKind == JsonValueKind.String &&
        string.Equals(status.GetString(), "Active", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The tenant's name and status from the v1 envelope; a body without them is <see cref="TenantLookup.Unavailable"/>.
    /// </summary>
    public static TenantLookup Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object || !TryGetProperty(body, "data", out var data) ||
            data.ValueKind != JsonValueKind.Object ||
            !TryGetProperty(data, "name", out var name) || name.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(name.GetString()))
            return TenantLookup.Unavailable;

        return new TenantLookup(TenantLookupStatus.Found, name.GetString(), IsActive(body));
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
