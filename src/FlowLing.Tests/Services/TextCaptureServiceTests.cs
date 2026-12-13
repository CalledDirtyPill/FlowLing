using FlowLing.Core.Services;
using FlowLing.Core.Models;
using System.Reflection;
using Xunit;

namespace FlowLing.Tests.Services;

public class TextCaptureServiceTests
{
    [Fact]
    public void FastUiaResponse_DistinguishesAuthoritativeEmptyFromIndeterminateMiss()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "FlowLing.Core", "Services", "TextCaptureService.cs"));

        Assert.Contains("UiaSelectionState.AuthoritativeEmpty", source);
        Assert.Contains("UiaProbeOutcome.Empty", source);
        Assert.Contains("RouteStatus = \"DirectEmpty\"", source);
        Assert.Contains("ReplayCachedRoute", source);
        Assert.Contains("routes.TryGetDirectRoute(routeKey", source);
        Assert.Contains("selection is null", source);
        Assert.Contains("Outcome = UiaProbeOutcome.Failed", source);
    }

    [Fact]
    public void SelectionPolling_ObservesInputBeforeCaptureBusyGuard()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "FlowLing.App", "App.xaml.cs"));
        var pollSelection = MethodBlock(
            app,
            "private async Task PollSelection()",
            "private static bool IsCurrentProcessWindow");

        Assert.True(
            pollSelection.IndexOf("_selectionActivityGate.Observe", StringComparison.Ordinal) <
            pollSelection.IndexOf("if (_isPollingSelection) return;", StringComparison.Ordinal));
        Assert.Contains("_selectionCaptureCoordinator.CaptureAsync", pollSelection);
    }

    [Fact]
    public void SelectionPolling_AppliesOnlyTerminalStructuredOutcomes()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "FlowLing.App", "App.xaml.cs"));
        var pollSelection = MethodBlock(
            app,
            "private async Task PollSelection()",
            "private static bool IsCurrentProcessWindow");

        Assert.Contains("SelectionCaptureOutcome.Selected", pollSelection);
        Assert.Contains("SelectionCaptureOutcome.AuthoritativeEmpty", pollSelection);
        Assert.Contains("ClearCurrentSelection();", pollSelection);
        Assert.DoesNotContain("RunDeferredSelectionVerificationLoop", pollSelection);
    }

    [Fact]
    public void Constructor_DefaultEnablesClipboardFallback()
    {
        var service = new TextCaptureService();
        Assert.NotNull(service);
    }

    [Fact]
    public void Constructor_DisabledClipboard_Succeeds()
    {
        var service = new TextCaptureService(clipboardFallbackEnabled: false);
        Assert.NotNull(service);
    }

    [Fact]
    public void GetSelectedText_NoForegroundWindow_ReturnsEmpty()
    {
        var service = new TextCaptureService();
        var text = service.GetSelectedText();
        Assert.NotNull(text);
    }

    [Fact]
    public void GetSelectedTextWithoutClipboard_ReturnsNonNull()
    {
        var service = new TextCaptureService();
        var text = service.GetSelectedTextWithoutClipboard();
        Assert.NotNull(text);
    }

    [Fact]
    public void Constructor_FloorsClipboardTimeoutsForSlowTargets()
    {
        var service = new TextCaptureService(config: new TextCaptureConfig
        {
            ClipboardTimeoutMs = 300,
            DiagnosticClipboardTimeoutMs = 500
        });

        Assert.Equal(1000, GetPrivateInt(service, "_clipboardTimeoutMs"));
        Assert.Equal(1200, GetPrivateInt(service, "_diagnosticClipboardTimeoutMs"));
    }

    [Fact]
    public void ClipboardOperationTimeout_IncludesScanCodeRetryAndLateCopyGrace()
    {
        var method = typeof(TextCaptureService).GetMethod(
            "GetClipboardOperationTimeout",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);

        var timeout = (int)method.Invoke(null, new object[] { 1200 })!;

        Assert.Equal(5900, timeout);
    }

    [Fact]
    public void ClipboardFallback_DoesNotSendWindowCopyMessageBeforeKeyboardCopy()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));

        Assert.DoesNotContain("SendWmCopyCommand(copyTargetHwnd)", source);
        Assert.DoesNotContain("WaitForClipboardAfterWmCopy", source);
    }

    [Fact]
    public void ClipboardFallback_WaitsForClipboardSequenceBeforeReadingText()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs")) + ReadClipboardCaptureSource();

        Assert.Contains("GetClipboardSequenceNumber", source);
        Assert.Contains("bool WaitForChange(int timeoutMs)", source);
        Assert.Contains("port.GetSequenceNumber()", source);
        Assert.DoesNotContain("TryWaitForClipboardText", source);
    }

    [Fact]
    public void ClipboardFallback_ReportsProgressWhenStaThreadTimesOut()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));

        Assert.Contains("ClipboardProbeProgress", source);
        Assert.Contains("LastStage", source);
        Assert.Contains("progress.SnapshotTimings()", source);
    }

    [Fact]
    public void ClipboardFallback_DoesNotBlockCaptureResultOnClipboardRestore()
    {
        var source = ReadClipboardCaptureSource();
        var flow = MethodBlock(source, "internal static CaptureProbeResult CaptureSelectionViaClipboard", "private sealed class SystemClipboardPort");

        // The capture only schedules the restore; it runs after the caller has its result.
        Assert.Contains("restoreQueue.Schedule(", flow);
        Assert.DoesNotContain("port.Restore(", flow);
        Assert.DoesNotContain("ClearClipboardWithRetry();", source);
    }

    [Fact]
    public void ClipboardFallback_SerializesRestoreWithTheNextCaptureOnTheClipboardSta()
    {
        var source = ReadClipboardCaptureSource();
        var flow = MethodBlock(source, "internal static CaptureProbeResult CaptureSelectionViaClipboard", "private sealed class SystemClipboardPort");
        var entry = MethodBlock(source, "private static CaptureProbeResult GetSelectedTextViaClipboardResultOnCurrentThread", "internal static CaptureProbeResult CaptureSelectionViaClipboard");

        Assert.Contains("restoreQueue.Flush();", flow);
        Assert.True(
            flow.IndexOf("restoreQueue.Flush();", StringComparison.Ordinal) <
            flow.IndexOf("port.CreateSnapshot()", StringComparison.Ordinal),
            "A capture must finish the previous restore before taking its own snapshot.");
        Assert.Contains("_clipboardSta.RunAsync", entry);
        Assert.DoesNotContain("new Thread", source[source.IndexOf("internal sealed class ClipboardRestoreQueue", StringComparison.Ordinal)..]);
    }

    private static string ReadClipboardCaptureSource() =>
        File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "FlowLing.Core", "Services", "TextCaptureService.Clipboard.cs"));

    [Fact]
    public void TextCapture_SkipsAllFlowLingOwnedForegroundWindows()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));
        var diagnostics = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "CaptureDiagnostics.cs"));

        Assert.Contains("internal static bool IsOwnProcessWindow", source);
        Assert.Contains("GetWindowThreadProcessId(hwnd, out var processId)", source);
        Assert.Contains("processId == Environment.ProcessId", source);
        Assert.Contains("当前前台窗口是 FlowLing 自身窗口", diagnostics);
    }

    [Fact]
    public void TextCaptureStressReport_IncludesResourceLeakSignals()
    {
        var report = new TextCaptureStressReport
        {
            IterationsRequested = 10,
            IterationsCompleted = 10,
            Before = new ResourceSnapshot
            {
                PrivateMemoryBytes = 10 * 1024 * 1024,
                ThreadCount = 20,
                HandleCount = 100,
                UiaWorkerProcessCount = 1,
                UiaWorkerRequestCount = 10
            },
            After = new ResourceSnapshot
            {
                PrivateMemoryBytes = 12 * 1024 * 1024,
                ThreadCount = 21,
                HandleCount = 105,
                UiaWorkerProcessCount = 1,
                UiaWorkerRequestCount = 12
            },
            Peak = new ResourceSnapshot
            {
                PrivateMemoryBytes = 13 * 1024 * 1024,
                ThreadCount = 22,
                HandleCount = 106,
                UiaWorkerProcessCount = 1,
                UiaWorkerRequestCount = 12
            }
        };

        var text = report.ToReport();

        Assert.Contains("FlowLing Text Capture Stress Diagnostics", text);
        Assert.Contains("Resource Delta:", text);
        Assert.Contains("PrivateMemory:", text);
        Assert.Contains("Threads:", text);
        Assert.Contains("Handles:", text);
        Assert.Contains("UiaWorkerProcesses:", text);
        Assert.Contains("UiaWorkerRequests: 12", text);
        Assert.Contains("Resource Delta:", text);
        Assert.Contains("UiaWorkerRequests: 2", text[text.IndexOf("Resource Delta:", StringComparison.Ordinal)..]);
        Assert.Contains("Elapsed Buckets:", text);
        Assert.Contains("Slowest Iteration:", text);
        Assert.Contains("Clipboard Stage Summary:", text);
        Assert.Contains("Worker Processes:", text);
        Assert.Contains("Main Process:", text);
        Assert.Contains("ClipboardQueueLength:", text);
        Assert.Contains("ClipboardRestoreQueueLength:", text);
    }

    [Fact]
    public void BackgroundResourceMonitorReport_IncludesLeakSignalsAndWarnings()
    {
        var report = new BackgroundResourceMonitorReport
        {
            SamplesRequested = 3,
            SamplesCompleted = 3,
            DurationMs = 2000,
            First = new ResourceSnapshot
            {
                PrivateMemoryBytes = 10 * 1024 * 1024,
                ThreadCount = 20,
                HandleCount = 100,
                TotalProcessorTimeMs = 100,
                UiaWorkerTotalProcessorTimeMs = 20,
                UiaWorkerRequestCount = 10,
                MainProcess = new MainProcessSnapshot { SelectionPollTicks = 10 }
            },
            Last = new ResourceSnapshot
            {
                PrivateMemoryBytes = 48 * 1024 * 1024,
                ThreadCount = 25,
                HandleCount = 260,
                TotalProcessorTimeMs = 350,
                UiaWorkerTotalProcessorTimeMs = 70,
                UiaWorkerRequestCount = 12,
                PeakCpuPercent = 12.5,
                PeakUiaWorkerCpuPercent = 3.5,
                MainProcess = new MainProcessSnapshot { SelectionPollTicks = 40 }
            },
            AfterGc = new ResourceSnapshot
            {
                PrivateMemoryBytes = 20 * 1024 * 1024,
                ThreadCount = 21,
                HandleCount = 120,
                TotalProcessorTimeMs = 360,
                UiaWorkerTotalProcessorTimeMs = 70,
                UiaWorkerRequestCount = 13
            },
            Peak = new ResourceSnapshot
            {
                PrivateMemoryBytes = 48 * 1024 * 1024,
                ThreadCount = 25,
                HandleCount = 260,
                PeakCpuPercent = 12.5,
                PeakUiaWorkerCpuPercent = 3.5,
                UiaWorkerRequestCount = 12
            },
            Warnings =
            [
                "Private memory increased by more than 32 MB during background monitoring.",
                "Handle count increased by 160 during background monitoring."
            ]
        };

        var text = report.ToReport();

        Assert.Contains("FlowLing Background Resource Monitor", text);
        Assert.Contains("SamplesRequested: 3", text);
        Assert.Contains("Duration: 2000ms", text);
        Assert.Contains("Resource Delta:", text);
        Assert.Contains("AfterGc:", text);
        Assert.Contains("Post-GC Delta:", text);
        Assert.Contains("CpuTime:", text);
        Assert.Contains("UiaWorkerCpuTime:", text);
                Assert.Contains("PeakCpuPercent:", text);
        Assert.Contains("PeakUiaWorkerCpuPercent:", text);
        Assert.Contains("SelectionPollTicks:", text);
        Assert.Contains("SelectionPollTicksDelta: 30", text);
        Assert.Contains("UiaWorkerRequests: 12", text);
        Assert.Contains("Resource Delta:", text);
        Assert.Contains("UiaWorkerRequests: 2", text[text.IndexOf("Resource Delta:", StringComparison.Ordinal)..]);
        Assert.Contains("Post-GC Delta:", text);
        Assert.Contains("UiaWorkerRequests: 3", text[text.IndexOf("Post-GC Delta:", StringComparison.Ordinal)..]);
        Assert.Contains("Warnings:", text);
        Assert.Contains("Private memory increased", text);
        Assert.Contains("Handle count increased", text);
    }

    [Fact]
    public void TextCaptureService_ExposesStressTestRunner()
    {
        var method = typeof(TextCaptureService).GetMethod("RunStressTest");

        Assert.NotNull(method);
        Assert.Equal(typeof(TextCaptureStressReport), method!.ReturnType);
    }

    [Fact]
    public void TextCaptureService_ExposesBackgroundResourceMonitor()
    {
        var method = typeof(TextCaptureService).GetMethod("RunBackgroundResourceMonitor");

        Assert.NotNull(method);
        Assert.Equal(typeof(BackgroundResourceMonitorReport), method!.ReturnType);
    }

    [Fact]
    public void App_WarmsUpUiaWorkersAfterStartup()
    {
        var root = FindRepositoryRoot();
        var app = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var service = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));
        var workerClient = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.Core",
            "Services",
            "UiaWorkerClient.cs"));

        Assert.Contains("WarmUpUiaWorkersAsync", service);
        Assert.Contains("public void Start()", workerClient);
        Assert.Contains("TimeSpan.FromHours(8)", workerClient);
        Assert.Contains("_textCaptureService.WarmUpUiaWorkersAsync(timeoutMs: 3000)", app);
        Assert.DoesNotContain(".GetAwaiter().GetResult();", app);
        Assert.DoesNotContain("RecordForegroundCaptureForPreference(TextCaptureSource.None)", app);
    }

    [Fact]
    public void TextCaptureService_RoutesAndAggregatesThroughDualWorkerPool()
    {
        var root = FindRepositoryRoot();
        var service = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "TextCaptureService.cs"));
        var app = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.App", "App.xaml.cs"));
        var workerProgram = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.UiaWorker", "Program.cs"));
        var workerPool = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "UiaWorkerPool.cs"));
        var diagnostics = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "CaptureDiagnostics.cs"));

        Assert.Contains("internal static readonly UiaWorkerPool UiaWorkers = new();", service);
        Assert.DoesNotContain("private static readonly UiaWorkerClient UiaWorker = new();", service);
        Assert.Contains("UiaWorkers.CaptureAsync(", service);
        Assert.Contains("UiaWorkers.StartFast();", service);
        Assert.Contains("UiaWorkers.StartDeep();", service);
        Assert.Contains("UiaWorkers.CaptureFastWarmupAsync(timeoutMs)", service);
        Assert.Contains("UiaWorkers.CaptureDeepWarmupAsync(timeoutMs)", service);
        Assert.Contains("_fast.WarmUpAsync(timeoutMs)", workerPool);
        Assert.Contains("_deep.WarmUpAsync(timeoutMs)", workerPool);
        Assert.Contains("WarmUpUiAutomationForWorker", workerProgram);
        Assert.Contains("AutomationElement.RootElement", service);
        Assert.Contains("UiaWorkers.Dispose();", service);
        Assert.Contains("UiaWorkerRequestCount = TextCaptureService.UiaWorkers.RequestCount", diagnostics);
        Assert.Contains("UiaWorkerTimeoutCount = TextCaptureService.UiaWorkers.TimeoutCount", diagnostics);
        Assert.Contains("WarmUpUiaWorkersAsync", service);
        Assert.Contains("_textCaptureService.WarmUpUiaWorkersAsync(timeoutMs: 3000)", app);
    }

    [Fact]
    public void ResourceDiagnostics_AllowsOneFastAndOneDeepWorkerProcess()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src", "FlowLing.Core", "Services", "CaptureDiagnostics.cs"));

        Assert.Contains("UiaWorkerProcessCount > 2", source);
        Assert.Contains("expected at most 2 (Fast + Deep)", source);
        Assert.DoesNotContain("UiaWorkerProcessCount > 1", source);
        Assert.DoesNotContain("expected at most 1", source);
        Assert.Contains("GetProcessesByName(\"FlowLing.UiaWorker.Fast\")", source);
        Assert.Contains("GetProcessesByName(\"FlowLing.UiaWorker.Deep\")", source);
        Assert.DoesNotContain("GetProcessesByName(\"FlowLing.UiaWorker\")", source);
    }

    [Fact]
    public void App_DoesNotSetEventSourceEtwEnvironmentVariableAfterStartup()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));

        Assert.DoesNotContain("ModuleInitializer", source);
        Assert.DoesNotContain("DOTNET_EventSourceEnableETWSupport", source);
    }

    [Fact]
    public void HandleTypeDiagnostics_DoNotSpawnThreadPoolTasksForNtQueryObject()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "CaptureDiagnostics.cs"));
        var handleDiagnostics = source[
            source.IndexOf("internal static Dictionary<string, int> EnumerateHandleTypeCounts", StringComparison.Ordinal)..];

        Assert.DoesNotContain("ResolveHandleTypeName", handleDiagnostics);
        Assert.DoesNotContain("Task.Run", handleDiagnostics);
        Assert.DoesNotContain("HandleTypeResolveTimeoutMs", handleDiagnostics);
    }

    [Fact]
    public void ClipboardStaRunAsync_UsesAsynchronousContinuations()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));
        var runAsync = MethodBlock(source, "public Task<T> RunAsync<T>", "public T Run<T>");

        Assert.Contains("TaskCreationOptions.RunContinuationsAsynchronously", runAsync);
    }

    [Fact]
    public void ClipboardFallback_LearnsScanCodePreferredProcessOnlyAfterVirtualKeyTimeout()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs")) + ReadClipboardCaptureSource();
        var diagnostics = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "CaptureDiagnostics.cs"));

        Assert.Contains("_scanCodePreferredProcesses", source);
        Assert.Contains("IsScanCodePreferredForegroundProcess", source);
        Assert.Contains("RecordScanCodePreferredForegroundProcess", source);
        Assert.Contains("ClearScanCodePreferredForegroundProcess", source);
        Assert.Contains("WaitForClipboardAfterScanCode", source);
        Assert.Contains("virtualKeyWait is null && scanCodeWait is { } scanCodeWaitMs", source);
        Assert.Contains("scanCodeWaitMs < 100", source);
        Assert.Contains("preferScanCodeFirst", source);
        Assert.Contains("GetSelectedTextViaClipboardResult(", diagnostics);
        Assert.Contains("IsScanCodePreferredForegroundProcess()", diagnostics);
        Assert.DoesNotContain("SendCopyScanCodeCommand();\r\n                    SendCopyCommand();", source);
    }

    [Fact]
    public void DiagnosticsWindow_ExposesStressTestButton()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "Windows",
            "TextCaptureDiagnosticsWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "Windows",
            "TextCaptureDiagnosticsWindow.xaml.cs"));

        Assert.Contains("StressButton", xaml);
        Assert.Contains("StressButton_Click", xaml);
        Assert.Contains("MonitorButton", xaml);
        Assert.Contains("MonitorButton_Click", xaml);
        Assert.Contains("RunStressTest", code);
        Assert.Contains("RunBackgroundResourceMonitor", code);
        Assert.Contains("TextCaptureStressReport", code);
        Assert.Contains("BackgroundResourceMonitorReport", code);
        Assert.Contains("Task.Delay(TimeSpan.FromSeconds(5))", code);
        Assert.Contains("MainProcessSampler", code);
        Assert.Contains("Application.Current.Windows", code);
        Assert.Contains("Hide();", code);
    }

    [Fact]
    public void MainWindow_ExcludesDiagnosticsWhileAppRetainsEnvironmentGatedDiagnosticEntry()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "Windows",
            "MainWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "Windows",
            "MainWindow.xaml.cs"));
        var app = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "App.xaml.cs"));

        Assert.DoesNotContain("DiagnosticsTab", xaml);
        Assert.DoesNotContain("DiagnosticHotkeyBox", xaml);
        Assert.DoesNotContain("TextCaptureDiagnosticsRequested", code);
        Assert.DoesNotContain("TextCaptureStressDiagnosticsRequested", code);
        Assert.Contains("if (AppFeatureFlags.DiagnosticsEnabled)", app);
        Assert.Contains("RegisterDiagnosticHotkey(_config.Hotkey.TextCaptureDiagnostics)", app);
    }

    [Fact]
    public void MainWindow_DisplaysTranslationAsPlainText()
    {
        var root = FindRepositoryRoot();
        var xaml = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "Windows",
            "MainWindow.xaml"));
        var code = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "Windows",
            "MainWindow.xaml.cs"));

        Assert.Contains("x:Name=\"OutputTextBox\"", xaml);
        Assert.Contains("IsReadOnly=\"True\"", xaml);
        Assert.DoesNotContain("FlowDocumentScrollViewer x:Name=\"OutputViewer\"", xaml);
        Assert.DoesNotContain("MarkdownToFlowDocumentConverter.Convert", code);
        Assert.DoesNotContain("OutputViewer.Document", code);
    }

    [Fact]
    public void MainWindow_UsesUserFacingModelLanguage()
    {
        var xaml = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "Windows",
            "MainWindow.xaml"));

        Assert.Contains("{DynamicResource MainPanel.EngineForRequest}", xaml);
        Assert.Contains("{DynamicResource Settings.Language.DefaultTarget}", xaml);
        Assert.Contains("{DynamicResource Settings.Language.ReverseTarget}", xaml);
        Assert.Contains("{DynamicResource Settings.Models.Default}", xaml);
        Assert.Contains("{DynamicResource Settings.Models.List}", xaml);
        Assert.Contains("{DynamicResource Settings.Models.Add}", xaml);
        Assert.Contains("{DynamicResource Settings.Models.Configuration}", xaml);
        // The "local model" switch selected Ollama's native API and broke llama.cpp / LM Studio; it is gone.
        Assert.DoesNotContain("Settings.Models.Local}", xaml);
        Assert.DoesNotContain("默认引擎", xaml);
        Assert.DoesNotContain("引擎列表", xaml);
        Assert.DoesNotContain("添加引擎", xaml);
        Assert.DoesNotContain("引擎配置", xaml);
        Assert.DoesNotContain("本地引擎", xaml);
    }

    [Fact]
    public void LauncherPackage_UsesDedicatedUiaWorkerExecutableOnly()
    {
        var root = FindRepositoryRoot();
        var appProject = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.App",
            "FlowLing.App.csproj"));
        var workerClient = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.Core",
            "Services",
            "UiaWorkerClient.cs"));

        Assert.DoesNotContain("StartupObject", appProject);
        Assert.DoesNotContain("AppendUiaWorkerTrailer", appProject);
        Assert.DoesNotContain("PublishUiaWorkerForEmbed", appProject);
        Assert.DoesNotContain("EmbedUiaWorker", appProject);
        Assert.Contains("FlowLing.UiaWorker.csproj", appProject);
        Assert.Contains("FlowLing.UiaWorker.exe", workerClient);
        Assert.DoesNotContain("Environment.ProcessPath", workerClient);
        Assert.DoesNotContain("--uia-worker", workerClient);
        Assert.DoesNotContain("TryExtractTrailerWorker", workerClient);
    }

    [Fact]
    public void DualWorkerPackage_UsesRoleNamedExecutables()
    {
        var root = FindRepositoryRoot();
        var appProject = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.App", "FlowLing.App.csproj"));
        var workerClient = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "UiaWorkerClient.cs"));

        Assert.Contains("FlowLing.UiaWorker.Fast.exe", appProject);
        Assert.Contains("FlowLing.UiaWorker.Deep.exe", appProject);
        Assert.Contains("FlowLing.UiaWorker.Fast.exe", workerClient);
        Assert.Contains("FlowLing.UiaWorker.Deep.exe", workerClient);
        Assert.Contains("ResolveWorkerPath(role)", workerClient);
    }

    [Fact]
    public void AppBuild_DoesNotGateUiaWorkerBuildCopyOnPublishDir()
    {
        var appProject = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "FlowLing.App.csproj"));

        Assert.Contains("FlowLing.UiaWorker.csproj", appProject);
        Assert.Contains("CopyUiaWorkerOutput", appProject);
        Assert.DoesNotContain("Condition=\"'$(PublishDir)' == ''\"", appProject);
    }

    [Fact]
    public void Packaging_UsesNativeLauncherWithAppSubdirectory()
    {
        var root = FindRepositoryRoot();
        var launcherProject = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.Launcher",
            "FlowLing.Launcher.csproj"));
        var launcherProgram = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.Launcher",
            "Program.cs"));
        var standard = File.ReadAllText(Path.Combine(
            root,
            "docs",
            "release",
            "packaging-standard.md"));

        Assert.Contains("<AssemblyName>FlowLing</AssemblyName>", launcherProject);
        Assert.Contains("<PublishAot>true</PublishAot>", launcherProject);
        Assert.Contains("app", launcherProgram);
        Assert.Contains("FlowLing.App.exe", launcherProgram);
        Assert.Contains("FlowLing.exe", standard);
        Assert.Contains("app/", standard);
    }

    [Fact]
    public void Packaging_GatesOnEveryCommunityUiCulture()
    {
        var script = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "tools",
            "publish-community-rc.ps1"));

        Assert.Contains("supportedUiCultures", script, StringComparison.OrdinalIgnoreCase);
        foreach (var culture in new[]
                 {
                     "zh-CN", "zh-TW", "en-US", "es-ES", "pt-BR", "ru-RU",
                     "fr-FR", "de-DE", "ja-JP", "ko-KR", "it-IT"
                 })
        {
            Assert.Contains(culture, script);
        }
        Assert.Contains("Strings.$culture.xaml", script);
        Assert.Contains("supportedUiCultures = $supportedUiCultures", script);
    }

    [Fact]
    public void ClipboardFallback_WaitsForHotkeyModifiersBeforeSendingCopy()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs")) + ReadClipboardCaptureSource();

        Assert.Contains("WaitForModifierKeysReleased", source);
        Assert.Contains("GetAsyncKeyState", source);
        var flow = MethodBlock(source, "internal static CaptureProbeResult CaptureSelectionViaClipboard", "private sealed class SystemClipboardPort");
        Assert.True(
            flow.IndexOf("port.WaitForModifierKeysReleased", StringComparison.Ordinal) <
            flow.IndexOf("port.SendCopy,", StringComparison.Ordinal));
    }

    [Fact]
    public void ResourceSnapshot_CopyAndMergePaths_PreserveUiaWorkerRequestCount()
    {
        var withCpuPercent = typeof(CaptureDiagnostics).GetMethod(
            "WithCpuPercent",
            BindingFlags.Static | BindingFlags.NonPublic);
        var maxResourceSnapshot = typeof(CaptureDiagnostics).GetMethod(
            "MaxResourceSnapshot",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(withCpuPercent);
        Assert.NotNull(maxResourceSnapshot);

        var previous = new ResourceSnapshot { UiaWorkerRequestCount = 10 };
        var current = new ResourceSnapshot { UiaWorkerRequestCount = 12 };
        var copied = (ResourceSnapshot)withCpuPercent!.Invoke(null, [current, previous, 1000L])!;
        var merged = (ResourceSnapshot)maxResourceSnapshot!.Invoke(
            null,
            [new ResourceSnapshot { UiaWorkerRequestCount = 12 }, new ResourceSnapshot { UiaWorkerRequestCount = 10 }])!;

        Assert.Equal(12, copied.UiaWorkerRequestCount);
        Assert.Equal(12, merged.UiaWorkerRequestCount);
    }

    [Fact]
    public void UiaBackgroundPolling_IsGatedByRecentInputActivity()
    {
        var root = FindRepositoryRoot();
        var app = File.ReadAllText(Path.Combine(root, "src", "FlowLing.App", "App.xaml.cs"));
        var nativeMethods = File.ReadAllText(Path.Combine(
            root,
            "src",
            "FlowLing.Core",
            "Services",
            "Interop",
            "NativeMethods.cs"));

        Assert.Contains("SelectionPollingActivityGate", app);
        Assert.Contains("NativeMethods.TryGetLastInputTick(out var inputTick)", app);
        Assert.Contains("if (!pollDecision.ShouldRunFast)", app);
        Assert.Contains("pollDecision.ShouldScheduleDeep", app);
        Assert.DoesNotContain("BoundedSelectionVerifyCadence", app);
        Assert.Contains("GetLastInputInfo", nativeMethods);

        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");
        var tryGetLastInputTick = pollSelection.IndexOf(
            "if (!NativeMethods.TryGetLastInputTick(out var inputTick)) return;",
            StringComparison.Ordinal);
        var observe = pollSelection.IndexOf("_selectionActivityGate.Observe", StringComparison.Ordinal);
        var fastGate = pollSelection.IndexOf("if (!pollDecision.ShouldRunFast)", StringComparison.Ordinal);
        var currentProcessGate = pollSelection.IndexOf("IsCurrentProcessWindow(foregroundHwnd)", StringComparison.Ordinal);
        var busyGate = pollSelection.IndexOf("if (_isPollingSelection) return;", StringComparison.Ordinal);
        var fastCapture = pollSelection.IndexOf("_selectionCaptureCoordinator.CaptureAsync", StringComparison.Ordinal);

        Assert.True(tryGetLastInputTick >= 0);
        Assert.True(tryGetLastInputTick < observe);
        Assert.True(observe < fastGate);
        Assert.True(fastGate < currentProcessGate);
        Assert.True(currentProcessGate < busyGate);
        Assert.True(busyGate < fastCapture);
        Assert.DoesNotContain("Environment.TickCount", nativeMethods);
    }

    [Fact]
    public void SelectionInputObservation_IsFrequentButUiaRemainsGateControlled()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "FlowLing.App", "App.xaml.cs"));
        var pollSelection = MethodBlock(
            app,
            "private async Task PollSelection()",
            "private static bool IsCurrentProcessWindow");

        Assert.Contains("InputObservationIntervalMs = 40", app);
        Assert.Contains("Interval = TimeSpan.FromMilliseconds(InputObservationIntervalMs)", app);
        Assert.DoesNotContain("SelectionPollIntervalMs", app);
        Assert.Contains("if (!pollDecision.ShouldRunFast) return;", pollSelection);
        Assert.True(
            pollSelection.IndexOf("_selectionActivityGate.Observe", StringComparison.Ordinal) <
            pollSelection.IndexOf("_selectionCaptureCoordinator.CaptureAsync", StringComparison.Ordinal));
    }

    [Fact]
    public void UiaBackgroundPolling_ActivatesGateWhenPollingStartsOrResumes()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var translationModeHandler = app[
            app.IndexOf("_hotkeyService.TranslationModeChanged", StringComparison.Ordinal)..
            app.IndexOf("if (_config.Ball.StartEnabled)", StringComparison.Ordinal)];
        var pauseMethod = MethodBlock(
            app,
            "private async Task RunWithSelectionPollingPaused(Func<Task> action)",
            "public MainProcessSnapshot CreateMainProcessSnapshot");

        Assert.Contains("_selectionActivityGate.Activate(Environment.TickCount64)", translationModeHandler);
        Assert.Contains("_selectionActivityGate.Activate(Environment.TickCount64)", pauseMethod);
    }

    [Fact]
    public void UiaBackgroundPolling_UsesFastSearchBeforeDeferredDeepVerification()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");

        Assert.Contains("_selectionCaptureCoordinator.CaptureAsync", pollSelection);
        Assert.Contains("useDeepSearch: false", pollSelection);
        Assert.Contains("useDeepSearch: true", pollSelection);
        Assert.Contains("allowDeep: pollDecision.ShouldScheduleDeep", pollSelection);
        Assert.DoesNotContain("ShouldUseDeepSelectionSearch", app);
    }

    [Fact]
    public void UiaBackgroundPolling_DeferredVerificationIsDebouncedSerializedAndCancelable()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pauseMethod = MethodBlock(
            app,
            "private async Task RunWithSelectionPollingPaused(Func<Task> action)",
            "public MainProcessSnapshot CreateMainProcessSnapshot");
        var exitMethod = MethodBlock(
            app,
            "protected override void OnExit(ExitEventArgs e)",
            "[DllImport(\"user32.dll\")]");

        Assert.Contains("SelectionCaptureCoordinator", app);
        Assert.DoesNotContain("DeferredSelectionVerificationDelayMs", app);
        Assert.DoesNotContain("_deferredSelectionVerificationGate", app);
        Assert.DoesNotContain("_isRunningDeferredSelectionVerification", app);
        Assert.Contains("_selectionActivityGate.Invalidate();", pauseMethod);
        Assert.Contains("_selectionActivityGate.Invalidate();", exitMethod);

        var translationModeHandler = app[
            app.IndexOf("_hotkeyService.TranslationModeChanged", StringComparison.Ordinal)..
            app.IndexOf("if (_config.Ball.StartEnabled)", StringComparison.Ordinal)];
        Assert.Contains("_selectionActivityGate.Invalidate();", translationModeHandler);
        Assert.DoesNotContain("RunDeferredSelectionVerificationLoop", app);
    }

    [Fact]
    public void DeferredDeepVerification_DoesNotTreatWorkerFailureAsEmptySelection()
    {
        var root = FindRepositoryRoot();
        var app = File.ReadAllText(Path.Combine(root, "src", "FlowLing.App", "App.xaml.cs"));
        var service = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "TextCaptureService.cs"));
        var coordinator = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "SelectionCaptureCoordinator.cs"));

        Assert.Contains("!string.IsNullOrWhiteSpace(response.Error)", coordinator);
        Assert.Contains("SelectionCaptureOutcome.Indeterminate", coordinator);
        Assert.Contains("SelectionCaptureOutcome.AuthoritativeEmpty", app);
        Assert.Contains("GetSelectedTextResponseWithoutClipboardAsync", service);
    }

    [Fact]
    public void DeferredDeepVerification_InputChangeCompletesOnlyObservedGeneration()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "src", "FlowLing.App", "App.xaml.cs"));
        var refreshMethod = MethodBlock(
            app,
            "private bool IsCurrentSelectionObservation",
            "private static bool IsCurrentProcessWindow");

        Assert.Contains("generation != _selectionActivityGate.CurrentGeneration", refreshMethod);
        Assert.Contains("inputTick == expectedInputTick", refreshMethod);
        Assert.Contains("foregroundHwnd == expectedForegroundHwnd", refreshMethod);
    }

    [Fact]
    public void UiaBoundedSearch_PropagatesOffscreenStateWithoutWalkingParentsPerNode()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));
        var boundedSearch = MethodBlock(
            source,
            "private static UiaSearchResult TryCaptureWithBoundedSearch(",
            "private static int[] AppendPath");

        Assert.Contains("bool AncestorOffscreen", boundedSearch);
        // Per-node properties come back with the navigation calls instead of separate cross-process calls.
        Assert.Contains("IsCachedOffscreen(current)", boundedSearch);
        Assert.Contains("request.Add(AutomationElement.IsOffscreenProperty)", boundedSearch);
        Assert.Contains("request.Add(AutomationElement.IsTextPatternAvailableProperty)", boundedSearch);
        Assert.Contains("GetFirstChild(current, request)", boundedSearch);
        Assert.Contains("currentOffscreen", boundedSearch);
        Assert.DoesNotContain("IsElementOffscreen(current)", boundedSearch);
        Assert.DoesNotContain("GetParent(current)", boundedSearch);
    }

    [Fact]
    public void UiaBackgroundPolling_DoesNotClearExistingSelectionBeforeBoundedVerification()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");
        var indeterminateBranch = pollSelection[
            pollSelection.IndexOf("case SelectionCaptureOutcome.Indeterminate:", StringComparison.Ordinal)..
            pollSelection.IndexOf("default:", StringComparison.Ordinal)];

        Assert.DoesNotContain("RequiredEmptyVerificationsBeforeClear()", app);
        Assert.DoesNotContain("ShouldKeepSelectionDuringFastMiss()", pollSelection);
        Assert.DoesNotContain("ClearCurrentSelection();", indeterminateBranch);
    }

    [Fact]
    public void UiaBackgroundPolling_KeepsBallActiveWhenSameSelectionIsStillDetected()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");
        var sameSelectionBranch = pollSelection[pollSelection.IndexOf("if (text == _lastSelectedText)", StringComparison.Ordinal)..pollSelection.IndexOf("SetCurrentSelection(text);", StringComparison.Ordinal)];

        Assert.Contains("_ballWindow.ShowActive();", sameSelectionBranch);
        Assert.Contains("_ballWindow.ShowActive();", sameSelectionBranch);
    }

    [Fact]
    public void UiaBackgroundPolling_DoesNotDowngradeOpenPopupWhenSameSelectionIsDetected()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");
        var sameSelectionBranch = pollSelection[pollSelection.IndexOf("if (text == _lastSelectedText)", StringComparison.Ordinal)..pollSelection.IndexOf("SetCurrentSelection(text);", StringComparison.Ordinal)];

        Assert.Contains("if (!_ballWindow.IsPopupOpen)", sameSelectionBranch);
        Assert.True(
            sameSelectionBranch.IndexOf("if (!_ballWindow.IsPopupOpen)", StringComparison.Ordinal) <
            sameSelectionBranch.IndexOf("_ballWindow.ShowActive();", StringComparison.Ordinal));
    }

    [Fact]
    public void UiaBackgroundPolling_ClearsExistingSelectionOnlyAfterCurrentDeferredDeepMiss()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");
        var emptyBranch = pollSelection[
            pollSelection.IndexOf("case SelectionCaptureOutcome.AuthoritativeEmpty:", StringComparison.Ordinal)..
            pollSelection.IndexOf("case SelectionCaptureOutcome.Indeterminate:", StringComparison.Ordinal)];

        Assert.Contains("ClearCurrentSelection();", emptyBranch);
        Assert.Contains("if (!_ballWindow.IsPopupOpen)", emptyBranch);
    }

    [Fact]
    public void UiaBackgroundPolling_KeepsUncertainApplicationsOutOfDeepMissClearing()
    {
        var app = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.App",
            "App.xaml.cs"));
        var pollSelection = MethodBlock(app, "private async Task PollSelection()", "private static bool IsCurrentProcessWindow");
        var clipboardPreferredBranch = pollSelection[
            pollSelection.IndexOf("if (foregroundClipboardPreferred)", StringComparison.Ordinal)..
            pollSelection.IndexOf("var generation", StringComparison.Ordinal)];

        Assert.Contains("!_ballWindow.IsPopupOpen", clipboardPreferredBranch);
        Assert.Contains("_ballWindow.ShowUncertain();", clipboardPreferredBranch);
        Assert.DoesNotContain("verifiedEmptySelection", clipboardPreferredBranch);
    }

    [Fact]
    public void UiaDeepSearch_IsBoundedAndUsesRouteCache()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));

        Assert.Contains("UiaRouteCache", source);
        Assert.Contains("MaxBoundedUiaVisitedNodes", source);
        Assert.Contains("TryCaptureWithBoundedSearch", source);
        Assert.Contains("VisitedNodeCount", source);
        Assert.DoesNotContain("Condition.TrueCondition", source);
        Assert.DoesNotContain("FindAll(TreeScope.Descendants", source);
        Assert.DoesNotContain("TreeWalker.RawViewWalker", source);
    }

    [Fact]
    public void UiaBoundedRouteCache_UsesHintInsteadOfDirectPathForBoundedSearch()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));

        Assert.Contains("ReplayCachedRoute", source);
        Assert.Contains("FollowChildPath", source);
        Assert.Contains("TryGetBoundedHint", source);
        Assert.Contains("RecordBoundedHintSuccess", source);
        Assert.Contains("RecordDirectSuccess(routeKey, UiaRouteDescriptor.FocusedTextPattern)", source);
        Assert.Contains("parentResult.RouteDescriptor ?? UiaRouteDescriptor.ParentTextPattern", source);
        Assert.DoesNotContain("RecordDirectSuccess(routeKey, boundedResult.RouteDescriptor", source);
    }

    [Fact]
    public void UiaDeepSearch_UsesStableContainerHintBeforeBoundedAnchorHint()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs"));

        Assert.Contains("TryGetStableContainerHint", source);
        Assert.Contains("TryCaptureWithStableContainerHint", source);
        Assert.Contains("RecordBoundedSample", source);
        Assert.True(
            source.IndexOf("TryGetStableContainerHint", StringComparison.Ordinal) <
            source.IndexOf("TryGetBoundedHint", StringComparison.Ordinal));
        Assert.True(
            source.IndexOf("TryCaptureWithStableContainerHint", StringComparison.Ordinal) <
            source.IndexOf("TryCaptureWithBoundedSearch(", StringComparison.Ordinal));
    }

    [Fact]
    public void UiaWorker_UsesRequestScopedRouteHintsAndReturnsLearningResult()
    {
        var root = FindRepositoryRoot();
        var service = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.Core", "Services", "TextCaptureService.cs"));
        var worker = File.ReadAllText(Path.Combine(
            root, "src", "FlowLing.UiaWorker", "Program.cs"));

        Assert.Contains("IReadOnlyList<UiaRouteHintData>? routeHints", service);
        Assert.Contains("UiaRouteCache.FromHints", service);
        Assert.Contains("RouteUpdate = routes.RouteUpdate", service);
        Assert.Contains("FailedHintIdentity = routes.FailedHintIdentity", service);
        Assert.DoesNotContain("static readonly UiaRouteCache UiaRoutes", service);
        Assert.Contains("request.RouteHints", worker);
    }

    [Fact]
    public void ClipboardFallback_RetriesCopyWithScanCodesWhenVirtualKeysDoNotChangeClipboard()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(),
            "src",
            "FlowLing.Core",
            "Services",
            "TextCaptureService.cs")) + ReadClipboardCaptureSource();

        Assert.Contains("SendCopyScanCodeCommand", source);
        Assert.Contains("SendCopyScanCodeCommand", source[source.IndexOf("WaitForClipboard", StringComparison.Ordinal)..]);
        Assert.Contains("WaitForClipboardAfterScanCode", source);
        Assert.Contains("KEYEVENTF_SCANCODE", source);
    }

    private static int GetPrivateInt(TextCaptureService service, string fieldName)
    {
        var field = typeof(TextCaptureService).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return (int)field.GetValue(service)!;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var gitMarker = Path.Combine(directory.FullName, ".git");
            if ((Directory.Exists(gitMarker) || File.Exists(gitMarker)) &&
                File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate FlowLing repository root.");
    }

    private static string MethodBlock(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Could not find {startMarker}.");
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"Could not find {endMarker} after {startMarker}.");
        return source[start..end];
    }
}
