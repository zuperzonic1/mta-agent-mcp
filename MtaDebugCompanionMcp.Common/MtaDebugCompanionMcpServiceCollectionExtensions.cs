using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MtaDebugCompanionMcp.Common.Clients;
using MtaDebugCompanionMcp.Common.Configuration;
using MtaDebugCompanionMcp.Common.Diagnostics;
using MtaDebugCompanionMcp.Common.Security;
using MtaDebugCompanionMcp.Common.Services;

namespace MtaDebugCompanionMcp.Common;

public static class MtaDebugCompanionMcpServiceCollectionExtensions
{
    /// <summary>
    /// Adds the Debug Companion HTTP client, security services, diagnostics and the
    /// services used by the MCP tools.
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
        services.AddSingleton<ScreenshotComparisonService>();
        services.AddTransient<LogWatcherService>();
        services.AddTransient<DiagnosticsService>();
        services.AddTransient<ResourceSafetyService>();
        services.AddTransient<AgentWorkflowService>();
        services.AddTransient<EventTraceService>();
        services.AddTransient<PerformanceStatsService>();
        services.AddTransient<StateSnapshotService>();

        services.AddSingleton<SecretRedactor>();
        services.AddSingleton<ToolPermissionPolicy>();
        services.AddSingleton<AuditLogger>();
        services.TryAddSingleton<IToolCallerAccessor, EnvironmentToolCallerAccessor>();
        services.TryAddSingleton(new McpRuntimeInfo(AppContext.BaseDirectory, "Production"));
        services.AddTransient<McpDiagnosticsService>();
        services.AddTransient<ConfigBootstrapper>();

        return services;
    }
}

