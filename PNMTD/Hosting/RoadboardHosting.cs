using Microsoft.Extensions.Options;
using PNMTD.Roadboard;

namespace PNMTD.Hosting;

/// <summary>
/// The roadboard app under /pnmt-road (docs/roadboard-plan.md §4.2), built as the board app is: the shell's files are anonymous and hold no
/// data; deep links (/pnmt-road/plan, /pnmt-road/pnmr_…) get its index.html; /pnmt-road/api without an endpoint is a ProblemDetails 404.
/// The service worker and the manifest are revalidated on every load, so an update is found (§10.5). With Roadboard__Enabled=false all of
/// /pnmt-road answers a bare 404, as an unknown path does.
/// </summary>
public static class RoadboardHosting
{
    private const string IndexFile = "pnmt-road/index.html";

    private static readonly StaticFileOptions FileOptions = new()
    {
        OnPrepareResponse = context =>
        {
            var path = context.Context.Request.Path;
            context.Context.Response.Headers.CacheControl = path.StartsWithSegments(RoadboardPaths.Path + "/assets")
                ? "public, max-age=31536000, immutable"
                : "no-cache";
        },
        ContentTypeProvider = Provider(),
    };

    private static Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider Provider()
    {
        var provider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
        provider.Mappings[".webmanifest"] = "application/manifest+json";
        return provider;
    }

    /// <summary>/pnmt-road → /pnmt-road/, then the files of the roadboard's build.</summary>
    public static IApplicationBuilder UseRoadboardFiles(this IApplicationBuilder app)
    {
        app.Use((context, next) =>
        {
            var path = context.Request.Path;
            if (!RoadboardPaths.IsRoadboardPath(path))
            {
                return next(context);
            }
            if (!context.RequestServices.GetRequiredService<IOptionsMonitor<RoadboardOptions>>().CurrentValue.Enabled)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
            if (path.Value is { } value && value.Equals(RoadboardPaths.Path, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status301MovedPermanently;
                context.Response.Headers.Location = RoadboardPaths.Path + "/" + context.Request.QueryString;
                return Task.CompletedTask;
            }
            if (IsShell(path) && !MayOpen(context))
            {
                // A first visit (docs/roadboard-plan.md §11.5): nothing but a 404, as an unknown path. A phone that had the app shows its
                // own "not connected" page from the service worker's cache.
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }
            return next(context);
        });
        return app.UseWhen(c => RoadboardPaths.IsRoadboardPath(c.Request.Path) && !RoadboardPaths.IsApi(c.Request.Path),
            road => road.UseStaticFiles(FileOptions));
    }

    /// <summary>The app's page: /pnmt-road/, its index.html, and its deep links (a last segment without an extension); not its files or API.</summary>
    public static bool IsShell(PathString path)
    {
        if (RoadboardPaths.IsApi(path))
        {
            return false;
        }
        var rest = path.Value![RoadboardPaths.Path.Length..].Trim('/');
        return rest.Length == 0 || rest.Equals("index.html", StringComparison.OrdinalIgnoreCase) || (!rest.Contains('/') && !rest.Contains('.'));
    }

    /// <summary>
    /// Who gets the page (§11.5): a link (/pnmt-road/pnmr_…), a browser with a device cookie, the installed app (its start URL carries
    /// <c>?app=1</c>, and the service worker caches the page under it). Anyone else gets a 404. The page holds no data either way.
    /// </summary>
    public static bool MayOpen(HttpContext context) =>
        RoadTokens.IsLink(context.Request.Path.Value!.TrimEnd('/').Split('/')[^1])
        || RoadTokens.IsDevice(context.Request.Cookies[RoadboardDevices.CookieName])
        || context.Request.Query.ContainsKey("app");

    /// <summary>The shell for /pnmt-road/ and its deep links; a ProblemDetails 404 for an unknown /pnmt-road/api path.</summary>
    public static void MapRoadboardApp(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapFallback(RoadboardPaths.Api + "/{**rest}", () => Results.Problem(statusCode: StatusCodes.Status404NotFound,
                extensions: new Dictionary<string, object?> { ["code"] = "not_found" }))
            .AllowAnonymous().ExcludeFromDescription();
        endpoints.MapFallbackToFile(RoadboardPaths.Path + "/{**path:nonfile}", IndexFile, FileOptions).AllowAnonymous();
    }
}
