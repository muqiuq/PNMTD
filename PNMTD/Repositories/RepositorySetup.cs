using PNMTD.Knowledge;

namespace PNMTD.Repositories;

/// <summary>
/// Git repositories in the app (docs/git-repositories-plan.md §4, §12.3): the settings, the git service's client, the services of the API,
/// the fetch task and the sensor. The app never starts git: <c>Service/</c> is registered only by <c>pnmtd repositories service</c>.
/// </summary>
public static class RepositorySetup
{
    public const string DisabledCode = "repositories_disabled";
    public const string Disabled = "Git repositories need the git service: ./init.sh --repositories, then docker compose up -d (deploy/README.md).";

    /// <summary>
    /// The one place the switch is read (§4.5): <c>Repositories__ServiceKey</c> set. Everything of §9 and §10 asks it, on the server and,
    /// through <c>GET /system/info</c>, in the browser.
    /// </summary>
    public static bool Configured(IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration[$"{RepositoryOptions.Section}:ServiceKey"]);

    public static IServiceCollection AddRepositories(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RepositoryOptions>(configuration.GetSection(RepositoryOptions.Section));
        services.AddHttpClient(GitServiceClient.HttpClientName);
        services.AddSingleton<GitServiceClient>();
        services.AddSingleton<RepositoryStatus>();
        services.AddSingleton<RepositoryCommits>();
        services.AddSingleton<RepositoryFetchTask>();
        services.AddSingleton<RepositorySensor>();
        services.AddScoped<RepositoryService>();
        services.AddScoped<RepositoryBrowser>();
        services.AddScoped<RepositoryFetch>();
        services.AddScoped<KbSources>();
        return services;
    }

    /// <summary>
    /// Every endpoint marked <see cref="RequiresRepositoriesAttribute"/> answers 404 <c>repositories_disabled</c> while the git service
    /// isn't configured (§4.5): after routing, before authentication and authorization, as Licences' switch does.
    /// </summary>
    public static IApplicationBuilder UseRepositoriesSwitch(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresRepositoriesAttribute>() is not null
                && !Configured(context.RequestServices.GetRequiredService<IConfiguration>()))
            {
                await Results.Problem(statusCode: StatusCodes.Status404NotFound, detail: Disabled, extensions: new Dictionary<string, object?>
                {
                    ["code"] = DisabledCode,
                }).ExecuteAsync(context);
                return;
            }
            await next(context);
        });
}

/// <summary>On a controller or action: it exists only while the git service is configured (docs/git-repositories-plan.md §4.5).</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequiresRepositoriesAttribute : Attribute;
