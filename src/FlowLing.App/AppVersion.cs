using System.Reflection;

namespace FlowLing.App;

/// <summary>The version from Directory.Build.props, as the user sees it (1.0.0-rc.1).</summary>
internal static class AppVersion
{
    public static string Display { get; } = Read();

    public static bool IsPrerelease => Display.Contains('-');

    private static string Read()
    {
        var informational = typeof(AppVersion).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
            return typeof(AppVersion).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        // SourceLink appends "+<commit>".
        var plus = informational.IndexOf('+');
        return plus >= 0 ? informational[..plus] : informational;
    }
}
