using Microsoft.Extensions.DependencyInjection;
using MtaDebugCompanionMcp.Common.Clients;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common;

public static class MtaDebugCompanionMcpServiceCollectionExtensions
{
    /// <summary>
    /// Adds the Debug Companion HTTP client and the services used by the MCP tools.
    /// </summary>
    public static IServiceCollection AddMtaDebugCompanionMcpServices(
        this IServiceCollection services,
        MtaDebugCompanionOptions options)
    {
        services.AddSingleton(options);

        services.AddHttpClient<MtaServerDebugClient>(client =>
        {
            client.BaseAddress = new Uri(options.ServerHost, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 1, 300));
            client.DefaultRequestHeaders.TryAddWithoutValidation("api-key", options.ApiKey);
        });

        services.AddTransient<MtaDebugService>();
        services.AddTransient<MtaClientDebugService>();
        services.AddSingleton<ServerLogReader>();
        services.AddSingleton<ScreenshotService>();
        services.AddTransient<LogWatcherService>();
        services.AddTransient<DiagnosticsService>();
        services.AddTransient<RoundTelemetryService>();
        services.AddTransient<ResourceSafetyService>();

        return services;
    }
}
