using Xunit;

namespace FlowLing.Tests.Services;

public class MainWindowProductContractTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void Main_window_exposes_ui_culture_selector_and_dynamic_resources()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml.cs"));

        Assert.Contains("x:Name=\"UiCultureComboBox\"", xaml);
        Assert.Contains("{DynamicResource Settings.UiLanguage.Label}", xaml);
        Assert.Contains("{DynamicResource MainPanel.Translate}", xaml);
        Assert.Contains("ILocalizationService localization", source);
        Assert.DoesNotContain("Text=\"语言策略\"", xaml);
    }

    [Fact]
    public void Main_window_refreshes_runtime_text_and_builtin_model_names_after_culture_change()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml.cs"));
        var engineNames = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Localization", "EngineDisplayName.cs"));

        Assert.Contains("_localization.CultureChanged += OnCultureChanged", source);
        Assert.Contains("RefreshLocalizedRuntimeText", source);
        Assert.Contains("_translationStatusKey", source);
        Assert.Contains("GetConfiguredEngineDisplayName", source);
        Assert.Contains("EngineDisplayNameConverter", xaml);
        Assert.Contains("Models.BuiltIn.OllamaLocal", engineNames);
    }

    [Fact]
    public void Main_window_contains_only_product_settings_not_diagnostics_or_low_level_capture_tuning()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml.cs"));

        Assert.DoesNotContain("DiagnosticsTab", xaml);
        Assert.DoesNotContain("LlmOutputDiagnosticsBox", xaml);
        Assert.DoesNotContain("DiagnosticHotkeyBox", xaml);
        Assert.DoesNotContain("UiaDeepTimeoutBox", xaml);
        Assert.DoesNotContain("ClipboardTimeoutBox", xaml);
        Assert.DoesNotContain("DiagnosticClipboardTimeoutBox", xaml);
        Assert.DoesNotContain("ClipboardPreferredStatusText", xaml);
        Assert.DoesNotContain("RunTextCapture", source);
        Assert.DoesNotContain("TextCaptureDiagnosticsRequested", source);
        Assert.DoesNotContain("TextCaptureStressDiagnosticsRequested", source);
        Assert.DoesNotContain("DiagnosticHotkey", source);
        Assert.DoesNotContain("LlmOutputDiagnosticsBox", source);
        Assert.DoesNotContain("UiaDeepTimeoutBox", source);
        Assert.DoesNotContain("BallBehaviorSelector", xaml);
        Assert.DoesNotContain("BallBehaviorSelector", source);
        Assert.Contains("{DynamicResource Settings.Language.MainLanguageNote}", xaml);
        Assert.Contains("FontSize=\"11\"", xaml);
        Assert.Contains("_configManager.LastLoadWarningCode", source);
        Assert.Contains("LocalizeError", source);
    }

    [Fact]
    public void Model_settings_support_deleting_the_selected_model_configuration()
    {
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml"));
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml.cs"));

        Assert.Contains("Content=\"{DynamicResource Settings.Models.Delete}\"", xaml);
        Assert.Contains("Click=\"DeleteEngine_Click\"", xaml);
        Assert.Contains("x:Name=\"DeleteEngineButton\"", xaml);
        Assert.Contains("private void DeleteEngine_Click", source);
        Assert.Contains("ModelConfigurationEditor.TryDeleteEngine", source);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate FlowLing repository root.");
    }
}
