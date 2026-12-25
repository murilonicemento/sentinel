using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Sentinel.Security;

public static class ServiceTokenServiceCollectionExtensions
{
    public static IServiceCollection AddServiceTokens(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ServiceTokenOptions>()
            .Bind(configuration.GetSection(ServiceTokenOptions.SectionName))
            .Validate(options => Uri.TryCreate(options.TokenEndpoint, UriKind.Absolute, out _),
                "ServiceToken:TokenEndpoint must be an absolute URL.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ClientId), "ServiceToken:ClientId is required.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.ClientSecret),
                "ServiceToken:ClientSecret is required.")
            .Validate(options => options.TimeoutSeconds is >= 1 and <= 60,
                "ServiceToken:TimeoutSeconds must be between 1 and 60.")
            .ValidateOnStart();

        services.AddHttpClient(ServiceTokenProvider.HttpClientName)
            .ConfigureHttpClient((sp, client) => client.Timeout =
                TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<ServiceTokenOptions>>().Value.TimeoutSeconds));

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ServiceTokenProvider>();
        services.AddTransient<ServiceTokenHandler>();

        return services;
    }
}
