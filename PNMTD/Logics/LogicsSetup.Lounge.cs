namespace PNMTD.Logics;

public static partial class LogicsSetup
{
    /// <summary>The lounge's notices (§4.7).</summary>
    private static void AddLounge(IServiceCollection services)
    {
        services.AddSingleton<PNMTD.Cookie.Lounge.LoungeNotices>();
    }
}
