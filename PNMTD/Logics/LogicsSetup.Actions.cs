namespace PNMTD.Logics;

public static partial class LogicsSetup
{
    /// <summary>The actions (§4.3, §5): the runner, who an action reaches, and the lounge as the actions see it.</summary>
    private static void AddActions(IServiceCollection services)
    {
        services.AddSingleton<ILogicActionRunner, LogicActionRunner>();
        services.AddSingleton<LogicPeople>();
        services.AddSingleton<ILogicLounge, LogicLounge>();
    }
}
