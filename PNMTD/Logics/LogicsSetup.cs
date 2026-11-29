namespace PNMTD.Logics;

/// <summary>
/// Logic (docs/logic-plan.md): the settings, and each part's services from its own file: the engine (the task, the catalog, the test, ending
/// runs), the actions (the runner, who an action reaches), the lounge's notices, and the API's services.
/// </summary>
public static partial class LogicsSetup
{
    public static IServiceCollection AddLogics(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LogicOptions>(configuration.GetSection(LogicOptions.Section));
        AddEngine(services);
        AddActions(services);
        AddLounge(services);
        AddApi(services);
        return services;
    }
}
