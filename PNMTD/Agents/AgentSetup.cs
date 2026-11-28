using PNMTD.Lib.Agent;

namespace PNMTD.Agents;

public static class AgentSetup
{
    /// <summary>
    /// Servers with an agent, Windows and Linux (docs/windows-sensor-plan.md §8.4; docs/linux-sensor-plan.md §9.4): the hub,
    /// the join, PNMTD's key, what agents report, diagnostics and scripts' results, retention, and the downloads with their
    /// limit and their fetcher (the HTTP client <c>AgentDownloads</c>).
    /// </summary>
    public static IServiceCollection AddAgents(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<AgentOptions>(configuration.GetSection(AgentOptions.Section));
        services.AddSingleton<AgentKeyStore>();
        services.AddSingleton<AgentHub>();
        services.AddSingleton<JoinGuard>();
        services.AddSingleton<AgentReportService>();
        services.AddSingleton<AgentChanges>();
        services.AddSingleton<AgentAccessService>();
        // docs/fix-run1-plan.md §5.2: the servers' condition, also the alarm store's writer for WINDOWS and LINUX.
        services.AddSingleton<ServerConditions>();
        services.AddSingleton<Alarms.ISensorConditionWriter>(sp => sp.GetRequiredService<ServerConditions>());
        services.AddSingleton<Alarms.SensorAlarmService>();
        services.AddSingleton<Diagnostics.DiagnosticsRunner>();
        services.AddSingleton<AgentScriptResults>();
        services.AddSingleton<SshKeyManager.SshKeyRemovals>();
        // Reboots and agent updates PNMT asks for (docs/fix-run1-plan.md §7.3, §8.3).
        services.AddSingleton<ServerReboots>();
        services.AddSingleton<AgentRemoteUpdates>();
        services.AddSingleton<AgentMaintenanceTask>();
        services.AddSingleton<AgentDownloads>();
        services.AddSingleton<AgentReleaseCatalog>();
        services.AddScoped<AgentVersionService>();
        services.AddSingleton<DownloadGuard>();
        services.AddHttpClient(nameof(AgentDownloads));
        return services;
    }

    /// <summary>The WebSocket's middleware, for its path only (§3.5): the keep-alive ping every 30 s.</summary>
    public static IApplicationBuilder UseAgentWebSockets(this IApplicationBuilder app) =>
        app.UseWhen(c => AgentPaths.IsWebSocket(c.Request.Path),
            b => b.UseWebSockets(new WebSocketOptions { KeepAliveInterval = AgentProtocol.KeepAlive }));

    /// <summary>
    /// The five anonymous agent endpoints (§9.1; docs/linux-sensor-plan.md §4.4): the join (GET and POST), the WebSocket, and the
    /// agents' files (the signed manifest and a file).
    /// </summary>
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(AgentProtocol.JoinPath, AgentJoinEndpoint.InfoAsync).AllowAnonymous().ExcludeFromDescription();
        app.MapPost(AgentProtocol.JoinPath, AgentJoinEndpoint.JoinAsync).AllowAnonymous().ExcludeFromDescription();
        app.MapGet(AgentProtocol.WebSocketPath, (HttpContext context, AgentHub hub) => hub.HandleAsync(context)).AllowAnonymous().ExcludeFromDescription();
        app.MapGet(AgentProtocol.DownloadPath, AgentDownloadEndpoint.ManifestAsync).AllowAnonymous().ExcludeFromDescription();
        // HEAD too (curl -I, tools that check a file before fetching it); Kestrel sends no body for it.
        app.MapMethods(AgentProtocol.DownloadPath + "/{asset}", [HttpMethods.Get, HttpMethods.Head], AgentDownloadEndpoint.AssetAsync)
            .AllowAnonymous().ExcludeFromDescription();
        return app;
    }
}
