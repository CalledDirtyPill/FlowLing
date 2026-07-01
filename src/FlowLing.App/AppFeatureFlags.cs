namespace FlowLing.App;

public static class AppFeatureFlags
{
    public static bool DiagnosticsEnabled =>
        string.Equals(
            Environment.GetEnvironmentVariable("FLOWLING_DIAGNOSTICS"),
            "true",
            StringComparison.OrdinalIgnoreCase);
}
