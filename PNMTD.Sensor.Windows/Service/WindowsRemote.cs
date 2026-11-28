using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PNMTD.Sensor.Core.Reboot;
using PNMTD.Sensor.Core.Update;
using PNMTD.Sensor.Windows.Scripts;

namespace PNMTD.Sensor.Windows.Service;

/// <summary>
/// Windows' reboot (docs/fix-run1-plan.md §7.2): <c>shutdown /r /t 60 /d p:0:0 /c "PNMT: reboot requested by …"</c>, a planned restart
/// with a minute's notice that logged-on users see; <c>shutdown /a</c> cancels it. The boot time is the tick count's, as the heartbeat's.
/// </summary>
internal sealed class WindowsRebooter : IRebooter
{
    public DateTimeOffset BootTime() => DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    // /c takes at most 512 characters.
    public string? Reboot(string message) => Run(["/r", "/t", "60", "/d", "p:0:0", "/c", message.Length > 500 ? message[..500] : message]);

    public string? Cancel() => Run(["/a"]);

    private static string? Run(IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        try
        {
            using var process = Process.Start(start) ?? throw new InvalidOperationException("shutdown.exe did not start.");
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                process.Kill();
                return "shutdown.exe did not answer within 30 s.";
            }
            var text = (errors.Result + " " + output.Result).Trim();
            return process.ExitCode == 0 ? null : $"shutdown {arguments[0]} failed ({process.ExitCode}){(text.Length > 0 ? ": " + text : "")}";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"shutdown.exe can't run: {e.Message}";
        }
    }
}

/// <summary>
/// Windows' updater outside the service (docs/fix-run1-plan.md §8.2): a one-time scheduled task as SYSTEM, <c>\PNMT Sensor Updates\Agent
/// update &lt;id&gt;</c>, that runs <c>pnmt-sensor.exe update --request &lt;id&gt;</c>, as the PowerShell task runner does for scripts. The Task
/// Scheduler starts it, so it outlives the service it stops. Finished tasks are removed later (<see cref="CleanUp"/>), and at an uninstall.
/// </summary>
internal sealed class TaskUpdateLauncher : IUpdateLauncher
{
    public const string TaskPath = "\\PNMT Sensor Updates\\";

    public static string TaskName(Guid requestId) => $"Agent update {requestId:N}";

    public string? Start(Guid requestId)
    {
        try
        {
            Run(new
            {
                op = "start",
                path = TaskPath,
                name = TaskName(requestId),
                exe = AgentInfo.InstalledExecutable,
                arguments = $"update --request {requestId}",
            });
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException)
        {
            return $"the scheduled task could not start: {e.Message}";
        }
    }

    public bool? Running(Guid requestId)
    {
        try
        {
            return Run(new { op = "running", path = TaskPath, name = TaskName(requestId) }) == "true";
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException)
        {
            return null;
        }
    }

    public void CleanUp()
    {
        try
        {
            Run(new { op = "clean", path = TaskPath });
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException)
        {
        }
    }

    /// <summary>The Task Scheduler through its PowerShell module; input and output Base64-encoded UTF-8, as for the scripts' tasks.</summary>
    private static string Run(object input)
    {
        var folder = Path.Combine(AgentInfo.StateFolder, "runs");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"update-task-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(file, Script, new UTF8Encoding(true));
        try
        {
            var json = JsonSerializer.Serialize(input);
            var (code, output, errors) = PowerShell.RunFileAsync("powershell", file, [], Convert.ToBase64String(Encoding.UTF8.GetBytes(json)),
                TimeSpan.FromSeconds(90), CancellationToken.None).GetAwaiter().GetResult();
            if (code != 0)
            {
                throw new InvalidOperationException(errors.Trim() is { Length: > 0 } message ? message : $"The Task Scheduler failed ({code}).");
            }
            return output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        }
        finally
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
        }
    }

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        trap { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }
        $in = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String([Console]::In.ReadToEnd().Trim())) | ConvertFrom-Json
        switch ($in.op) {
          'start' {
            $action = New-ScheduledTaskAction -Execute $in.exe -Argument $in.arguments
            $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
            $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 30) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            Register-ScheduledTask -TaskName $in.name -TaskPath $in.path -Action $action -Principal $principal -Settings $settings -Force `
              -Description 'The agent update PNMT asked for (docs/fix-run1-plan.md §8.2), started by the PNMT Sensor service.' | Out-Null
            Start-ScheduledTask -TaskName $in.name -TaskPath $in.path
          }
          'running' {
            $task = Get-ScheduledTask -TaskPath $in.path -TaskName $in.name -ErrorAction SilentlyContinue
            [Console]::Out.WriteLine($(if ($task -and $task.State -eq 'Running') { 'true' } else { 'false' }))
          }
          'clean' {
            Get-ScheduledTask -TaskPath $in.path -ErrorAction SilentlyContinue | Where-Object { $_.State -ne 'Running' } |
              Unregister-ScheduledTask -Confirm:$false
          }
        }
        """;
}
