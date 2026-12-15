using System.Text.Json;
using Microsoft.Extensions.Options;
using PNMTD.Cookie;

namespace PNMTD.Roadboard;

/// <summary>What Cookie hears of the roadboard (docs/roadboard-plan.md §8.3): the status line as it is, only while the roadboard is on.</summary>
public static class RoadboardCookie
{
    /// <summary>The line for the brief (masked), "empty", or null while the roadboard is off.</summary>
    public static async Task<string?> NowAsync(IServiceProvider services, Pseudonyms p, CancellationToken ct)
    {
        if (await OnAsync(services, ct) is false)
        {
            return null;
        }
        await using var scope = services.CreateAsyncScope();
        var now = await scope.ServiceProvider.GetRequiredService<RoadboardStatusService>().CurrentAsync(ct);
        return now.Text is null
            ? "empty"
            : JsonSerializer.Serialize(new
            {
                text = p.Mask(now.Text), kind = now.Kind.ToString().ToLowerInvariant(), setBy = now.Source == Api.V1.Contracts.RoadStatusSource.Cookie ? "you" : "a person",
                setAt = now.SetAt, until = now.Until,
            });
    }

    /// <summary>Whether the roadboard is on: the operator's switch and the admin's.</summary>
    public static async Task<bool> OnAsync(IServiceProvider services, CancellationToken ct)
    {
        if (!services.GetRequiredService<IOptionsMonitor<RoadboardOptions>>().CurrentValue.Enabled)
        {
            return false;
        }
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<RoadboardConfigService>().CurrentAsync(ct)).Config.Enabled;
    }
}
