using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AlertOrchestrator.Application.Metering;

namespace AlertOrchestrator.Infrastructure.Metering;

public static class ApiRequestMeteringExtensions
{
    /// <summary>Counts API requests per tenant and publishes them to <paramref name="topic"/> (ADR-0016).</summary>
    public static IServiceCollection AddApiRequestMetering(this IServiceCollection services, string bootstrapServers,
        string topic, TimeSpan interval)
    {
        services.AddSingleton<IApiRequestUsageSink>(_ => new KafkaApiRequestUsageSink(bootstrapServers, topic));
        services.AddSingleton(sp => new ApiRequestMeter(sp.GetRequiredService<IApiRequestUsageSink>(), interval,
            sp.GetRequiredService<ILogger<ApiRequestMeter>>()));
        services.AddSingleton<IApiRequestMeter>(sp => sp.GetRequiredService<ApiRequestMeter>());
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<ApiRequestMeter>());
        return services;
    }
}
