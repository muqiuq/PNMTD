using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;
using PNMTD.Repositories;
using PNMTD.Repositories.Service;

namespace PNMTD.Cli;

/// <summary>
/// <c>pnmtd repositories …</c> (docs/git-repositories-plan.md §4): the git service, which the compose service pnmtd-git runs as the app's
/// user without any capability, and its state as the app sees it.
/// </summary>
internal static class RepositoriesCommand
{
    public const string Usage = """
          repositories service                  the git service (the compose service pnmtd-git): git and ssh for the
                                                git repositories, on Repositories__Port (8081), with its volume only
          repositories status                   the git service's health, its volume and its copies, asked with the
                                                app's settings (Repositories__ServiceUrl, Repositories__ServiceKey)
        """;

    public static int Run(string[] args, IConfiguration configuration) => args switch
    {
        ["service"] => Service(configuration),
        ["status"] => Status(configuration),
        _ => throw new CommandLineException($"Unknown repositories command: {string.Join(' ', args)}"),
    };

    public static RepositoryOptions Options(IConfiguration configuration)
    {
        var options = new RepositoryOptions();
        configuration.GetSection(RepositoryOptions.Section).Bind(options);
        return options;
    }

    private static int Service(IConfiguration configuration)
    {
        var options = Options(configuration);
        if (string.IsNullOrWhiteSpace(options.ServiceKey))
        {
            Console.Error.WriteLine("Repositories__ServiceKey is not set (PNMTD_GIT_KEY in .env: ./init.sh --repositories).");
            return 2;
        }
        var app = GitService.Build(options);
        app.Logger.LogInformation("{Service}: port {Port}, volume {Path}, at most {Mb} MB per repository{Hosts}", GitService.ServiceName, options.Port,
            options.DataPath, options.MaxRepositoryMb,
            options.AllowedHostSet().Count == 0 ? "" : $", hosts {string.Join(", ", options.AllowedHostSet().Order(StringComparer.Ordinal))}");
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
        {
            c.Cancel = true;
            app.Lifetime.StopApplication();
        });
        app.Run();
        return 0;
    }

    private static int Status(IConfiguration configuration)
    {
        var options = Options(configuration);
        if (string.IsNullOrWhiteSpace(options.ServiceKey))
        {
            Console.WriteLine("Git repositories are off: Repositories__ServiceKey is not set (./init.sh --repositories).");
            return 1;
        }
        var services = new ServiceCollection();
        services.AddHttpClient(GitServiceClient.HttpClientName);
        services.AddSingleton<IOptionsMonitor<RepositoryOptions>>(new StaticOptions(options));
        services.AddSingleton<GitServiceClient>();
        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<GitServiceClient>();
        var health = client.HealthAsync(CancellationToken.None).GetAwaiter().GetResult();
        if (health is null)
        {
            Console.WriteLine($"The git service at {options.ServiceUrl} doesn't answer.");
            return 1;
        }
        Console.WriteLine($"The git service at {options.ServiceUrl}: {health.Git}, {health.Ssh}.");
        try
        {
            var storage = client.StorageAsync(CancellationToken.None).GetAwaiter().GetResult();
            var used = storage.Copies.Sum(c => c.SizeBytes);
            Console.WriteLine($"Its volume: {Size(used)} in {storage.Copies.Count} cop{(storage.Copies.Count == 1 ? "y" : "ies")}"
                + (storage.FreeBytes is { } free ? $", {Size(free)} free" : "") + (storage.TotalBytes is { } total ? $" of {Size(total)}" : "") + ".");
            foreach (var copy in storage.Copies.OrderByDescending(c => c.SizeBytes))
            {
                Console.WriteLine($"  {copy.Id}  {Size(copy.SizeBytes),10}");
            }
            return 0;
        }
        catch (Exception ex) when (ex is GitServiceException or GitServiceUnavailableException)
        {
            Console.WriteLine($"The git service answers, but not to PNMT's key: {ex.Message}");
            return 1;
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:N1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):N1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):N1} GB",
    };

    private sealed class StaticOptions(RepositoryOptions value) : IOptionsMonitor<RepositoryOptions>
    {
        public RepositoryOptions CurrentValue => value;

        public RepositoryOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<RepositoryOptions, string?> listener) => null;
    }
}
