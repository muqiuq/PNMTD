namespace PNMTD.Logics;

public static partial class LogicsSetup
{
    /// <summary>The API's services (§13): changes, their validator and reads, per request. The tools' service is made per call (LogicReadTools).</summary>
    private static void AddApi(IServiceCollection services)
    {
        services.AddScoped<LogicValidator>();
        services.AddScoped<LogicService>();
        services.AddScoped<LogicQueries>();
        services.AddScoped<LogicPageQueries>();
    }
}
