namespace PNMTD.Checklists;

public static class ChecklistInsightsSetup
{
    /// <summary>A checklist's calendar and item history (docs/checklists-plan.md §8.2), and the tools' reads and changes (§9), per request.</summary>
    public static IServiceCollection AddChecklistInsights(this IServiceCollection services)
    {
        services.AddScoped<ChecklistInsights>();
        services.AddScoped<ChecklistToolService>();
        return services;
    }
}
