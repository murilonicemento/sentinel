namespace Geospatial.Infrastructure.Options;

public class ElasticsearchOptions
{
    public const string SectionName = "Elasticsearch";
    public string Url { get; set; } = string.Empty;
    /// <summary>
    /// Index of the recorded events. <c>geospatial-events-v2</c> is created by the service with the mapping of
    /// <c>GeospatialEventDocument</c> (geo_point, tenant as keyword); the old <c>geospatial-events</c> had a dynamic
    /// mapping, with no geo_point and no tenant, and is no longer read.
    /// </summary>
    public string DefaultIndex { get; set; } = "geospatial-events-v2";
}
