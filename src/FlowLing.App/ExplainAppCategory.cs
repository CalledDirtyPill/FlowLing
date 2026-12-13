namespace FlowLing.App;

/// <summary>
/// The kind of app text was selected in, sent with explain requests so the model picks the right sense
/// ("bank" in an IDE, a finance page, a geography article). Only the category leaves the machine, never
/// the window title, which can hold file names or chat partners.
/// </summary>
internal static class ExplainAppCategory
{
    private static readonly Dictionary<string, string> ByProcess = new(StringComparer.OrdinalIgnoreCase)
    {
        // IDEs and editors
        ["code"] = "ide", ["code - insiders"] = "ide", ["cursor"] = "ide", ["windsurf"] = "ide", ["devenv"] = "ide",
        ["rider64"] = "ide", ["idea64"] = "ide", ["pycharm64"] = "ide", ["webstorm64"] = "ide", ["goland64"] = "ide",
        ["clion64"] = "ide", ["studio64"] = "ide", ["sublime_text"] = "ide", ["notepad++"] = "ide", ["zed"] = "ide",
        // terminals
        ["windowsterminal"] = "terminal", ["wt"] = "terminal", ["cmd"] = "terminal", ["powershell"] = "terminal",
        ["pwsh"] = "terminal", ["conhost"] = "terminal", ["wezterm-gui"] = "terminal", ["alacritty"] = "terminal",
        ["mintty"] = "terminal", ["tabby"] = "terminal", ["warp"] = "terminal",
        // browsers
        ["chrome"] = "browser", ["msedge"] = "browser", ["firefox"] = "browser", ["brave"] = "browser",
        ["opera"] = "browser", ["vivaldi"] = "browser", ["arc"] = "browser", ["360se"] = "browser", ["qqbrowser"] = "browser",
        // chat
        ["wechat"] = "chat", ["weixin"] = "chat", ["qq"] = "chat", ["telegram"] = "chat", ["slack"] = "chat",
        ["ms-teams"] = "chat", ["teams"] = "chat", ["discord"] = "chat", ["dingtalk"] = "chat", ["feishu"] = "chat",
        ["lark"] = "chat", ["whatsapp"] = "chat", ["signal"] = "chat",
        // documents
        ["acrobat"] = "pdf", ["acrord32"] = "pdf", ["sumatrapdf"] = "pdf", ["foxitpdfreader"] = "pdf", ["foxitphantompdf"] = "pdf",
        ["winword"] = "office", ["excel"] = "office", ["powerpnt"] = "office", ["onenote"] = "office", ["wps"] = "office",
        ["et"] = "office", ["wpp"] = "office", ["obsidian"] = "office", ["notion"] = "office",
    };

    public static string? FromProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return null;
        var name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
        return ByProcess.TryGetValue(name, out var category) ? category : null;
    }
}
