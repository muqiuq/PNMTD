using PNMTD.Connectors;
using PNMTD.Mcp;
using PNMTD.Redmine;
using PNMTD.Zabbix;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.HttpOverrides;
using PNMTD.Ai;
using PNMTD.Api;
using PNMTD.Auth;
using PNMTD.Data;
using PNMTD.Helper;
using PNMTD.Hosting;
using PNMTD.Mikrotik;
using PNMTD.Notifications;
using PNMTD.SensorApi;
using PNMTD.Services.Domain;
using PNMTD.Tasks;
using PNMTD.Udp;
using PNMTD.WireGuard;
using PNMTD.Agents;
using PNMTD.OsUpdates;
using PNMTD.Files;

namespace PNMTD;

public partial class Program
{
    public static int Main(string[] args)
    {
        // `pnmtd <command> …` (docker compose exec pnmtd pnmtd …): the command line, no web host.
        if (args.Length > 0 && Cli.CommandLine.IsCommand(args[0]))
        {
            return Cli.CommandLine.Run(args);
        }

        // The database is migrated by DatabaseMigrationService, the first hosted service.
        RunApi(args, out var appTask);
        appTask.Wait();
        return 0;
    }

    public static WebApplication RunApi(string[] args, out Task appTask)
    {
        var builder = WebApplication.CreateBuilder(args);

        var configJsonPath = Path.Combine(GlobalConfiguration.LinuxBasePath, "config.json");
        if (!Global.IsDevelopment && RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && File.Exists(configJsonPath))
        {
            builder.Configuration.AddJsonFile(configJsonPath, true, true);
        }

        // PostgreSQL (§3.4): a context per request for controllers, the factory for background tasks.
        var connectionString = DatabaseSettings.ConnectionString(builder.Configuration);
        builder.Services.AddDbContextFactory<PnmtdDbContext>(o => PnmtdDbContext.Configure(o, connectionString));

        builder.Services.AddControllers();
        builder.Services.AddPnmtdApi();
        builder.Services.AddPnmtdAuth(builder.Configuration);
        builder.Services.AddDomainServices();
        // The v1 document only; written at build time to PNMTD.WebUI/src/api/openapi.json (§3.7).
        builder.Services.AddOpenApi("v1", o =>
        {
            // And the board app's two endpoints (docs/boards-plan.md §12.2), whose types it uses.
            o.ShouldInclude = d => d.RelativePath?.StartsWith("api/v1/", StringComparison.Ordinal) == true
                || d.RelativePath?.StartsWith("pnmt-board/api/", StringComparison.Ordinal) == true
                || d.RelativePath?.StartsWith("pnmt-road/api/", StringComparison.Ordinal) == true;
            // Query parameters in camelCase, as the JSON (?page=2&pageSize=50&hostId=…). Binding
            // ignores case, so this only names them in the document the UI's types come from.
            o.AddOperationTransformer((operation, _, _) =>
            {
                foreach (var parameter in operation.Parameters?.OfType<Microsoft.OpenApi.OpenApiParameter>() ?? [])
                {
                    if (parameter.In == Microsoft.OpenApi.ParameterLocation.Query && parameter.Name is { Length: > 0 } name)
                    {
                        parameter.Name = System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(name);
                    }
                }
                return Task.CompletedTask;
            });
            // An enum's shared schema is made from its first use: when that is a nullable property, null joined the enum, and with it
            // every use of the type in the UI's generated types. A property's own oneOf says whether it may be null; the enum never does.
            o.AddSchemaTransformer((schema, context, _) =>
            {
                var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
                if (type.IsEnum && schema.Enum is { Count: > 0 } values)
                {
                    foreach (var value in values.Where(v => v is null || v.GetValueKind() == System.Text.Json.JsonValueKind.Null).ToList())
                    {
                        values.Remove(value);
                    }
                    if (schema.Type is { } t && t.HasFlag(Microsoft.OpenApi.JsonSchemaType.Null))
                    {
                        schema.Type = t & ~Microsoft.OpenApi.JsonSchemaType.Null;
                    }
                }
                return Task.CompletedTask;
            });
            // A file upload (the firmware) is multipart/form-data, which the document does not infer
            // without the Consumes constraint that ApiSetup turns off.
            o.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.ParameterDescriptions.Any(p => p.Type == typeof(IFormFile))
                    && operation.RequestBody is Microsoft.OpenApi.OpenApiRequestBody { Content: { } content }
                    && content.Remove("application/x-www-form-urlencoded", out var media))
                {
                    content["multipart/form-data"] = media;
                }
                return Task.CompletedTask;
            });
        });
        builder.Services.AddHttpClient();
        // The two outbound logs (docs/redmine-queue-outbound-plan.md §6), before the notifications and Redmine that record into them.
        PNMTD.Outbound.OutboundSetup.AddOutbound(builder.Services, builder.Configuration);
        builder.Services.AddNotifications();
        // PNMT's own conditions as sensors, and the uplink (docs/ai-operations-plan.md §4, §7).
        builder.Services.AddSingleton<PNMTD.Services.Events.SystemSensors>();
        builder.Services.AddHttpClient(PNMTD.UplinkCheck.UplinkMonitor.HttpClientName);
        builder.Services.AddSingleton<PNMTD.UplinkCheck.UplinkMonitor>();
        builder.Services.AddAi(builder.Configuration);
        builder.Services.AddUdpNodes(builder.Configuration);
        builder.Services.AddMikrotik(builder.Configuration);
        // The network map (docs/network-map-plan.md §9.3): the scan, the analysis, the schedule.
        PNMTD.Network.NetworkMapSetup.AddNetworkMap(builder.Services, builder.Configuration);
        builder.Services.AddWireGuard(builder.Configuration);
        builder.Services.AddAgents(builder.Configuration);
        // OS updates on Linux servers (docs/linux-os-updates-plan.md): runs, logs, the high-risk check.
        builder.Services.AddOsUpdates(builder.Configuration);
        // Rollouts: many servers updated in waves (docs/fix-run1-plan.md §8.4).
        PNMTD.Rollouts.RolloutSetup.AddRollouts(builder.Services);
        builder.Services.AddFiles(builder.Configuration);
        builder.Services.AddAudit(builder.Configuration);
        builder.Services.AddRedmine(builder.Configuration);
        builder.Services.AddZabbix(builder.Configuration);
        // SSL certificate sensors (docs/ssl-certificate-plan.md §5).
        PNMTD.Certificates.CertificateSetup.AddCertificates(builder.Services, builder.Configuration);
        // Advanced sensors: an app's JSON report, judged by rules (docs/advanced-sensor-plan.md §7).
        PNMTD.Advanced.AdvancedSetup.AddAdvanced(builder.Services, builder.Configuration);
        // Cookie, the assistant (docs/cookie-plan.md §19).
        PNMTD.Cookie.CookieSetup.AddCookie(builder.Services, builder.Configuration);
        PNMTD.Availability.AvailabilitySetup.AddAvailability(builder.Services);
        // Responsibilities (docs/responsibilities-plan.md): who owns what; information only.
        PNMTD.Responsibilities.ResponsibilitiesSetup.AddResponsibilities(builder.Services);
        // Checklists (docs/checklists-plan.md): checklists and their runs.
        PNMTD.Checklists.ChecklistsSetup.AddChecklists(builder.Services);
        // The MCP server (docs/mcp-plan.md §5), mapped only with Mcp__Enabled=true.
        PNMTD.Mcp.McpSetup.AddPnmtdMcp(builder.Services, builder.Configuration);
        // 3rd Party Connectors (docs/connectors-plan.md): /connector/v1, the worker, the admin API.
        PNMTD.Connectors.ConnectorSetup.AddConnectors(builder.Services, builder.Configuration);
        // Boards (docs/boards-plan.md): monitoring dashboards for a wall, at /pnmt-board/<token>.
        PNMTD.Boards.BoardsSetup.AddBoards(builder.Services, builder.Configuration);
        // The roadboard (docs/roadboard-plan.md): PNMT on the phone, at /pnmt-road/, by a connected device.
        PNMTD.Roadboard.RoadboardSetup.AddRoadboard(builder.Services, builder.Configuration);
        // Licences & services (docs/licences-plan.md): off unless Licenses__Enabled=true (§13).
        PNMTD.Licenses.LicenseSetup.AddLicenses(builder.Services, builder.Configuration);
        // Checklists' calendar, item history and tools (docs/checklists-plan.md §8.2, §9).
        PNMTD.Checklists.ChecklistInsightsSetup.AddChecklistInsights(builder.Services);
        // Checklists' assignments, scheduler, reminders and sensors (docs/checklists-plan.md §6, §7).
        PNMTD.Checklists.ChecklistScheduleSetup.AddChecklistSchedule(builder.Services);
        // Logic (docs/logic-plan.md): when → only if → then, on the events the notification task handed over.
        PNMTD.Logics.LogicsSetup.AddLogics(builder.Services, builder.Configuration);
        // Git repositories (docs/git-repositories-plan.md §4): the git service's client, the API's services, the fetch task, the sensor.
        PNMTD.Repositories.RepositorySetup.AddRepositories(builder.Services, builder.Configuration);

        // The build writes the OpenAPI document by starting the host without a database (GetDocument.Insider).
        var documentBuild = Assembly.GetEntryAssembly()?.GetName().Name == "GetDocument.Insider";

        // First: the others start on a migrated database.
        if (!documentBuild)
        {
            builder.Services.AddHostedService<DatabaseMigrationService>();
        }

        // BackgroundTasks:Enabled=false: none of the monitoring tasks (the integration tests).
        if (!documentBuild && builder.Configuration.GetValue("BackgroundTasks:Enabled", true))
        {
            builder.Services.AddHostedService<PNMTD.Services.Events.SystemSensorStartup>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Ai.AiWorker>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Decisions.DecisionMaintenanceTask>());
            builder.Services.AddHostedService<NotificationTask>();
            builder.Services.AddHostedService<HeartbeatCheckTask>();
            builder.Services.AddHostedService<PingCheckTask>();
            builder.Services.AddHostedService<MailInboxCheckTask>();
            builder.Services.AddHostedService<MailProcessTask>();
            builder.Services.AddHostedService<TimespanConditionsCheckTask>();
            builder.Services.AddHostedService<UplinkCheckTask>();
            builder.Services.AddHostedService<DnsCheckTask>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<UdpMaintenanceTask>());
            // MikroTik routers (docs/mikrotik-plan.md §5.2, §5.4, §6.3); Mikrotik:Enabled=false pauses the poller and the version check.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<RouterPoller>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<VersionCatalog>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<AdvisoryFeed>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<BackupRetentionTask>());
            // The network map's schedule and retention (docs/network-map-plan.md §7.3).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Network.NetworkScanSchedule>());
            // Servers with an agent (docs/windows-sensor-plan.md §8.4): expired tokens and retention.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentMaintenanceTask>());
            // OS updates (docs/linux-os-updates-plan.md §5.3, §6): upkeep, the advisory sources and the high-risk check.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.OsUpdates.OsUpdatesMaintenance>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.OsUpdates.OsAdvisoryFetcher>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.OsUpdates.OsAdvisoryEvaluator>());
            // Uploaded files (docs/locations-knowledge-plan.md §5.5): the daily cleanup, and the check on the File storage sensor.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<FileCleanupTask>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<FileCheckTask>());
            // The audit log's retention (docs/audit-redmine-zabbix-plan.md §3.8).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Audit.AuditRetentionTask>());
            // The Redmine worker's scheduler (docs/redmine-queue-outbound-plan.md §3.1, §4.3): refreshes and the linked copy. Its jobs
            // run without it too (the tests).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Redmine.RedmineWorker>());
            // Zabbix's open problems and its hosts' mirror (docs/audit-redmine-zabbix-plan.md §7.3).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Zabbix.ZabbixPoller>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Zabbix.ZabbixHostSync>());
            // The SSL certificate sensors' checks and evaluations (docs/ssl-certificate-plan.md §5.2).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Certificates.CertificateChecker>());
            // The advanced sensors' evaluator on its timer (docs/advanced-sensor-plan.md §7.3); nudges wake it in any case.
            builder.Services.AddHostedService<PNMTD.Advanced.AdvancedEvaluatorTask>();
            // Cookie's case book (docs/cookie-plan.md §19.3), with Cookie:Enabled=true.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Cookie.CaseBookTask>());
            // The MCP tokens' expiry (docs/mcp-plan.md §4.3).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Mcp.McpTokenExpiryTask>());
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Cookie.CookieLoop>());
            // The lounge (docs/lounge-plan.md §3.3): Cookie and Seraph off duty, started and stopped on its own.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Cookie.Lounge.LoungeLoop>());
            // Cookie's lessons and Seraph's drift report, once a day while Cookie runs (docs/cookie-plan.md §21.1).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Cookie.CookieDailyTask>());
            // The access watch (docs/cookie-access-plan.md §6.5): PNMT's sign-ins, code's notice, the waiting notices, with Cookie:Enabled=true.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Cookie.Access.AccessWatchTask>());
            // The away watch (docs/cookie-redmine-tab-plan.md §6.7): comments nobody judged, the notices that are due, with Cookie:Enabled=true.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Cookie.Away.AwayWatchTask>());
            // The availability plan stays filled for the next 365 days (docs/cookie-plan.md §8.2).
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Availability.AvailabilityFillTask>());
            // The connectors' worker on its timer (docs/connectors-plan.md §9.1); nudges wake it in any case.
            builder.Services.AddHostedService<PNMTD.Connectors.ConnectorWorkerTask>();
            // docs/licences-plan.md §5.5: every minute, only while Licenses__Enabled is on.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Licenses.LicenseEvaluatorTask>());
            // docs/checklists-plan.md §6.3: the checklists' round, every minute.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Checklists.ChecklistSchedulerTask>());
            // docs/logic-plan.md §7.1: the logic task, every Logic:IntervalSeconds and on a nudge.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Logics.LogicTask>());
            // docs/git-repositories-plan.md §5.6: the fetch task, every minute, only while the git service is configured.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Repositories.RepositoryFetchTask>());
            // docs/roadboard-plan.md §5.5: unused devices and old links, every 6 hours.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Roadboard.RoadboardCleanupTask>());
        }

        // UDP nodes (docs/udp-iot-plan.md §4.4): on unless Udp:Enabled=false, not tied to the
        // monitoring tasks, so the integration tests can run it on a port of their own. The same for
        // MikroTik jobs (docs/mikrotik-plan.md §9.3): an update an Admin started runs in any case.
        if (!documentBuild)
        {
            // The outbound logs' writer (docs/redmine-queue-outbound-plan.md §6.4): what is sent is recorded in any case.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Outbound.OutboundLogWriter>());
            builder.Services.AddHostedService<UdpListener>();
            builder.Services.AddHostedService(sp => sp.GetRequiredService<JobRunner>());
            // The network scan's worker (docs/network-map-plan.md §7.2): a scan someone started runs in any case.
            builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Network.NetworkScanner>());
            // The rollouts' worker (docs/fix-run1-plan.md §8.4.2): Rollouts:Worker, as the background tasks by default (the tests run its rounds).
            if (PNMTD.Rollouts.RolloutSetup.WorkerOn(builder.Configuration))
            {
                builder.Services.AddHostedService(sp => sp.GetRequiredService<PNMTD.Rollouts.RolloutWorker>());
            }
        }

        // Proxy: docker, addresses and networks, comma-separated (docs/connectors-plan.md §6.4). Parsed here, so a bad
        // entry stops the start instead of trusting nothing.
        if (!string.IsNullOrWhiteSpace(builder.Configuration["Proxy"]))
        {
            var proxy = builder.Configuration["Proxy"]!;
            PNMTD.Hosting.ProxySetting.Parse(proxy);
            builder.Services.Configure<ForwardedHeadersOptions>(options => PNMTD.Hosting.ProxySetting.Configure(options, proxy));
        }

        if (!string.IsNullOrWhiteSpace(builder.Configuration["Identity"]))
        {
            ServerInfo.Identity = builder.Configuration["Identity"]!;
        }

        // Console only: in a container that is `docker compose logs`, rotated by the log driver.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole();
        builder.Logging.AddDebug();

        var app = builder.Build();

        Global.App = app;

        // The order matters (§3.5). First the client's real address and scheme. There is no HTTPS
        // redirect anywhere: TLS ends at the reverse proxy, and sensor URLs must never be redirected.
        app.UseForwardedHeaders();
        app.UseAgentWebSockets();          // /agent/v1/ws only (docs/windows-sensor-plan.md §3.5)
        app.UseSecurityHeaders();          // /pnmt-admin and /api only
        PNMTD.Advanced.AdvancedSetup.UseReportDecompression(app); // /report only (docs/advanced-sensor-plan.md §4.2)
        app.UseApiErrors();                // ProblemDetails, on /api only
        app.UseWebUiFiles();               // /pnmt-admin/** files, anonymous
        app.UseBoardFiles();               // /pnmt-board/** files, anonymous (docs/boards-plan.md §4.2)
        app.UseRoadboardFiles();           // /pnmt-road/** files, anonymous (docs/roadboard-plan.md §4.2)
        app.UseRouting();
        app.UsePlainNotFound();            // no endpoint: empty 404; routing's 405: empty, with Allow
        PNMTD.Licenses.LicenseSetup.UseLicensesSwitch(app); // Licenses__Enabled off: its endpoints answer 404 licenses_disabled (docs/licences-plan.md §13.2)
        PNMTD.Repositories.RepositorySetup.UseRepositoriesSwitch(app); // no git service: its endpoints answer 404 repositories_disabled (docs/git-repositories-plan.md §4.5)
        app.UseRateLimiter();              // the login endpoints only
        // The sensor API is anonymous and must not see the session cookie (a sliding renewal would
        // add a Set-Cookie header v0.12 never sent).
        // Nor do the agents' paths, which authenticate by token or key (docs/windows-sensor-plan.md §9.1), nor the
        // advanced sensors' reports, which authenticate by the write token (docs/advanced-sensor-plan.md §4.1).
        // /mcp neither (docs/mcp-plan.md §5.2): a browser's cookie never authenticates an MCP call; its policy runs the token
        // scheme itself.
        app.UseMcpOriginCheck();
        // Nor the connectors' calls (docs/connectors-plan.md §4.1), which authenticate by their caller's key.
        app.UseWhen(c => !SensorPaths.IsSensorPath(c.Request.Path) && !PNMTD.Agents.AgentPaths.IsAgentPath(c.Request.Path)
            && !PNMTD.Advanced.ReportPaths.IsReportPath(c.Request.Path) && !PNMTD.Mcp.McpSetup.IsMcpPath(c.Request.Path)
            && !PNMTD.Connectors.ConnectorPaths.IsConnectorPath(c.Request.Path)
            // Nor the roadboard (docs/roadboard-plan.md §4.2): a device authenticates by its own cookie; a session never counts there,
            // and a phone's polls never renew one.
            && !PNMTD.Roadboard.RoadboardPaths.IsRoadboardPath(c.Request.Path), b => b.UseAuthentication());
        app.UseAuthorization();            // deny by default (§3.6)
        app.UseSessionGates();   // a temporary password must be changed first

        // The container's health check: 200 while the database answers, 503 when it does not.
        // Nothing else, so it may be reachable from anywhere.
        app.MapGet("/healthz", async (PnmtdDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct)
                ? Results.Text("ok")
                : Results.Text("unavailable", statusCode: StatusCodes.Status503ServiceUnavailable))
            .AllowAnonymous()
            .ExcludeFromDescription();

        app.MapControllers();              // /api/v1/**, /event/**, /read/**
        app.MapAgentEndpoints();           // /agent/v1/join, /agent/v1/ws
        PNMTD.Advanced.AdvancedSetup.MapReportEndpoints(app); // /report, /report/{token}
        app.MapPnmtdMcp();                 // /mcp, with Mcp__Enabled=true (docs/mcp-plan.md §5)
        app.MapConnectorEndpoints();       // /connector/v1 (docs/connectors-plan.md §4.1)
        PNMTD.Boards.BoardEndpoints.MapBoardEndpoints(app); // /pnmt-board/api, by a board's token (docs/boards-plan.md §12.2)
        app.MapBoardApp();                 // the board app's shell and its deep links
        PNMTD.Roadboard.RoadboardEndpoints.MapRoadboardEndpoints(app); // /pnmt-road/api, by a device's cookie (docs/roadboard-plan.md §14.2)
        app.MapRoadboardApp();             // the roadboard's shell and its deep links
        PNMTD.Connectors.ConnectorSetup.StartConnectorWorker(app.Services);
        app.MapWebUi();                    // SPA deep links, /api 404s

        appTask = app.RunAsync();

        return app;
    }
}
