namespace Reporting.Infrastructure.Persistence;

internal static class PostgresTime
{
    /// <summary>
    /// Npgsql writes <c>timestamptz</c> only from UTC values. Event timestamps are UTC instants (api-design.md), so an
    /// unspecified kind is taken as UTC instead of being shifted from the server's local time zone.
    /// </summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
