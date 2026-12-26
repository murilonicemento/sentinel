namespace Geospatial.Api.Security;

public static class GeospatialPolicies
{
    public const string Read = "GeospatialRead";
    public const string Write = "GeospatialWrite";

    /// <summary>
    /// The event searches, which only read and so also accept <c>Platform.Read</c> (ADR-0022). The operations keep
    /// <see cref="Read"/>: each call indexes a record.
    /// </summary>
    public const string SearchEvents = "GeospatialSearchEvents";
}

public static class GeospatialRoles
{
    public const string Admin = "Geospatial.Admin";
    public const string Read = "Geospatial.Read";
    public const string Write = "Geospatial.Write";
}
