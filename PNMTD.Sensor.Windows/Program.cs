using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PNMTD.Lib.Agent;
using PNMTD.Sensor.Windows.Collectors;
using PNMTD.Sensor.Windows.Join;
using PNMTD.Sensor.Windows.Platform;
using PNMTD.Sensor.Windows.Service;
using PNMTD.Sensor.Windows.State;
using PNMTD.Sensor.Core.Reboot;
using PNMTD.Sensor.Core.Rights;
using PNMTD.Sensor.Core.Update;

namespace PNMTD.Sensor.Windows;

/// <summary>
/// One executable, three modes (docs/windows-sensor-plan.md §3.1): the window (a double-click, elevated), the service
/// (<c>pnmt-sensor.exe service</c>, started by Windows) and the command line (<c>join</c>, <c>status</c>, <c>uninstall</c>,
/// <c>collect</c>) for unattended installs.
/// </summary>
internal static partial class Program
{
    private const string Usage = """
        pnmt-sensor.exe                       the window: join, the service's status, uninstall
        pnmt-sensor.exe join --url <PNMT URL> --token <xxxx-xxxx> [--name <name>] [--allow-http] [--quiet]
                                              joins, installs and starts the service; exit 0 when connected.
                                              An http:// URL needs --allow-http: unencrypted, compare PNMT's key
        pnmt-sensor.exe status                the service and the connection, as status.json says
        pnmt-sensor.exe uninstall [--delete-logs]
                                              stops and deletes the service, the key and the data; PNMT keeps the server
        pnmt-sensor.exe update [<file>] [--force]
                                              from the installed program: the version Windows agents get, from PNMT,
                                              checked against its signed manifest; from another executable: that one;
                                              or a file. Stops the service, keeps the program as pnmt-sensor.previous.exe,
                                              replaces it and starts it; back to the previous one if it doesn't run.
                                              The identity, the key and the configuration stay. Exit 0 when there is
                                              nothing newer (for a scheduled task of your own)
        pnmt-sensor.exe update --check        whether PNMT offers a newer version: exit 10 if so, 0 if not
        pnmt-sensor.exe update --rollback     puts the previous program back (and keeps this one as the previous one)
        pnmt-sensor.exe config                what this server allows PNMT: reboots and updates (the window's Remote tab)
        pnmt-sensor.exe config reboot on|off|anytime
        pnmt-sensor.exe config reboot at 04:00[,22:30] [--days sat,sun]
                                              whether PNMT may reboot this computer, and when: a reboot PNMT asks for
                                              waits for the next of these local times (every day without --days)
        pnmt-sensor.exe config remote-update on|off
                                              whether PNMT may update this agent: signed with PNMT's key from the join,
                                              rolled back if it doesn't run within 30 s. The service applies both at once
        pnmt-sensor.exe reboot [status|cancel]
                                              the reboot PNMT asked for and when it happens; cancel takes it back
        pnmt-sensor.exe collect               collects every section once and prints them as JSON (for support)
        pnmt-sensor.exe version
        """;

    [STAThread]
    private static int Main(string[] args)
    {
        // The shared core's files are where this agent always kept them (docs/linux-sensor-plan.md §3.2).
        AgentFiles.Use(AgentInfo.Layout);
        if (args.Length == 0)
        {
            return Ui.WindowApp.Run();
        }
        if (args[0] == "service")
        {
            return RunService();
        }
        // A WinExe has no console. Started from one, it writes to it; started with its output read (an update reads the new
        // executable's update-install, docs/agent-update-plan.md §6.3), it writes to that pipe or file instead.
        if (!OutputRedirected())
        {
            AttachConsole(-1);
        }
        try
        {
            return args[0] switch
            {
                "join" => Join(args[1..]),
                "status" => Status(),
                "uninstall" => Uninstall(args[1..]),
                "collect" => Collect(),
                "config" => ConfigCommand(args[1..]),
                "reboot" => RebootCommand(args[1..]),
                "update" => Update(args[1..]),
                "update-install" when args is [_, "--from", var from] => Updater.InstallSelf(from, Steps(quiet: false)),
                "version" or "--version" => Print($"PNMT Sensor {AgentInfo.Version} ({AgentInfo.Architecture})", 0),
                _ => Print(Usage, args[0] is "help" or "--help" or "-h" or "/?" ? 0 : 2),
            };
        }
        catch (AgentJoinException e)
        {
            return Print($"Refused: {e.Message}", 1);
        }
        catch (Exception e)
        {
            return Print($"Failed: {e.Message}", 1);
        }
    }

    // --- the service ----------------------------------------------------------------------------------------

    private static int RunService()
    {
        Directory.CreateDirectory(AgentInfo.LogFolder);
        var logs = new DailyFileLoggerProvider(AgentInfo.LogFolder, "pnmt-sensor");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crashed(logs, e.ExceptionObject as Exception);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [], ContentRootPath = AppContext.BaseDirectory });
        builder.Services.AddWindowsService(o => o.ServiceName = AgentInfo.ServiceName);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
        builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);
        builder.Logging.AddProvider(logs);
        AddAgent(builder.Services, logs);
        builder.Services.AddHostedService(sp => sp.GetRequiredService<AgentService>());
        using var host = builder.Build();
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            host.Services.GetRequiredService<ProblemReporter>().Report("agent", "background task", e.Exception);
            e.SetObserved();
        };
        WriteEventLog($"PNMT Sensor {AgentInfo.Version} started.", EventLogEntryType.Information);
        host.Run();
        WriteEventLog("PNMT Sensor stopped.", EventLogEntryType.Information);
        return 0;
    }

    /// <summary>The agent's parts, for the service and for <c>collect</c>.</summary>
    internal static void AddAgent(IServiceCollection services, DailyFileLoggerProvider logs)
    {
        services.AddSingleton<IAgentPlatform>(WindowsPlatform.Instance);
        services.AddSingleton(logs);
        Collectors.Wmi.Logger = logs.CreateLogger("Collectors.Wmi");
        Isolated.Logger = logs.CreateLogger("Resilience.Isolated");
        services.AddSingleton<ProblemReporter>();
        services.AddSingleton<Collector, SystemCollector>();
        services.AddSingleton<Collector, HardwareCollector>();
        services.AddSingleton<Collector, NetworkCollector>();
        services.AddSingleton<Collector, ServicesCollector>();
        services.AddSingleton<Collector, RemoteAccessCollector>();
        services.AddSingleton<Collector, AccessCollector>();
        services.AddSingleton<Collector, EventLogCollector>();
        services.AddSingleton<Collector, Scripts.RegisteredScriptsCollector>();
        services.AddSingleton<Collector, WmiCollector>();
        // Logins and connections (§4.7): a stream of its own, and the source of the access section's numbers.
        services.AddSingleton<Access.LoginStream>();
        services.AddSingleton<IAgentFeature>(sp => sp.GetRequiredService<Access.LoginStream>());
        // Diagnostics (§5.3): the agent's own schedule, and Run now.
        services.AddSingleton<IAgentFeature, DiagnosticsFeature>();
        // PowerShell scripts (§7): parsing always, running only where the window allowed it.
        services.AddSingleton<IAgentFeature, Scripts.ScriptsFeature>();
        // Reboots and updates PNMT asks for (docs/fix-run1-plan.md §7, §8): reboot.v1 and update.remote.v1, as the window's Remote tab
        // allows them (remote-policy.json, watched: a change reconnects with a new hello, the service doesn't restart).
        services.AddSingleton(sp => new WindowsRights(sp.GetRequiredService<ProblemReporter>(), sp.GetRequiredService<ILogger<WindowsRights>>()));
        services.AddSingleton<IAgentRightsSource>(sp => sp.GetRequiredService<WindowsRights>());
        services.AddSingleton<IAgentFeature>(sp => sp.GetRequiredService<WindowsRights>());
        services.AddSingleton<IRebooter, WindowsRebooter>();
        services.AddSingleton<IUpdateLauncher, TaskUpdateLauncher>();
        services.AddSingleton<IAgentFeature, RebootFeature>();
        services.AddSingleton<IAgentFeature, RemoteUpdateFeature>();
        services.AddSingleton<SectionScheduler>();
        services.AddSingleton<IHeartbeatSampler, HeartbeatSampler>();
        services.AddSingleton<AgentService>();
    }

    /// <summary>Rule 5 (§3.8): logged as fatal, the log flushed, a marker for the next start, and exit; Windows starts it again.</summary>
    private static void Crashed(DailyFileLoggerProvider logs, Exception? exception)
    {
        try
        {
            logs.CreateLogger("agent").LogCritical(exception, "Crashed: {Message}", exception?.Message);
            Directory.CreateDirectory(AgentInfo.StateFolder);
            File.WriteAllText(AgentInfo.CrashMarkerFile, $"{exception?.GetType().Name}: {exception?.Message}");
            WriteEventLog($"PNMT Sensor crashed: {exception}", EventLogEntryType.Error);
            logs.Dispose();
        }
        finally
        {
            Environment.Exit(1);
        }
    }

    internal static void WriteEventLog(string message, EventLogEntryType type)
    {
        try
        {
            EventLog.WriteEntry(AgentInfo.EventSource, message, type);
        }
        catch (Exception)
        {
        }
    }

    // --- the command line -------------------------------------------------------------------------------------

    private static int Join(string[] args)
    {
        string? url = null, token = null, name = null;
        var quiet = false;
        var allowHttp = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--url" when i + 1 < args.Length:
                    url = args[++i];
                    break;
                case "--token" when i + 1 < args.Length:
                    token = args[++i];
                    break;
                case "--name" when i + 1 < args.Length:
                    name = args[++i];
                    break;
                case "--quiet":
                    quiet = true;
                    break;
                case "--allow-http":
                    allowHttp = true;
                    break;
                default:
                    return Print(Usage, 2);
            }
        }
        if (url is null || token is null)
        {
            return Print(Usage, 2);
        }
        var steps = new Progress<string>(s =>
        {
            if (!quiet)
            {
                Console.WriteLine($"… {s}");
            }
        });
        Task<bool> ConfirmHttp(Uri address, string fingerprint)
        {
            if (!allowHttp)
            {
                throw new AgentJoinException("https_required",
                    $"{address} is plain http://, not encrypted. Add --allow-http to join anyway; PNMT's key, as this URL answers, is {fingerprint}: compare it with PNMT's Add server dialog.");
            }
            Console.WriteLine($"Plain http://, confirmed with --allow-http. PNMT's key, as this URL answers: {fingerprint}");
            return Task.FromResult(true);
        }
        var result = Joiner.JoinAsync(WindowsPlatform.Instance, url, token, name, steps, ConfirmHttp, CancellationToken.None).GetAwaiter().GetResult();
        if (!quiet)
        {
            Console.WriteLine($"Joined as {result.Grant.HostName} / {result.Grant.SensorName}.");
            Console.WriteLine($"This server's key: {result.AgentFingerprint}");
            Console.WriteLine($"PNMT's key:        {result.PnmtdFingerprint}");
        }
        WriteEventLog($"Joined PNMT as {result.Grant.HostName} / {result.Grant.SensorName} (key {result.AgentFingerprint}).", EventLogEntryType.Information);
        return result.Connected ? 0 : Print("Installed, but not connected within 60 s: see the log.", 3);
    }

    private static int Status()
    {
        var config = AgentFiles.ReadConfig();
        var status = AgentFiles.ReadStatus();
        Console.WriteLine($"PNMT Sensor {AgentInfo.Version}");
        Console.WriteLine($"Service:    {ServiceControl.Status()?.ToString() ?? "not installed"}");
        if (config is null)
        {
            Console.WriteLine("Not joined.");
            return 1;
        }
        Console.WriteLine($"Server:     {config.HostName} / {config.SensorName} at {config.Url}");
        Console.WriteLine($"Agent:      {config.AgentId}, key {config.AgentKeyFingerprint}");
        Console.WriteLine($"PNMT's key: {config.PnmtdFingerprint}");
        if (status is not null)
        {
            Console.WriteLine($"Connection: {(status.Connected ? $"connected since {status.ConnectedSince:u}" : status.State)}; last heartbeat {status.LastHeartbeatAt:u}");
            foreach (var p in status.Problems.Take(5))
            {
                Console.WriteLine($"Problem:    {p.Component}, {p.Operation}: {p.Message} ({p.Count}×)");
            }
        }
        // docs/fix-run1-plan.md §9.2: the reboot PNMT asked for, and whether PNMT may update this agent.
        var rights = RemotePolicy.Read(RemotePolicy.PathIn(AgentInfo.StateFolder));
        Console.WriteLine($"Reboot:     {PendingLine(new RebootStore(AgentInfo.StateFolder).Read()) ?? "none pending"} (PNMT: {RebootLine(rights.Reboot)})");
        Console.WriteLine($"Updates:    {UpdateLine(rights.RemoteUpdate)}");
        return status?.Connected == true ? 0 : 1;
    }

    // --- what this server allows PNMT (docs/fix-run1-plan.md §9.2) --------------------------------------------------------

    private static string RebootLine(RebootRights reboot) =>
        !reboot.Allowed ? "off (the window's Remote tab, or pnmt-sensor.exe config reboot on, allows them)"
        : reboot.Anytime ? "allowed at any time, with a minute's notice"
        : reboot.Next(DateTimeOffset.Now, TimeZoneInfo.Local) is { } next
            ? $"allowed {LocalSchedule.Describe(reboot.At, reboot.Days)} (local time, {TimeZoneInfo.Local.Id}; next {next.LocalDateTime:yyyy-MM-dd HH:mm})"
            : "allowed, but at no time (pnmt-sensor.exe config reboot at 04:00 sets one)";

    private static string UpdateLine(RemoteUpdateRights update) => update.Allowed
        ? "PNMT may update this agent; update and the window's Update work too"
        : "only here, with update or the window's Update (pnmt-sensor.exe config remote-update on lets PNMT start it)";

    private static string? PendingLine(PendingReboot? pending) => pending is null ? null
        : $"at {pending.At.LocalDateTime:yyyy-MM-dd HH:mm}, asked for in PNMT by {pending.By} on {pending.RequestedAt.LocalDateTime:yyyy-MM-dd HH:mm}"
          + (pending.Reason is { } reason ? $" ({reason})" : "") + (pending.StartedAt is not null ? "; shutdown is counting down" : "");

    /// <summary>
    /// <c>config</c> (docs/fix-run1-plan.md §9.2): what remote-policy.json allows, and its verbs, which write it as the window's Remote tab
    /// does. The service notices the file and reconnects, so PNMT learns it at once; it doesn't restart.
    /// </summary>
    private static int ConfigCommand(string[] args)
    {
        var path = RemotePolicy.PathIn(AgentInfo.StateFolder);
        var policy = RemotePolicy.Load(path);
        switch (args)
        {
            case []:
                var current = RemotePolicy.Read(path);
                Console.WriteLine($"{path}{(current.Source == AgentRights.FromDefaults ? ": not there, the defaults apply" : "")}");
                if (current.Problem is { } problem)
                {
                    Console.WriteLine($"Refused:       {problem}: everything is off.");
                }
                Console.WriteLine($"Reboots:       {RebootLine(current.Reboot)}");
                Console.WriteLine($"Agent updates: {UpdateLine(current.RemoteUpdate)}");
                foreach (var warning in current.Warnings)
                {
                    Console.WriteLine($"Warning:       {warning}");
                }
                return 0;
            case ["reboot", "on"]:
                policy = policy with { Reboot = policy.Reboot with { Allowed = true } };
                break;
            case ["reboot", "off"]:
                policy = policy with { Reboot = policy.Reboot with { Allowed = false } };
                break;
            case ["reboot", "anytime"]:
                policy = policy with { Reboot = policy.Reboot with { Allowed = true, Anytime = true } };
                break;
            case ["reboot", "at", var list, .. var rest] when rest is [] or ["--days", _]:
                if (RebootArguments.Parse(list, rest is [_, var named] ? named : null, out var at, out var on) is { } wrong)
                {
                    return Print($"pnmt-sensor.exe config reboot at: {wrong}", 2);
                }
                policy = policy with { Reboot = new RemotePolicy.RebootPolicy(true, false, at.Select(LocalSchedule.Text).ToList(), on.Select(LocalSchedule.DayName).ToList()) };
                break;
            case ["remote-update", var state] when state is "on" or "off":
                policy = policy with { Update = new RemotePolicy.UpdatePolicy(state == "on") };
                break;
            default:
                return Print(Usage, 2);
        }
        policy.Save();
        var rights = RemotePolicy.Read(path);
        var what = args[0] == "reboot" ? $"reboots {RebootLine(rights.Reboot)}" : $"agent updates: {UpdateLine(rights.RemoteUpdate)}";
        WriteEventLog($"{RemotePolicy.File} changed by pnmt-sensor.exe config {string.Join(' ', args)}: {what}.", EventLogEntryType.Warning);
        return Print($"{RemotePolicy.File}: {what}. " + (ServiceControl.Status() == System.ServiceProcess.ServiceControllerStatus.Running
            ? "The service applies it within seconds and tells PNMT."
            : "The service applies it when it runs."), 0);
    }

    /// <summary><c>reboot [status|cancel]</c> (docs/fix-run1-plan.md §9.2): the reboot PNMT asked for; cancel takes it back and stops the countdown.</summary>
    private static int RebootCommand(string[] args)
    {
        var store = new RebootStore(AgentInfo.StateFolder);
        var pending = store.Read();
        switch (args)
        {
            case [] or ["status"]:
                Console.WriteLine($"Reboots:    {RebootLine(RemotePolicy.Read(RemotePolicy.PathIn(AgentInfo.StateFolder)).Reboot)}");
                Console.WriteLine($"Pending:    {PendingLine(pending) ?? "none"}");
                return 0;
            case ["cancel"]:
                if (pending is null)
                {
                    return Print("No reboot is pending.", 0);
                }
                if (pending.StartedAt is not null && new WindowsRebooter().Cancel() is { } problem)
                {
                    return Print($"The countdown could not be stopped: {problem}", 1);
                }
                store.Delete();
                WriteEventLog($"The reboot PNMT asked for (by {pending.By}) was cancelled on the server.", EventLogEntryType.Warning);
                return Print($"Cancelled the reboot at {pending.At.LocalDateTime:yyyy-MM-dd HH:mm} that {pending.By} asked for; PNMT sees it with the next heartbeat.", 0);
            default:
                return Print(Usage, 2);
        }
    }

    private static int Uninstall(string[] args)
    {
        foreach (var line in Uninstaller.UninstallAsync(args.Contains("--delete-logs"), CancellationToken.None).GetAwaiter().GetResult())
        {
            Console.WriteLine(line);
        }
        WriteEventLog("PNMT Sensor uninstalled.", EventLogEntryType.Information);
        return 0;
    }

    /// <summary>
    /// Update (§10.4; docs/agent-update-plan.md §6.3): run by an administrator on this machine, never started by PNMT. From the
    /// installed program it asks PNMT; from another executable it installs that one. <c>--check</c> asks only; <c>--rollback</c>
    /// puts the previous program back.
    /// </summary>
    private static int Update(string[] args)
    {
        if (args is ["--request", var id])
        {
            return RemoteUpdate(id);
        }
        if (args is ["--check"])
        {
            var (line, code, _) = Updater.CheckAsync(Steps(quiet: true), CancellationToken.None).GetAwaiter().GetResult();
            return Print(line, code);
        }
        if (args is ["--rollback"])
        {
            var was = Updater.InstalledVersionText();
            var now = Updater.Rollback(Steps(quiet: false));
            return Print($"PNMT Sensor {now} runs again instead of {was}, which is kept as {AgentInfo.PreviousExecutable}: update --rollback switches back.", 0);
        }
        var force = args.Contains("--force");
        var files = args.Where(a => a != "--force").ToList();
        if (files.Count > 1 || files.Any(f => f.StartsWith('-')))
        {
            return Print(Usage, 2);
        }
        var before = Updater.InstalledVersionText();
        try
        {
            var after = Updater.UpdateAsync(files.FirstOrDefault(), force, Steps(quiet: false), CancellationToken.None).GetAwaiter().GetResult();
            return Print($"Updated PNMT Sensor from {before} to {after}; the service runs again.", 0);
        }
        catch (AlreadyUpToDateException e)
        {
            return Print(e.Message, 0);
        }
    }

    /// <summary>
    /// Hidden: <c>update --request &lt;id&gt;</c>, run by a one-time scheduled task as SYSTEM that the service starts when PNMT asked for an
    /// update and the Remote tab allows it (docs/fix-run1-plan.md §8.2): the same update, to the version PNMT asked for; its steps and its
    /// outcome go to the state folder, from where the service tells PNMT.
    /// </summary>
    private static int RemoteUpdate(string id)
    {
        if (!Guid.TryParse(id, out var requestId))
        {
            return Print(Usage, 2);
        }
        WriteEventLog($"PNMT Sensor {AgentInfo.Version}: the update PNMT asked for ({requestId:N}) starts.", EventLogEntryType.Information);
        var (code, line) = RemoteUpdateRun.RunAsync(new RemoteUpdateFiles(AgentInfo.StateFolder), requestId,
            (version, stage) => Updater.UpdateAsync(null, force: true, Steps(quiet: false), CancellationToken.None, version, stage)).GetAwaiter().GetResult();
        WriteEventLog(line, code == 0 ? EventLogEntryType.Information : EventLogEntryType.Warning);
        return Print(line, code);
    }

    private static IProgress<string> Steps(bool quiet) => new SyncSteps(quiet);

    /// <summary>The steps as they happen, on this thread (Progress&lt;T&gt; would post them to the thread pool, out of order).</summary>
    private sealed class SyncSteps(bool quiet) : IProgress<string>
    {
        public void Report(string value)
        {
            if (!quiet)
            {
                Console.WriteLine($"… {value}");
            }
        }
    }

    /// <summary>Whether standard output is a pipe or a file this process was given (then it doesn't attach to a console).</summary>
    private static bool OutputRedirected()
    {
        var handle = GetStdHandle(-11);
        return handle != IntPtr.Zero && handle != new IntPtr(-1) && GetFileType(handle) is 1 or 3;
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetStdHandle(int standardHandle);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetFileType(IntPtr handle);

    private static int Collect()
    {
        using var logs = new DailyFileLoggerProvider(AgentInfo.LogFolder, "pnmt-sensor-ui");
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs));
        AddAgent(services, logs);
        using var provider = services.BuildServiceProvider();
        var sections = provider.GetRequiredService<SectionScheduler>().CollectOnceAsync(CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine(JsonSerializer.Serialize(sections, new JsonSerializerOptions(AgentJson.Options) { WriteIndented = true }));
        return 0;
    }

    private static int Print(string text, int code)
    {
        Console.WriteLine(text);
        return code;
    }

    /// <summary>A WinExe has no console: the command line writes to the one it was started from.</summary>
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);
}
