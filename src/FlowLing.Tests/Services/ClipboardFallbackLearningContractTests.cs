using Xunit;

namespace FlowLing.Tests.Services;

public class ClipboardFallbackLearningContractTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void App_routes_active_capture_results_through_threshold_learner()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));

        Assert.Contains("ClipboardPreferenceLearner", source);
        Assert.Contains("RecordCaptureForPreference(foregroundProcessName, capture.Source)", source);
        Assert.DoesNotContain("_clipboardPreferredProcesses", source);
        Assert.DoesNotContain("LearnClipboardPreferredForegroundProcess", source);
        Assert.DoesNotContain("if (usedClipboardFallback)", source);
    }

    [Fact]
    public void Hotkey_diagnostics_do_not_translate_before_collecting_report()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));
        var methodStart = source.IndexOf("private async Task RunHotkeyDiagnostics()", StringComparison.Ordinal);
        Assert.True(methodStart >= 0);
        var methodEnd = source.IndexOf("private void OnCopyRequested", methodStart, StringComparison.Ordinal);
        Assert.True(methodEnd > methodStart);

        var methodBody = source[methodStart..methodEnd];

        Assert.DoesNotContain("TranslateCurrentSelection", methodBody);
        Assert.Contains("RunDiagnostics", methodBody);
    }

    [Fact]
    public void Hover_translation_suppresses_no_text_hint()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));
        var methodStart = source.IndexOf("private async void OnTranslationRequested", StringComparison.Ordinal);
        Assert.True(methodStart >= 0);
        var methodEnd = source.IndexOf("private async Task<string?> TranslateCurrentSelection", methodStart, StringComparison.Ordinal);
        Assert.True(methodEnd > methodStart);

        var methodBody = source[methodStart..methodEnd];

        Assert.Contains("TranslateCurrentSelection", methodBody);
        Assert.Contains("showNoTextHint: false", methodBody);
        Assert.Contains("e.CancellationToken", methodBody);
        Assert.Contains("catch (OperationCanceledException)", methodBody);
    }

    [Fact]
    public void Hover_translation_checks_cancellation_before_showing_async_results()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));
        var methodStart = source.IndexOf("private async Task<string?> TranslateCurrentSelection", StringComparison.Ordinal);
        var methodEnd = source.IndexOf("private bool IsDefaultEngineReady", methodStart, StringComparison.Ordinal);
        Assert.True(methodStart >= 0 && methodEnd > methodStart);
        var methodBody = source[methodStart..methodEnd];

        Assert.Contains("CancellationToken hoverCancellationToken = default", methodBody);
        Assert.Contains("hoverCancellationToken.ThrowIfCancellationRequested();", methodBody);
        Assert.Contains("CreateLinkedTokenSource(hoverCancellationToken)", methodBody);
        Assert.Contains("if (!hoverCancellationToken.IsCancellationRequested)", methodBody);
    }

    [Fact]
    public void Hover_translation_records_successful_capture_without_learning_empty_failures()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));

        Assert.Contains("allowPreferenceLearning", source);
        Assert.Contains("RefreshCurrentText", source);
        Assert.Contains("bool allowPreferenceLearning = true", source);
        Assert.Contains("if (allowPreferenceLearning)", source);
        Assert.Contains("capture.Source != TextCaptureSource.None", source);
        Assert.Contains("RecordCaptureForPreference(foregroundProcessName, capture.Source)", source);
        Assert.DoesNotContain("RecordForegroundCaptureForPreference(capture.Source)", source);
    }

    [Fact]
    public void Copy_request_does_not_capture_or_learn_when_translation_result_is_missing()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));
        var methodStart = source.IndexOf("private void OnCopyRequested", StringComparison.Ordinal);
        Assert.True(methodStart >= 0);
        var methodEnd = source.IndexOf("private async void OnReTranslationRequested", methodStart, StringComparison.Ordinal);
        Assert.True(methodEnd > methodStart);

        var methodBody = source[methodStart..methodEnd];

        Assert.DoesNotContain("TranslateCurrentSelection", methodBody);
        Assert.Contains("L(\"Ball.Hint.NoText\")", methodBody);
        Assert.Contains("BallHintKind.NoText", methodBody);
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
