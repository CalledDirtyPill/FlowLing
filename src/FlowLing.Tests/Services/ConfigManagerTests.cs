using FlowLing.Core;
using FlowLing.Core.Models;
using FlowLing.Core.Security;
using Xunit;

namespace FlowLing.Tests.Services;

public class ConfigManagerTests
{
    [Fact]
    public void AppConfig_DoesNotExposeCefUiaAllowlist()
    {
        Assert.Null(typeof(AppConfig).GetProperty("CefUiaAllowedProcesses"));
    }

    [Fact]
    public void LoadConfig_FileNotExist_ReturnsDefaultConfig()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "config.json");
        var cm = new ConfigManager(path);

        var config = cm.LoadConfig();

        Assert.NotNull(config);
        Assert.Equal("ollama", config.DefaultEngine);
        Assert.True(config.ClipboardFallback);
        Assert.True(config.LaunchAtStartup);
        Assert.True(config.Ball.StartEnabled);
        Assert.Equal(200, config.TextLengthLimit);
        Assert.Equal("Ctrl+Shift+Q", config.Hotkey.TextCaptureDiagnostics);
        Assert.Equal(500, config.TextCapture.UiaDeepTimeoutMs);
        Assert.Equal(1000, config.TextCapture.ClipboardTimeoutMs);
        Assert.Equal(1200, config.TextCapture.DiagnosticClipboardTimeoutMs);
        Assert.False(config.Diagnostics.LlmOutputEnabled);
        Assert.True(config.RecentTranslationCacheEnabled);
        Assert.DoesNotContain("plain text only", config.Prompts.MainPanelTranslatePrompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ONLY the translation", config.Prompts.FlowLingPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.All(config.Engines, engine => Assert.True(engine.UseStructuredOutput));
    }

    [Fact]
    public void SaveAndLoad_RoundTrip_PreservesData()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "config.json");
        var cm = new ConfigManager(path);
        var original = new AppConfig
        {
            DefaultEngine = "deepseek",
            Engines = new List<EngineConfig>
            {
                new() { Id = "test", Name = "Test", Model = "m1", IsLocal = true }
            },
            ClipboardFallback = false,
            ClipboardPreferredProcesses = new List<string> { "Weixin.exe" },
            TextLengthLimit = 100,
            Hotkey = new HotkeyConfig
            {
                ToggleTranslationMode = "Ctrl+Q",
                TextCaptureDiagnostics = "Ctrl+Alt+Q"
            },
            TextCapture = new TextCaptureConfig
            {
                UiaDeepTimeoutMs = 400,
                ClipboardTimeoutMs = 1250,
                DiagnosticClipboardTimeoutMs = 650
            },
            Diagnostics = new DiagnosticsConfig
            {
                LlmOutputEnabled = true
            }
        };

        cm.SaveConfig(original);
        var loaded = cm.LoadConfig();

        Assert.Equal("deepseek", loaded.DefaultEngine);
        Assert.Single(loaded.Engines);
        Assert.Equal("test", loaded.Engines[0].Id);
        Assert.False(loaded.ClipboardFallback);
        Assert.Contains("Weixin.exe", loaded.ClipboardPreferredProcesses);
        Assert.True(loaded.LaunchAtStartup);
        Assert.True(loaded.Ball.StartEnabled);
        Assert.Equal(100, loaded.TextLengthLimit);
        Assert.Equal("Ctrl+Q", loaded.Hotkey.ToggleTranslationMode);
        Assert.Equal("Ctrl+Alt+Q", loaded.Hotkey.TextCaptureDiagnostics);
        Assert.Equal(400, loaded.TextCapture.UiaDeepTimeoutMs);
        Assert.Equal(1250, loaded.TextCapture.ClipboardTimeoutMs);
        Assert.Equal(650, loaded.TextCapture.DiagnosticClipboardTimeoutMs);
        Assert.Equal("alwaysShow", loaded.Ball.Behavior);
        Assert.True(loaded.Diagnostics.LlmOutputEnabled);
    }

    [Fact]
    public void SaveConfig_EncryptsApiKeyWhileLoadReturnsPlaintextInMemory()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "config.json");
        var cm = new ConfigManager(path, new TestApiKeyProtector());
        var config = new AppConfig
        {
            Engines = new List<EngineConfig>
            {
                new() { Id = "cloud", Name = "Cloud", ApiKey = "sk-secret", Model = "model" }
            }
        };

        cm.SaveConfig(config);
        var storedJson = File.ReadAllText(path);
        var loaded = cm.LoadConfig();

        Assert.DoesNotContain("sk-secret", storedJson, StringComparison.Ordinal);
        Assert.Contains("dpapi:v1:test:", storedJson, StringComparison.Ordinal);
        Assert.Equal("sk-secret", config.Engines[0].ApiKey);
        Assert.Equal("sk-secret", loaded.Engines[0].ApiKey);
    }

    [Fact]
    public void LoadConfig_LegacyPlaintextApiKey_IsMigratedImmediately()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, """
        {
          "DefaultEngine": "cloud",
          "Engines": [
            { "Id": "cloud", "Name": "Cloud", "ApiKey": "sk-legacy", "Model": "model" }
          ]
        }
        """);
        var cm = new ConfigManager(path, new TestApiKeyProtector());

        var loaded = cm.LoadConfig();
        var migratedJson = File.ReadAllText(path);

        Assert.Equal("sk-legacy", loaded.Engines[0].ApiKey);
        Assert.DoesNotContain("sk-legacy", migratedJson, StringComparison.Ordinal);
        Assert.Contains("dpapi:v1:test:", migratedJson, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadConfig_MalformedProtectedApiKey_DoesNotOverwriteStoredValue()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        var json = """
        {
          "DefaultEngine": "cloud",
          "Engines": [
            { "Id": "cloud", "Name": "Cloud", "ApiKey": "dpapi:v1:test:invalid", "Model": "model" }
          ]
        }
        """;
        File.WriteAllText(path, json);
        var cm = new ConfigManager(path, new TestApiKeyProtector());

        var loaded = cm.LoadConfig();

        Assert.Null(loaded.Engines[0].ApiKey);
        Assert.Equal(json, File.ReadAllText(path));
        Assert.Equal("Errors.Config.ApiKeyDecryptionFailed", cm.LastLoadWarningCode);
    }

    [Fact]
    public void LoadConfig_InvalidJson_ReturnsDefaultConfig()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, "this is not json");

        var cm = new ConfigManager(path);
        var config = cm.LoadConfig();

        Assert.NotNull(config);
        Assert.Equal("ollama", config.DefaultEngine);
    }

    [Fact]
    public void LoadConfig_InvalidJson_PreservesRecoverableEngineSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, """
        {
          "DefaultEngine": "deepseek",
          "Engines": [
            {
              "Id": "deepseek",
              "Name": "DeepSeek",
              "Endpoint": "https://api.deepseek.com",
              "ApiKey": "sk-test",
              "Model": "deepseek-chat",
              "IsLocal": false
            }
          ],
          "Hotkey": { "ToggleTranslationMode": "Ctrl+Shift+T" },
          "Prompts": { "ContextOverrides": { "bad": "unterminated } }
        }
        """);

        var cm = new ConfigManager(path);
        var config = cm.LoadConfig();

        Assert.Equal("deepseek", config.DefaultEngine);
        Assert.Single(config.Engines);
        Assert.Equal("sk-test", config.Engines[0].ApiKey);
        Assert.True(File.Exists(path + ".bak"));
        Assert.DoesNotContain("sk-test", File.ReadAllText(path + ".bak"), StringComparison.Ordinal);
        Assert.DoesNotContain("sk-test", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAndLoad_RoundTrip_PreservesUiCultureWithoutChangingTranslationLanguages()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "config.json");
        var cm = new ConfigManager(path);
        var config = new AppConfig
        {
            UiCulture = "de-DE",
            FirstLanguage = "中文",
            SecondLanguage = "English"
        };

        cm.SaveConfig(config);
        var loaded = cm.LoadConfig();

        Assert.Equal("de-DE", loaded.UiCulture);
        Assert.Equal("中文", loaded.FirstLanguage);
        Assert.Equal("English", loaded.SecondLanguage);
    }

    [Fact]
    public void LoadConfig_InvalidJson_PreservesSupportedUiCulture()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, "{ \"UiCulture\": \"fr-FR\", broken");

        var loaded = new ConfigManager(path).LoadConfig();

        Assert.Equal("fr-FR", loaded.UiCulture);
    }

    [Fact]
    public void LoadConfig_InvalidJson_DiscardsUnsupportedUiCulture()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, "{ \"UiCulture\": \"ar-SA\", broken");

        var loaded = new ConfigManager(path).LoadConfig();

        Assert.Null(loaded.UiCulture);
    }

    [Fact]
    public void LoadConfig_NormalizesLegacyBuiltInOllamaNameButPreservesCustomNames()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, """
        {
          "DefaultEngine": "ollama",
          "Engines": [
            { "Id": "ollama", "Name": "Ollama (本地)", "Model": "qwen" },
            { "Id": "custom", "Name": "我的本地模型", "Model": "custom" }
          ]
        }
        """);

        var loaded = new ConfigManager(path).LoadConfig();

        Assert.Equal("Ollama", loaded.Engines.Single(engine => engine.Id == "ollama").Name);
        Assert.Equal("我的本地模型", loaded.Engines.Single(engine => engine.Id == "custom").Name);
    }

    private sealed class TestApiKeyProtector : IApiKeyProtector
    {
        private const string Prefix = "dpapi:v1:test:";

        public bool IsProtected(string value) => value.StartsWith("dpapi:v1:", StringComparison.Ordinal);

        public string Protect(string plaintext) =>
            Prefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plaintext));

        public bool TryUnprotect(string protectedValue, out string plaintext)
        {
            plaintext = "";
            if (!protectedValue.StartsWith(Prefix, StringComparison.Ordinal))
                return false;

            try
            {
                plaintext = System.Text.Encoding.UTF8.GetString(
                    Convert.FromBase64String(protectedValue[Prefix.Length..]));
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }
}
