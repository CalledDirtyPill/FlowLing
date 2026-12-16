using Newtonsoft.Json;

namespace FlowLing.Core.Models;

public class AppConfig
{
    public string? UiCulture { get; set; }
    public string DefaultEngine { get; set; } = "ollama";
    public List<EngineConfig> Engines { get; set; } = new();
    public HotkeyConfig Hotkey { get; set; } = new();
    public BallConfig Ball { get; set; } = new();
    public TextCaptureConfig TextCapture { get; set; } = new();
    public DiagnosticsConfig Diagnostics { get; set; } = new();
    public PromptConfig Prompts { get; set; } = new();
    public string FirstLanguage { get; set; } = "";
    public string SecondLanguage { get; set; } = "English";
    public bool ClipboardFallback { get; set; } = true;
    public bool RecentTranslationCacheEnabled { get; set; } = true;
    public List<string> ClipboardPreferredProcesses { get; set; } = new();
    public bool LaunchAtStartup { get; set; } = true;
    /// <summary>The floating ball explains the selected text instead of translating it.</summary>
    public bool ExplainMode { get; set; }
    public int TextLengthLimit { get; set; } = 200;
    public ComparisonConfig Comparison { get; set; } = new();
    public UpdateConfig Updates { get; set; } = new();
}

public class UpdateConfig
{
    /// <summary>Check GitHub Releases at startup and once a day, and download updates in the background.</summary>
    public bool AutoCheck { get; set; } = true;

    /// <summary>
    /// Also offer pre-releases (release candidates). Null follows the running build: a pre-release keeps
    /// receiving pre-releases, a stable build only stable releases.
    /// </summary>
    public bool? IncludePrerelease { get; set; }
}

public class ComparisonConfig
{
    public int SlotCount { get; set; } = 2;
    public List<string> EngineIds { get; set; } = new();
}

public class DiagnosticsConfig
{
    public bool LlmOutputEnabled { get; set; }
}

public class HotkeyConfig
{
    public string ToggleTranslationMode { get; set; } = "Ctrl+Q";
    public string TextCaptureDiagnostics { get; set; } = "Ctrl+Shift+Q";
}

public class BallConfig
{
    public string Behavior { get; set; } = "alwaysShow";
    public bool StartEnabled { get; set; } = true;
    public bool HideInFullscreen { get; set; } = true;
    /// <summary>The ball still has to explain itself once; only set in a newly created configuration.</summary>
    public bool FirstUseTipPending { get; set; }
}

public class TextCaptureConfig
{
    public int UiaDeepTimeoutMs { get; set; } = 500;
    public int ClipboardTimeoutMs { get; set; } = 1000;
    public int DiagnosticClipboardTimeoutMs { get; set; } = 1200;
}

public class PromptConfig
{
    public string FlowLingPrompt { get; set; } =
        "Translate concisely and accurately.";

    [JsonProperty("FineTranslatePrompt")]
    public string MainPanelTranslatePrompt { get; set; } =
        "Translate accurately and naturally using professional language.";

    // ContextOverrides (per-domain prompts for the removed context selector) is gone; old config files that
    // still carry it load fine because unknown JSON properties are ignored.
}
