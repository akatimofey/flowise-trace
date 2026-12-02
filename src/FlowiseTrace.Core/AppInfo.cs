namespace FlowiseTrace.Core;

public static class AppInfo
{
    public const string ProductName = "Flowise Trace";

    public const string Tagline = "Copy. Export. Investigate.";

    public const string Author = "Anatolii Timofieiev";

    public const string Copyright = "© 2026 Anatolii Timofieiev";

    /// <summary>Public project page. Opened in the default browser only when the user clicks the link in About.</summary>
    public const string RepositoryUrl = "https://github.com/akatimofey/flowise-trace";

    /// <summary>Author profile. Opened in the default browser only when the user clicks the link in About.</summary>
    public const string AuthorProfileUrl = "https://www.linkedin.com/in/atimofieiev/";

    /// <summary>Three-part version from the assembly (Directory.Build.props), for example "0.1.0".</summary>
    public static string Version { get; } = GetVersion();

    /// <summary>The only addresses the application ever hands to the default browser.</summary>
    public static bool IsExternalLink(string? url) => url is RepositoryUrl or AuthorProfileUrl;

    private static string GetVersion()
    {
        var version = typeof(AppInfo).Assembly.GetName().Version ?? new Version(0, 0, 0);
        return $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";
    }
}
