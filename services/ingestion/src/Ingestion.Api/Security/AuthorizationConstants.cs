namespace Ingestion.Api.Security;

public static class IngestionPolicies
{
    public const string Read = "IngestionRead";
    public const string Write = "IngestionWrite";
}

public static class IngestionRoles
{
    public const string Admin = "Ingestion.Admin";
    public const string Read = "Ingestion.Read";
    public const string Write = "Ingestion.Write";
}
