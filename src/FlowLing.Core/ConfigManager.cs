using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using FlowLing.Core.Models;
using FlowLing.Core.Localization;
using FlowLing.Core.Security;

namespace FlowLing.Core;

public class ConfigManager
{
    private readonly string _filePath;
    private readonly IApiKeyProtector _apiKeyProtector;
    public string? LastLoadWarningCode { get; private set; }

    public ConfigManager() : this(GetDefaultPath(), new DpapiApiKeyProtector()) { }

    public ConfigManager(string filePath, IApiKeyProtector? apiKeyProtector = null)
    {
        _filePath = filePath;
        _apiKeyProtector = apiKeyProtector ?? new DpapiApiKeyProtector();
    }

    private static string GetDefaultPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "FlowLing", "config.json");
    }

    public AppConfig LoadConfig()
    {
        LastLoadWarningCode = null;
        if (!File.Exists(_filePath))
        {
            var defaultConfig = CreateDefault();
            SaveConfig(defaultConfig);
            return defaultConfig;
        }

        var json = File.ReadAllText(_filePath);
        try
        {
            var config = JsonConvert.DeserializeObject<AppConfig>(json);
            if (config != null)
            {
                config.UiCulture = NormalizeUiCulture(config.UiCulture);
                var normalizedBuiltInNames = NormalizeBuiltInEngineNames(config);
                var apiKeyState = UnprotectApiKeys(config);
                if (apiKeyState == ApiKeyLoadState.LegacyPlaintext ||
                    (apiKeyState == ApiKeyLoadState.Clean && normalizedBuiltInNames))
                    SaveConfig(config);
                else if (apiKeyState == ApiKeyLoadState.DecryptionFailed)
                    LastLoadWarningCode = ApiKeyDecryptionWarningCode;
                return config;
            }
        }
        catch
        {
            BackupInvalidConfig(json);
        }

        var repairedConfig = RepairInvalidConfig(json);
        if (UnprotectApiKeys(repairedConfig) == ApiKeyLoadState.DecryptionFailed)
            LastLoadWarningCode = ApiKeyDecryptionWarningCode;
        SaveConfig(repairedConfig);
        return repairedConfig;
    }

    public void SaveConfig(AppConfig config)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        var storage = JObject.FromObject(config);
        if (storage[nameof(AppConfig.Engines)] is JArray engines)
        {
            foreach (var engine in engines.OfType<JObject>())
            {
                var apiKey = engine[nameof(EngineConfig.ApiKey)]?.Value<string>();
                if (!string.IsNullOrWhiteSpace(apiKey) && !_apiKeyProtector.IsProtected(apiKey))
                    engine[nameof(EngineConfig.ApiKey)] = _apiKeyProtector.Protect(apiKey);
            }
        }

        var json = storage.ToString(Formatting.Indented);
        var tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private void BackupInvalidConfig(string json)
    {
        try
        {
            var sanitized = Regex.Replace(
                json,
                "(?<prefix>\"ApiKey\"\\s*:\\s*\")(?<value>[^\"]*)(?<suffix>\")",
                match => _apiKeyProtector.IsProtected(match.Groups["value"].Value)
                    ? match.Value
                    : match.Groups["prefix"].Value + "[REDACTED]" + match.Groups["suffix"].Value,
                RegexOptions.IgnoreCase);
            File.WriteAllText(_filePath + ".bak", sanitized, new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    private ApiKeyLoadState UnprotectApiKeys(AppConfig config)
    {
        var foundLegacyPlaintext = false;
        var foundDecryptionFailure = false;

        foreach (var engine in config.Engines)
        {
            var apiKey = engine.ApiKey;
            if (string.IsNullOrWhiteSpace(apiKey))
                continue;

            if (!_apiKeyProtector.IsProtected(apiKey))
            {
                foundLegacyPlaintext = true;
                continue;
            }

            if (_apiKeyProtector.TryUnprotect(apiKey, out var plaintext))
                engine.ApiKey = plaintext;
            else
            {
                engine.ApiKey = null;
                foundDecryptionFailure = true;
            }
        }

        if (foundDecryptionFailure)
            return ApiKeyLoadState.DecryptionFailed;
        return foundLegacyPlaintext ? ApiKeyLoadState.LegacyPlaintext : ApiKeyLoadState.Clean;
    }

    private const string ApiKeyDecryptionWarningCode = "Errors.Config.ApiKeyDecryptionFailed";

    private enum ApiKeyLoadState
    {
        Clean,
        LegacyPlaintext,
        DecryptionFailed
    }

    private static AppConfig RepairInvalidConfig(string json)
    {
        var config = CreateDefault();

        var uiCulture = MatchStringProperty(json, "UiCulture");
        config.UiCulture = NormalizeUiCulture(uiCulture);

        var defaultEngine = MatchStringProperty(json, "DefaultEngine");
        if (!string.IsNullOrWhiteSpace(defaultEngine))
            config.DefaultEngine = defaultEngine;

        var enginesJson = MatchArrayProperty(json, "Engines", "Hotkey");
        if (!string.IsNullOrWhiteSpace(enginesJson))
        {
            try
            {
                var engines = JsonConvert.DeserializeObject<List<EngineConfig>>(enginesJson);
                if (engines is { Count: > 0 })
                    config.Engines = engines;
            }
            catch
            {
            }
        }

        var hotkey = MatchStringProperty(json, "ToggleTranslationMode");
        if (!string.IsNullOrWhiteSpace(hotkey))
            config.Hotkey.ToggleTranslationMode = hotkey;

        var diagnosticsHotkey = MatchStringProperty(json, "TextCaptureDiagnostics");
        if (!string.IsNullOrWhiteSpace(diagnosticsHotkey))
            config.Hotkey.TextCaptureDiagnostics = diagnosticsHotkey;

        var ballBehavior = MatchStringProperty(json, "Behavior");
        if (!string.IsNullOrWhiteSpace(ballBehavior))
            config.Ball.Behavior = ballBehavior;

        var ballStartEnabled = MatchBoolProperty(json, "StartEnabled");
        if (ballStartEnabled.HasValue)
            config.Ball.StartEnabled = ballStartEnabled.Value;

        var clipboardFallback = MatchBoolProperty(json, "ClipboardFallback");
        if (clipboardFallback.HasValue)
            config.ClipboardFallback = clipboardFallback.Value;

        var recentTranslationCacheEnabled = MatchBoolProperty(json, "RecentTranslationCacheEnabled");
        if (recentTranslationCacheEnabled.HasValue)
            config.RecentTranslationCacheEnabled = recentTranslationCacheEnabled.Value;

        var clipboardPreferredProcessesJson = MatchArrayProperty(json, "ClipboardPreferredProcesses", "LaunchAtStartup");
        if (!string.IsNullOrWhiteSpace(clipboardPreferredProcessesJson))
        {
            try
            {
                var processes = JsonConvert.DeserializeObject<List<string>>(clipboardPreferredProcessesJson);
                if (processes != null)
                    config.ClipboardPreferredProcesses = processes;
            }
            catch
            {
            }
        }

        var launchAtStartup = MatchBoolProperty(json, "LaunchAtStartup");
        if (launchAtStartup.HasValue)
            config.LaunchAtStartup = launchAtStartup.Value;

        var textLengthLimit = MatchIntProperty(json, "TextLengthLimit");
        if (textLengthLimit is > 0)
            config.TextLengthLimit = textLengthLimit.Value;

        var uiaDeepTimeoutMs = MatchIntProperty(json, "UiaDeepTimeoutMs");
        if (uiaDeepTimeoutMs is > 0)
            config.TextCapture.UiaDeepTimeoutMs = uiaDeepTimeoutMs.Value;

        var clipboardTimeoutMs = MatchIntProperty(json, "ClipboardTimeoutMs");
        if (clipboardTimeoutMs is > 0)
            config.TextCapture.ClipboardTimeoutMs = clipboardTimeoutMs.Value;

        var diagnosticClipboardTimeoutMs = MatchIntProperty(json, "DiagnosticClipboardTimeoutMs");
        if (diagnosticClipboardTimeoutMs is > 0)
            config.TextCapture.DiagnosticClipboardTimeoutMs = diagnosticClipboardTimeoutMs.Value;

        var llmOutputEnabled = MatchBoolProperty(json, "LlmOutputEnabled");
        if (llmOutputEnabled.HasValue)
            config.Diagnostics.LlmOutputEnabled = llmOutputEnabled.Value;

        var firstLanguage = MatchStringProperty(json, "FirstLanguage");
        if (firstLanguage != null)
            config.FirstLanguage = firstLanguage;

        var secondLanguage = MatchStringProperty(json, "SecondLanguage");
        if (!string.IsNullOrWhiteSpace(secondLanguage))
            config.SecondLanguage = secondLanguage;

        if (!config.Engines.Any(e => e.Id == config.DefaultEngine))
            config.DefaultEngine = config.Engines.FirstOrDefault()?.Id ?? "ollama";

        return config;
    }

    private static string? NormalizeUiCulture(string? cultureName) =>
        UiCultureCatalog.TryGetCanonicalName(cultureName, out var canonicalName)
            ? canonicalName
            : null;

    private static bool NormalizeBuiltInEngineNames(AppConfig config)
    {
        var changed = false;
        foreach (var engine in config.Engines)
        {
            if (!engine.Id.Equals("ollama", StringComparison.OrdinalIgnoreCase))
                continue;

            if (engine.Name is "Ollama (本地)" or "Ollama（本地）" or "Ollama (Local)")
            {
                engine.Name = "Ollama";
                changed = true;
            }
        }

        if (NormalizeLegacyEndpoints(config))
            changed = true;

        if (NormalizeLegacyPrompts(config.Prompts))
            changed = true;

        return changed;
    }

    // Defaults shipped by earlier versions. They ask for "ONLY the translation" or Markdown output, which
    // contradicts the JSON answer the translation protocol requires. Only exact, untouched copies are replaced;
    // prompts the user edited are kept.
    private static readonly Dictionary<string, string> LegacyQuickPrompts = new(StringComparer.Ordinal)
    {
        ["You are a translator. Translate the following text concisely and accurately. Reply with ONLY the translation, no explanations."] =
            DefaultQuickPrompt
    };

    private static readonly Dictionary<string, string> LegacyMainPanelPrompts = new(StringComparer.Ordinal)
    {
        ["You are a professional translator. Translate the following text accurately and naturally. Output in Markdown format. When there are multiple valid interpretations for different domains, list them under appropriate headings."] =
            DefaultMainPanelPrompt
    };

    private static readonly Dictionary<string, string> LegacyContextPrompts = new(StringComparer.Ordinal)
    {
        ["You are a technical translator. Use precise technical terminology appropriate for software and documentation. Output in Markdown."] =
            "Use precise technical terminology appropriate for software and documentation.",
        ["You are an academic translator. Use formal academic language. Preserve citation formats. Output in Markdown."] =
            "Use formal academic language and preserve citation formats.",
        ["You are a medical translator. Use precise medical terminology. Be especially careful with drug names and dosages. Output in Markdown."] =
            "Use precise medical terminology and preserve drug names and dosages.",
        ["You are a legal translator. Use precise legal terminology. Preserve the exact meaning of legal clauses. Output in Markdown."] =
            "Use precise legal terminology and preserve the exact meaning of legal clauses."
    };

    private const string DefaultQuickPrompt = "Translate concisely and accurately.";
    private const string DefaultMainPanelPrompt = "Translate accurately and naturally using professional language.";

    internal static bool NormalizeLegacyPrompts(PromptConfig prompts)
    {
        var changed = false;
        if (LegacyQuickPrompts.TryGetValue(prompts.FlowLingPrompt.Trim(), out var quick))
        {
            prompts.FlowLingPrompt = quick;
            changed = true;
        }

        if (LegacyMainPanelPrompts.TryGetValue(prompts.MainPanelTranslatePrompt.Trim(), out var mainPanel))
        {
            prompts.MainPanelTranslatePrompt = mainPanel;
            changed = true;
        }

        foreach (var key in prompts.ContextOverrides.Keys.ToList())
        {
            if (LegacyContextPrompts.TryGetValue(prompts.ContextOverrides[key].Trim(), out var context))
            {
                prompts.ContextOverrides[key] = context;
                changed = true;
            }
        }

        return changed;
    }

    private static bool NormalizeLegacyEndpoints(AppConfig config)
    {
        var changed = false;
        var knownEndpoints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["https://api.openai.com"] = "https://api.openai.com/v1",
            ["https://api.deepseek.com"] = "https://api.deepseek.com/v1"
        };

        foreach (var engine in config.Engines)
        {
            var endpoint = engine.Endpoint?.TrimEnd('/');
            if (endpoint is not null && knownEndpoints.TryGetValue(endpoint, out var migrated))
            {
                engine.Endpoint = migrated;
                changed = true;
            }
        }

        return changed;
    }

    private static string? MatchStringProperty(string json, string propertyName)
    {
        var match = Regex.Match(json, $"\"{Regex.Escape(propertyName)}\"\\s*:\\s*\"(?<value>[^\"]*)\"");
        return match.Success ? match.Groups["value"].Value : null;
    }

    private static string? MatchArrayProperty(string json, string propertyName, string nextPropertyName)
    {
        var match = Regex.Match(
            json,
            $"\"{Regex.Escape(propertyName)}\"\\s*:\\s*(?<value>\\[[\\s\\S]*?\\])\\s*,\\s*\"{Regex.Escape(nextPropertyName)}\"",
            RegexOptions.Singleline);
        return match.Success ? match.Groups["value"].Value : null;
    }

    private static bool? MatchBoolProperty(string json, string propertyName)
    {
        var match = Regex.Match(json, $"\"{Regex.Escape(propertyName)}\"\\s*:\\s*(?<value>true|false)", RegexOptions.IgnoreCase);
        return match.Success ? bool.Parse(match.Groups["value"].Value) : null;
    }

    private static int? MatchIntProperty(string json, string propertyName)
    {
        var match = Regex.Match(json, $"\"{Regex.Escape(propertyName)}\"\\s*:\\s*(?<value>\\d+)");
        return match.Success ? int.Parse(match.Groups["value"].Value) : null;
    }

    private static AppConfig CreateDefault()
    {
        return new AppConfig
        {
            DefaultEngine = "ollama",
            Engines = new List<EngineConfig>
            {
                new()
                {
                    Id = "ollama",
                    Name = "Ollama",
                    Endpoint = "http://localhost:11434",
                    Model = "qwen2.5:7b",
                    IsLocal = true
                },
                new()
                {
                    Id = "openai",
                    Name = "OpenAI",
                    Endpoint = "https://api.openai.com/v1",
                    Model = "gpt-4o-mini",
                    IsLocal = false
                },
                new()
                {
                    Id = "deepseek",
                    Name = "DeepSeek",
                    Endpoint = "https://api.deepseek.com/v1",
                    Model = "deepseek-chat",
                    IsLocal = false
                }
            },
            Hotkey = new HotkeyConfig
            {
                ToggleTranslationMode = "Ctrl+Q",
                TextCaptureDiagnostics = "Ctrl+Shift+Q"
            },
            Ball = new BallConfig { Behavior = "alwaysShow", StartEnabled = true },
            TextCapture = new TextCaptureConfig
            {
                UiaDeepTimeoutMs = 500,
                ClipboardTimeoutMs = 1000,
                DiagnosticClipboardTimeoutMs = 1200
            },
            Diagnostics = new DiagnosticsConfig
            {
                LlmOutputEnabled = false
            },
            Prompts = new PromptConfig
            {
                FlowLingPrompt = "Translate concisely and accurately.",
                MainPanelTranslatePrompt = "Translate accurately and naturally using professional language.",
                ContextOverrides = new Dictionary<string, string>
                {
                    ["技术文档"] = "Use precise technical terminology appropriate for software and documentation.",
                    ["学术论文"] = "Use formal academic language and preserve citation formats.",
                    ["医学"] = "Use precise medical terminology and preserve drug names and dosages.",
                    ["法律"] = "Use precise legal terminology and preserve the exact meaning of legal clauses."
                }
            },
            FirstLanguage = "",
            SecondLanguage = "English",
            ClipboardFallback = true,
            RecentTranslationCacheEnabled = true,
            ClipboardPreferredProcesses = new List<string>(),
            LaunchAtStartup = true,
            TextLengthLimit = 200
        };
    }
}
