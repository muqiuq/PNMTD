using System.Collections.Concurrent;
using PNMTD.Boards;
using PNMTD.Lib.Helper;

namespace PNMTD.Roadboard;

/// <summary>The <c>Roadboard</c> settings in .env (docs/roadboard-plan.md §13.3); the rest is the configuration (§6).</summary>
public sealed class RoadboardOptions
{
    public const string Section = "Roadboard";

    /// <summary>The operator's switch (§4.1): off, all of /pnmt-road answers a bare 404, as an unknown path does.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The address phones open the roadboard at, when it isn't PublicBaseUrl (§5.2): https://road.example.com.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Requests a minute per device, and per address for requests without a known device (§5.4).</summary>
    public int RequestsPerMinute { get; set; } = 60;

    /// <summary>Devices per person (§5.5, decision 7): 5, from 1 to 20.</summary>
    public int MaxDevices { get; set; } = 5;

    public int Devices => Math.Clamp(MaxDevices, 1, 20);
}

/// <summary>The roadboard's paths (§4.1): the app at /pnmt-road/, its data at /pnmt-road/api/.</summary>
public static class RoadboardPaths
{
    public const string Path = "/pnmt-road";

    public const string Api = "/pnmt-road/api";

    public static bool IsRoadboardPath(PathString path) => path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase);

    public static bool IsApi(PathString path) => path.StartsWithSegments(Api, StringComparison.OrdinalIgnoreCase);
}

public static class RoadboardSetup
{
    /// <summary>The roadboard (§13.3): its services, its memory, and the daily clean-up.</summary>
    public static IServiceCollection AddRoadboard(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RoadboardOptions>(configuration.GetSection(RoadboardOptions.Section));
        services.AddSingleton<RoadboardRuntime>();
        services.AddScoped<RoadboardConfigService>();
        services.AddScoped<RoadboardDevices>();
        services.AddScoped<RoadboardAccess>();
        services.AddScoped<RoadboardLock>();
        services.AddScoped<RoadboardData>();
        services.AddScoped<RoadboardPlan>();
        services.AddScoped<RoadboardStatusService>();
        services.AddScoped<SessionCacheRights>();
        services.AddScoped<RunAudit>();
        services.AddSingleton<RoadboardCleanupTask>();
        return services;
    }
}

/// <summary>
/// What the roadboard keeps in memory (§5.4, §7.2): the devices found by their cookies (30 s), the configuration (30 s), the element data
/// of the last build (10 s, one for everybody), the guard for unknown codes and the budgets, and when a used link was last audited.
/// A restart forgets it all, at no harm.
/// </summary>
public sealed class RoadboardRuntime
{
    public static readonly TimeSpan DeviceFor = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan DataFor = TimeSpan.FromSeconds(10);

    /// <summary>A device as a request needs it.</summary>
    public sealed record Device(Guid Id, Guid UserId, string Name);

    private readonly ConcurrentDictionary<string, (Device Device, DateTime At)> devices = new();
    private readonly ConcurrentDictionary<Guid, DateTime> written = new();
    private readonly ConcurrentDictionary<Guid, DateTime> refusals = new();
    private readonly SemaphoreSlim building = new(1, 1);
    private (string Key, object Data, DateTime At)? data;
    private (Api.V1.Contracts.RoadConfig Config, int Revision, DateTime At)? config;

    /// <summary>Unknown codes and cookies block an address for a while; the budgets per device and address (BoardGuard's pattern).</summary>
    public BoardGuard Guard { get; } = new();

    public Device? Find(string hash) => devices.TryGetValue(hash, out var e) && Clock.UtcNow - e.At < DeviceFor ? e.Device : null;

    public void Remember(string hash, Device device) => devices[hash] = (device, Clock.UtcNow);

    /// <summary>After a device is removed: its next request reads the database, and finds nothing.</summary>
    public void Forget(Guid device)
    {
        foreach (var (hash, entry) in devices)
        {
            if (entry.Device.Id == device)
            {
                devices.TryRemove(hash, out _);
            }
        }
    }

    public void ForgetAll() => devices.Clear();

    public (Api.V1.Contracts.RoadConfig Config, int Revision)? Config() =>
        config is { } c && Clock.UtcNow - c.At < DeviceFor ? (c.Config, c.Revision) : null;

    public void RememberConfig(Api.V1.Contracts.RoadConfig value, int revision) => config = (value, revision, Clock.UtcNow);

    public void ForgetConfig()
    {
        config = null;
        data = null;
    }

    /// <summary>The element data for a key (the configuration's revision), at most 10 s old; else built now, once for every caller.</summary>
    public async Task<T> DataAsync<T>(string key, Func<Task<T>> build) where T : class
    {
        if (data is { } d && d.Key == key && Clock.UtcNow - d.At < DataFor && d.Data is T cached)
        {
            return cached;
        }
        await building.WaitAsync();
        try
        {
            if (data is { } again && again.Key == key && Clock.UtcNow - again.At < DataFor && again.Data is T built)
            {
                return built;
            }
            var value = await build();
            data = (key, value, Clock.UtcNow);
            return value;
        }
        finally
        {
            building.Release();
        }
    }

    /// <summary>True when the device's last-seen is due to be written (once a minute).</summary>
    public bool Seen(Guid device)
    {
        var now = Clock.UtcNow;
        if (written.TryGetValue(device, out var last) && now - last < TimeSpan.FromMinutes(1))
        {
            return false;
        }
        written[device] = now;
        return true;
    }

    /// <summary>True when a <i>Connect</i> with this used or expired link is due to be audited: at most once an hour (§5.3).</summary>
    public bool AuditRefusal(Guid link)
    {
        var now = Clock.UtcNow;
        if (refusals.TryGetValue(link, out var last) && now - last < TimeSpan.FromHours(1))
        {
            return false;
        }
        refusals[link] = now;
        return true;
    }

    /// <summary>For tests.</summary>
    public void Reset()
    {
        devices.Clear();
        written.Clear();
        refusals.Clear();
        data = null;
        config = null;
        Guard.Reset();
    }
}
