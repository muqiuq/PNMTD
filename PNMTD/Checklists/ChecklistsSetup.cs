namespace PNMTD.Checklists;

public static class ChecklistsSetup
{
    /// <summary>
    /// Checklists (docs/checklists-plan.md §4, §5): their reads, their changes and their runs, per request. The assignments' services
    /// and the run observers are registered with them.
    /// </summary>
    public static IServiceCollection AddChecklists(this IServiceCollection services)
    {
        services.AddScoped<ChecklistQueries>();
        services.AddScoped<ChecklistService>();
        services.AddScoped<ChecklistRunService>();
        return services;
    }
}
