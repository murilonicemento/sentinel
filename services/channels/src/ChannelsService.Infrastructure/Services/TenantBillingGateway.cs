using ChannelsService.Application.Interfaces.Services;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ChannelsService.Infrastructure.Services;

/// <summary>
/// HTTP client implementation for validating tenant billing status with the Tenants Billing service.
/// </summary>
public class TenantBillingGateway : ITenantBillingGateway
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<TenantBillingGateway> _logger;

    public TenantBillingGateway(HttpClient httpClient, ILogger<TenantBillingGateway> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <summary>
    /// Validates if a tenant is active and authorized by calling the Tenants Billing service.
    /// </summary>
    public async Task<bool> ValidateTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            _logger.LogWarning("ValidateTenantAsync called with empty tenantId");
            return false;
        }

        try
        {
            var response = await _httpClient.GetAsync($"/api/v1/tenants-billing/tenants/{tenantId}", cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Tenant {TenantId} validation failed with status {StatusCode}", tenantId,
                    response.StatusCode);
                return false;
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            var isActive = TenantStatusResponse.IsActive(body);
            if (!isActive)
                _logger.LogWarning("Tenant {TenantId} is not active", tenantId);

            return isActive;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating tenant {TenantId}", tenantId);
            return false;
        }
    }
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
