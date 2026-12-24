namespace ChannelsService.Api.Security;

public static class ChannelsServicePolicies
{
    public const string Read = "ChannelsRead";
    public const string Write = "ChannelsWrite";
}

public static class ChannelsServiceRoles
{
    public const string Admin = "Channels.Admin";
    public const string Read = "Channels.Read";
    public const string Write = "Channels.Write";
}
