namespace FlowLing.Core.Services;

/// <summary>
/// Identity under which UIA route hints are learned and reused:
/// <c>process | top-level window class | focused element class | focused control type</c>.
///
/// Browser engines expose a web page's DOM <c>class</c> attribute as the UIA ClassName ("fixed top-1/2 …
/// rounded-[1.25rem]"), which differs per component and per state. Using it made every page element its own
/// key, so hints learned in browsers and Electron apps were practically never reused. For such content the
/// class is replaced by the UIA framework id, so elements of the same kind share one key.
/// </summary>
internal static class UiaRouteKey
{
    private const int MaxNativeClassNameLength = 48;

    private static readonly HashSet<string> WebFrameworks = new(StringComparer.OrdinalIgnoreCase)
    {
        "Chrome",
        "Gecko",
        "InternetExplorer"
    };

    public static string Build(
        string processName,
        string rootClassName,
        string targetClassName,
        string targetFrameworkId,
        string targetControlType)
    {
        return string.Join('|',
            processName,
            rootClassName,
            NormalizeTargetClass(targetClassName, targetFrameworkId),
            targetControlType);
    }

    internal static string NormalizeTargetClass(string className, string frameworkId)
    {
        var isWebContent = WebFrameworks.Contains(frameworkId) || LooksLikeDomClassList(className);
        if (!isWebContent)
            return className;

        return string.IsNullOrWhiteSpace(frameworkId) ? "web" : $"web:{frameworkId}";
    }

    /// <summary>Native window classes are short single tokens; DOM class lists are long or space separated.</summary>
    private static bool LooksLikeDomClassList(string className) =>
        className.Length > MaxNativeClassNameLength || className.Contains(' ');
}
