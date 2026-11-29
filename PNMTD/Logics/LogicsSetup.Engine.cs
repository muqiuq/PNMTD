namespace PNMTD.Logics;

public static partial class LogicsSetup
{
    /// <summary>The engine (§6, §7): the catalog, the task, its system sensor, the test and ending runs.</summary>
    private static void AddEngine(IServiceCollection services)
    {
        services.AddSingleton<LogicCatalog>();
        services.AddSingleton<LogicSensor>();
        services.AddSingleton<LogicTask>();
        services.AddScoped<LogicTester>();
        services.AddScoped<LogicRunControl>();
    }
}
