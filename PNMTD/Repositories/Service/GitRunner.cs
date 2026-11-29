using System.Diagnostics;
using System.Text;

namespace PNMTD.Repositories.Service;

/// <summary>
/// One process the git service runs (git, ssh-keygen, ssh-keyscan): its arguments as a list (never a shell), extra environment, a timeout
/// that kills the process tree, the most output it may write (or a sink that takes it), and a watch asked twice a second that kills it
/// when it says no (the size watch, §5.7).
/// </summary>
public sealed record GitCall(string Program, IReadOnlyList<string> Arguments, TimeSpan Timeout)
{
    public string? WorkingDirectory { get; init; }

    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public long MaxOutput { get; init; } = 16 * 1024 * 1024;

    /// <summary>Takes standard output as it comes instead of collecting it (a blob for a download).</summary>
    public Func<Stream, CancellationToken, Task>? OutputSink { get; init; }

    /// <summary>False: kill the process (<see cref="GitRunResult.Stopped"/>).</summary>
    public Func<bool>? Watch { get; init; }
}

/// <summary>How a process ended: its exit code, its output (unless a sink took it), its errors (at most 64 KB), and why it was killed.</summary>
public sealed record GitRunResult(int ExitCode, byte[] Output, string Error, bool TimedOut, bool OutputCut, bool Stopped)
{
    public bool Ok => ExitCode == 0 && !TimedOut && !OutputCut && !Stopped;

    public string Text => Encoding.UTF8.GetString(Output);
}

/// <summary>
/// Runs git and ssh for the git service (docs/git-repositories-plan.md §15.3): <c>ProcessStartInfo.ArgumentList</c>, an environment built from
/// nothing (no system or global git config, no prompts, no askpass, HOME and TMPDIR under the service's temp folder), at most
/// <c>Repositories__MaxGitProcesses</c> at a time (more wait 30 seconds, then 503 <c>busy</c>), a timeout per call killing the process tree,
/// output read up to a limit. The app never has one of these: only <c>pnmtd repositories service</c> registers it.
/// </summary>
public sealed class GitRunner : IDisposable
{
    private const int MaxError = 64 * 1024;

    private readonly SemaphoreSlim slots;
    private readonly ILogger<GitRunner> logger;

    public GitRunner(RepositoryOptions options, ILogger<GitRunner> logger)
    {
        this.logger = logger;
        slots = new SemaphoreSlim(Math.Max(1, options.MaxGitProcesses));
        TempRoot = Path.Combine(Path.GetTempPath(), $"pnmtd-git-{Guid.NewGuid():N}");
        HomePath = Path.Combine(TempRoot, "home");
        TemplatePath = Path.Combine(TempRoot, "template");
        foreach (var folder in new[] { TempRoot, HomePath, TemplatePath })
        {
            Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The service's temp folder (on the container's tmpfs): HOME, TMPDIR and the empty template of <c>git init</c>.</summary>
    public string TempRoot { get; }

    public string HomePath { get; }

    /// <summary>An empty folder: <c>git init --template=</c> it, so no hook or other file comes with a copy.</summary>
    public string TemplatePath { get; }

    /// <summary>The configuration every git call gets on its command line (§15.2, §15.3); none of it is secret.</summary>
    public static IReadOnlyList<string> BaseConfig(bool allowFile) =>
    [
        "-c", "protocol.allow=never",
        "-c", "protocol.ssh.allow=always",
        "-c", "protocol.https.allow=always",
        "-c", $"protocol.file.allow={(allowFile ? "always" : "never")}",
        "-c", "core.hooksPath=/dev/null",
        "-c", "core.fsmonitor=false",
        "-c", "core.askPass=",
        "-c", "credential.helper=",
        "-c", "http.followRedirects=false",
        "-c", "advice.detachedHead=false",
    ];

    /// <summary>The environment of every process, from nothing (§15.3); <paramref name="extra"/> adds GIT_SSH_COMMAND or the basic auth header.</summary>
    public IDictionary<string, string> Environment(IReadOnlyDictionary<string, string>? extra)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/local/bin:/usr/bin:/bin",
            ["HOME"] = HomePath,
            ["TMPDIR"] = TempRoot,
            ["LANG"] = "C",
            ["LC_ALL"] = "C",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = "/dev/null",
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_ASKPASS"] = "",
            ["SSH_ASKPASS"] = "",
            ["SSH_ASKPASS_REQUIRE"] = "never",
            ["GCM_INTERACTIVE"] = "never",
            ["GIT_LITERAL_PATHSPECS"] = "1",
            ["GIT_PROTOCOL_FROM_USER"] = "0",
            ["GIT_SSH_VARIANT"] = "ssh",
            // Without this, a missing GIT_SSH_COMMAND would let git use ssh with the user's own configuration.
            ["GIT_SSH_COMMAND"] = "false",
        };
        foreach (var (name, value) in extra ?? new Dictionary<string, string>())
        {
            env[name] = value;
        }
        return env;
    }

    public async Task<GitRunResult> RunAsync(GitCall call, CancellationToken ct)
    {
        if (!await slots.WaitAsync(TimeSpan.FromSeconds(30), ct))
        {
            throw new GitServiceProblemException(StatusCodes.Status503ServiceUnavailable, GitFailures.Busy,
                "The git service is busy (Repositories__MaxGitProcesses): try again in a moment.");
        }
        try
        {
            return await RunNowAsync(call, ct);
        }
        finally
        {
            slots.Release();
        }
    }

    private async Task<GitRunResult> RunNowAsync(GitCall call, CancellationToken ct)
    {
        var start = new ProcessStartInfo(call.Program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = call.WorkingDirectory ?? TempRoot,
        };
        foreach (var argument in call.Arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment.Clear();
        foreach (var (name, value) in Environment(call.Environment))
        {
            start.Environment[name] = value;
        }
        var watch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new GitRunResult(127, [], $"{call.Program} can't be started: {ex.Message}", false, false, false);
        }
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(call.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var cut = false;
        var stopped = false;
        var output = new MemoryStream();
        var errorTask = ReadErrorAsync(process.StandardError.BaseStream);
        Task outputTask;
        if (call.OutputSink is { } sink)
        {
            outputTask = sink(process.StandardOutput.BaseStream, linked.Token);
        }
        else
        {
            outputTask = Task.Run(async () =>
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await process.StandardOutput.BaseStream.ReadAsync(buffer, linked.Token)) > 0)
                {
                    if (output.Length + read > call.MaxOutput)
                    {
                        cut = true;
                        Kill(process);
                        return;
                    }
                    output.Write(buffer, 0, read);
                }
            }, CancellationToken.None);
        }
        var watchTask = call.Watch is { } check
            ? Task.Run(async () =>
            {
                while (!process.HasExited && !linked.IsCancellationRequested)
                {
                    try
                    {
                        await Task.Delay(500, linked.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    if (!process.HasExited && !check())
                    {
                        stopped = true;
                        Kill(process);
                        return;
                    }
                }
            }, CancellationToken.None)
            : Task.CompletedTask;
        try
        {
            await process.WaitForExitAsync(linked.Token);
            await outputTask;
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            try
            {
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            }
            catch (TimeoutException)
            {
                // The kill is sent; the zombie is the kernel's now.
            }
            ct.ThrowIfCancellationRequested();
        }
        catch (IOException) when (cut || stopped)
        {
            // The pipe closed under the reader as the process was killed.
        }
        await watchTask;
        var error = await errorTask;
        var timedOut = timeout.IsCancellationRequested && !ct.IsCancellationRequested;
        var exit = process.HasExited ? process.ExitCode : -1;
        logger.LogDebug("{Program} {Command}: exit {Exit} in {Ms} ms{TimedOut}", Path.GetFileName(call.Program),
            call.Arguments.FirstOrDefault(a => !a.StartsWith('-') && !a.Contains('=')) ?? "", exit, watch.ElapsedMilliseconds, timedOut ? " (timed out)" : "");
        return new GitRunResult(exit, output.ToArray(), error, timedOut, cut, stopped);
    }

    private static async Task<string> ReadErrorAsync(Stream stream)
    {
        var buffer = new byte[8192];
        using var collected = new MemoryStream();
        int read;
        try
        {
            while ((read = await stream.ReadAsync(buffer)) > 0)
            {
                if (collected.Length < MaxError)
                {
                    collected.Write(buffer, 0, (int)Math.Min(read, MaxError - collected.Length));
                }
            }
        }
        catch (IOException)
        {
            // Killed.
        }
        return Encoding.UTF8.GetString(collected.ToArray());
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Gone already.
        }
    }

    public void Dispose()
    {
        slots.Dispose();
        try
        {
            Directory.Delete(TempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
