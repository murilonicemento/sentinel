namespace Sentinel.Security.AspNetCore;

/// <summary>
/// Roles of the platform, not of a service (ADR-0022). Each service adds them to its own policies; only reads may accept
/// <see cref="Read"/>.
/// </summary>
public static class SentinelPlatformRoles
{
    /// <summary>Reads the data of every tenant and satisfies no write, export or admin policy.</summary>
    public const string Read = "Platform.Read";
}
