using System.Diagnostics;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using FlowLing.Core.Models;

namespace FlowLing.Core.Services;

public class TextCaptureService
{
    internal static readonly object ClipboardStaLock = new();
    internal static StaThreadExecutor _clipboardSta = new("FlowLing Clipboard STA");
    internal static StaThreadExecutor _clipboardRestoreSta = new("FlowLing Clipboard Restore STA");
    private static readonly object ScanCodePreferredLock = new();
    private static readonly HashSet<string> _scanCodePreferredProcesses = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly UiaWorkerPool UiaWorkers = new();
    private static readonly UiaRouteHintSession UiaRouteHints = UiaRouteHintSession.CreateDefault();
    private readonly bool _clipboardFallbackEnabled;
    private readonly int _clipboardTimeoutMs;
    private readonly int _diagnosticClipboardTimeoutMs;
    private readonly int _uiaDeepTimeoutMs;
    private const int ClipboardPollIntervalMs = 20;
    private const int ClipboardOperationRetryCount = 8;
    private const int ClipboardRestoreRetryCount = 2;
    private const int ClipboardOperationRetryDelayMs = 25;
    private const int SendInputKeyHoldMs = 20;
    private const int MinimumClipboardTimeoutMs = 1000;
    private const int MinimumDiagnosticClipboardTimeoutMs = 1200;
    internal const int LateClipboardGraceMs = 1500;
    private const int ClipboardOperationOverheadMs = 2000;
    private const int ModifierReleaseWaitMs = 600;
    private const int MaxFastUiaParentDepth = 3;
    private const int MaxBoundedUiaDepth = 4;
    private const int MaxBoundedUiaVisitedNodes = 120;

    public TextCaptureService(bool clipboardFallbackEnabled = true, TextCaptureConfig? config = null)
    {
        _clipboardFallbackEnabled = clipboardFallbackEnabled;
        _clipboardTimeoutMs = NormalizeTimeout(
            config?.ClipboardTimeoutMs,
            fallback: MinimumClipboardTimeoutMs,
            minimum: MinimumClipboardTimeoutMs);
        _diagnosticClipboardTimeoutMs = NormalizeTimeout(
            config?.DiagnosticClipboardTimeoutMs,
            fallback: MinimumDiagnosticClipboardTimeoutMs,
            minimum: MinimumDiagnosticClipboardTimeoutMs);
        _uiaDeepTimeoutMs = NormalizeTimeout(config?.UiaDeepTimeoutMs, fallback: 500);
        CaptureDiagnostics.UiaDeepTimeoutMs = _uiaDeepTimeoutMs;
        CaptureDiagnostics.DiagnosticClipboardTimeoutMs = _diagnosticClipboardTimeoutMs;
        CaptureDiagnostics.ClipboardFallbackEnabled = _clipboardFallbackEnabled;
        CaptureDiagnostics.ClipboardTimeoutMs = _clipboardTimeoutMs;
    }

    public string GetSelectedText()
    {
        return GetSelectedTextResult().Text;
    }

    public TextCaptureResult GetSelectedTextResult()
    {
        return GetSelectedTextResult(allowClipboardFallback: true, useDeepSearch: true);
    }

    public string GetSelectedTextWithoutClipboard()
    {
        return GetSelectedTextWithoutClipboardResult().Text;
    }

    public TextCaptureResult GetSelectedTextWithoutClipboardResult()
    {
        return GetSelectedTextResult(allowClipboardFallback: false, useDeepSearch: true);
    }

    public string GetSelectedTextClipboardOnly()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsOwnProcessWindow(hwnd))
            return "";

        var clipboardText = GetSelectedTextViaClipboard(_clipboardTimeoutMs);
        return string.IsNullOrWhiteSpace(clipboardText) ? "" : clipboardText;
    }

    /// <summary>
    /// Async version that dispatches to the existing clipboard STA thread instead of
    /// wasting a ThreadPool thread that immediately blocks on the STA thread.
    /// </summary>
    public async Task<string> GetSelectedTextClipboardOnlyAsync()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsOwnProcessWindow(hwnd))
            return "";

        try
        {
            return await _clipboardSta.RunAsync(
                () => GetSelectedTextViaClipboard(_clipboardTimeoutMs)
            ).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return "";
        }
    }

    /// <summary>
    /// Async version: tries UIA worker (already async) first, then clipboard STA as fallback.
    /// Avoids the ThreadPool→STA double hop that the sync version incurs via Task.Run.
    /// </summary>
    public async Task<TextCaptureResult> GetSelectedTextResultAsync(
        bool allowClipboardFallback = true, bool useDeepSearch = true)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsOwnProcessWindow(hwnd))
            return TextCaptureResult.Empty;

        // UIA path (already async via worker IPC)
        var uiaReportedNoSelection = false;
        try
        {
            var response = await CaptureViaUiaWorkerAsync(
                hwnd, useDeepSearch,
                useDeepSearch ? _uiaDeepTimeoutMs : Math.Min(_uiaDeepTimeoutMs, 300)
            ).ConfigureAwait(false);
            if (response.Success && !string.IsNullOrWhiteSpace(response.Text))
                return new TextCaptureResult(response.Text, TextCaptureSource.UiAutomation);
            uiaReportedNoSelection = response.SelectionState == UiaSelectionState.AuthoritativeEmpty;
        }
        catch
        {
        }

        var empty = uiaReportedNoSelection
            ? TextCaptureResult.Empty with { UiaReportedNoSelection = true }
            : TextCaptureResult.Empty;

        if (!allowClipboardFallback)
            return empty;

        // Clipboard fallback via STA thread
        if (_clipboardFallbackEnabled)
        {
            try
            {
                var clipboardText = await _clipboardSta.RunAsync(
                    () => GetSelectedTextViaClipboard(_clipboardTimeoutMs)
                ).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(clipboardText))
                    return new TextCaptureResult(clipboardText, TextCaptureSource.Clipboard)
                    {
                        UiaReportedNoSelection = uiaReportedNoSelection
                    };
            }
            catch (ObjectDisposedException)
            {
            }
        }

        return empty;
    }

    public async Task WarmUpUiaWorkersAsync(int timeoutMs = 1000)
    {
        try
        {
            UiaWorkers.StartFast();
            UiaWorkers.StartDeep();
            await Task.WhenAll(
                    UiaWorkers.CaptureFastWarmupAsync(timeoutMs),
                    UiaWorkers.CaptureDeepWarmupAsync(timeoutMs))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FlowLing] Failed to warm UIA workers: {ex.Message}");
        }
    }

    public void StartUiaWorkers()
    {
        try
        {
            UiaWorkers.StartFast();
            UiaWorkers.StartDeep();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FlowLing] Failed to start UIA workers: {ex.Message}");
        }
    }

    public string GetSelectedTextFastWithoutClipboard()
    {
        return GetSelectedTextResult(allowClipboardFallback: false, useDeepSearch: false).Text;
    }

    /// <summary>
    /// Lightweight one-shot probe to check if a window's UIA provider is responsive.
    /// Only does FromHandle + one property read; no tree traversal.
    /// Returns false if the provider hangs or throws (e.g. buggy CEF providers).
    /// </summary>

    public async Task<string> GetSelectedTextWithoutClipboardAsync(bool useDeepSearch = true)
    {
        try
        {
            var response = await GetSelectedTextResponseWithoutClipboardAsync(useDeepSearch)
                .ConfigureAwait(false);
            return response.Success ? response.Text : "";
        }
        catch
        {
            return "";
        }
    }

    public async Task<UiaWorkerResponse> GetSelectedTextResponseWithoutClipboardAsync(
        bool useDeepSearch = true)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero || IsOwnProcessWindow(hwnd))
        {
            return new UiaWorkerResponse
            {
                Error = "No eligible foreground window."
            };
        }

        try
        {
            return await CaptureViaUiaWorkerAsync(
                    hwnd,
                    useDeepSearch,
                    useDeepSearch ? _uiaDeepTimeoutMs : Math.Min(_uiaDeepTimeoutMs, 300))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new UiaWorkerResponse { Error = ex.Message };
        }
    }

    public static string CaptureSelectedTextFromWindowForWorker(IntPtr hwnd, bool useDeepSearch)
    {
        return CaptureSelectedTextResponseFromWindowForWorker(hwnd, useDeepSearch).Text;
    }

    public static UiaWorkerResponse WarmUpUiAutomationForWorker()
    {
        try
        {
            var root = AutomationElement.RootElement;
            if (root == null)
                return new UiaWorkerResponse { Error = "UI Automation root element is unavailable." };

            _ = root.Current.ProcessId;
            return new UiaWorkerResponse
            {
                Success = true,
                Source = "WarmUp"
            };
        }
        catch (Exception ex)
        {
            return new UiaWorkerResponse { Error = ex.Message };
        }
    }

    public static UiaWorkerResponse CaptureSelectedTextResponseFromWindowForWorker(
        IntPtr hwnd,
        bool useDeepSearch,
        IReadOnlyList<UiaRouteHintData>? routeHints = null)
    {
        if (hwnd == IntPtr.Zero)
            return new UiaWorkerResponse();

        var routes = UiaRouteCache.FromHints(routeHints ?? []);
        var result = GetSelectedTextFromWindow(hwnd, useDeepSearch, routes);
        return new UiaWorkerResponse
        {
            Success = !string.IsNullOrWhiteSpace(result.Text),
            SelectionState = result.SelectionState,
            Text = result.Text,
            Source = result.Source,
            VisitedNodeCount = result.VisitedNodeCount,
            RouteKey = result.RouteKey,
            RouteStatus = result.RouteStatus,
            RouteMode = result.RouteMode,
            RouteUpdate = routes.RouteUpdate,
            FailedHintIdentity = routes.FailedHintIdentity
        };
    }

    public TextCaptureDiagnostics RunDiagnostics() => CaptureDiagnostics.RunDiagnostics();

    public TextCaptureStressReport RunStressTest(TextCaptureStressOptions? options = null) =>
        CaptureDiagnostics.RunStressTest(options);

    public BackgroundResourceMonitorReport RunBackgroundResourceMonitor(
        BackgroundResourceMonitorOptions? options = null) =>
        CaptureDiagnostics.RunBackgroundResourceMonitor(options);


    private TextCaptureResult GetSelectedTextResult(bool allowClipboardFallback, bool useDeepSearch)
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return TextCaptureResult.Empty;

        // Don't capture from our own windows.
        if (IsOwnProcessWindow(hwnd))
            return TextCaptureResult.Empty;

        try
        {
            var text = GetSelectedTextFromWindowViaWorker(
                hwnd,
                useDeepSearch,
                useDeepSearch ? _uiaDeepTimeoutMs : Math.Min(_uiaDeepTimeoutMs, 300));
            if (!string.IsNullOrEmpty(text))
                return new TextCaptureResult(text, TextCaptureSource.UiAutomation);
        }
        catch
        {
        }

        if (allowClipboardFallback && _clipboardFallbackEnabled)
        {
            var clipboardText = GetSelectedTextViaClipboard(_clipboardTimeoutMs);
            return string.IsNullOrWhiteSpace(clipboardText)
                ? TextCaptureResult.Empty
                : new TextCaptureResult(clipboardText, TextCaptureSource.Clipboard);
        }

        return TextCaptureResult.Empty;
    }

    /// <summary>Register our own window handle so we never try to capture from ourselves.</summary>
    public static void SetOwnWindowHandle(IntPtr hwnd)
    {
        _ourHwnd = hwnd;
    }

    public static void ShutdownUiaWorker()
    {
        UiaRouteHints.Dispose();
        UiaWorkers.Dispose();
        _clipboardSta.Dispose();
        _clipboardRestoreSta.Dispose();
    }

    private static IntPtr _ourHwnd = IntPtr.Zero;




    internal static bool IsOwnProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        if (hwnd == _ourHwnd)
            return true;

        GetWindowThreadProcessId(hwnd, out var processId);
        return processId == Environment.ProcessId;
    }

    internal static bool IsScanCodePreferredForegroundProcess()
    {
        var processName = GetForegroundProcessName();
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        lock (ScanCodePreferredLock)
        {
            return _scanCodePreferredProcesses.Contains(processName);
        }
    }

    private static void RecordScanCodePreferredForegroundProcess()
    {
        var processName = GetForegroundProcessName();
        if (string.IsNullOrWhiteSpace(processName))
            return;

        lock (ScanCodePreferredLock)
        {
            _scanCodePreferredProcesses.Add(processName);
        }
    }

    private static void ClearScanCodePreferredForegroundProcess()
    {
        var processName = GetForegroundProcessName();
        if (string.IsNullOrWhiteSpace(processName))
            return;

        lock (ScanCodePreferredLock)
        {
            _scanCodePreferredProcesses.Remove(processName);
        }
    }

    private static string GetForegroundProcessName()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return "";

        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
            return "";

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? process.ProcessName
                : process.ProcessName + ".exe";
        }
        catch
        {
            return "";
        }
    }

    private static int NormalizeTimeout(int? value, int fallback, int minimum = 1)
    {
        return value is > 0 ? Math.Max(value.Value, minimum) : fallback;
    }

    internal static string GetSelectedTextFromWindowViaWorker(IntPtr hwnd, bool useDeepSearch, int timeoutMs)
    {
        var response = CaptureViaUiaWorkerAsync(hwnd, useDeepSearch, timeoutMs)
            .GetAwaiter()
            .GetResult();
        return response.Success ? response.Text : "";
    }

    private static async Task<UiaWorkerResponse> CaptureViaUiaWorkerAsync(
        IntPtr hwnd,
        bool useDeepSearch,
        int timeoutMs)
    {
        var processName = GetProcessNameForWindow(hwnd);
        var hints = UiaRouteHints.GetHints(processName, hwnd, useDeepSearch);
        var response = await UiaWorkers.CaptureAsync(
                hwnd,
                useDeepSearch,
                timeoutMs,
                hints)
            .ConfigureAwait(false);
        UiaRouteHints.ApplyResponse(hwnd.ToInt64(), response);
        return response;
    }

    private static UiaSearchResult GetSelectedTextFromWindow(
        IntPtr hwnd,
        bool useDeepSearch,
        UiaRouteCache routes)
    {
        try
        {
            var element = AutomationElement.FromHandle(hwnd);
            if (element == null)
                return UiaSearchResult.Empty;

            // Use FocusedElement (O(1) lookup in UIA core) instead of
            // FindFirst(Descendants, HasKeyboardFocus) which traverses the
            // entire UIA tree; devastating on CEF/Electron apps (Steam, Chatbox).
            var focused = AutomationElement.FocusedElement;
            var target = (focused != null && BelongsToWindow(focused, hwnd) && !IsElementOffscreen(focused))
                ? focused
                : element;
            var routeKey = BuildUiaRouteKey(hwnd, element, target);
            var windowBounds = GetElementBoundingRectangle(element);

            var routeStatus = "Miss";
            var routeMode = "";

            if (routes.TryGetDirectRoute(routeKey, out var route))
            {
                var cached = ReplayCachedRoute(route, target, windowBounds, routeKey);
                if (cached.Success)
                {
                    return cached with
                    {
                        Source = "RouteCache",
                        RouteStatus = "DirectHit",
                        RouteMode = route.Mode.ToString()
                    };
                }

                if (cached.Outcome == UiaProbeOutcome.Empty)
                {
                    return cached with
                    {
                        SelectionState = UiaSelectionState.AuthoritativeEmpty,
                        Source = "RouteCache",
                        RouteStatus = "DirectEmpty",
                        RouteMode = route.Mode.ToString()
                    };
                }

                routes.RecordDirectFailure(routeKey);
                routeStatus = "DirectReplayFailed";
                routeMode = route.Mode.ToString();
            }

            var focusedResult = TryCaptureSelection(target, "FocusedTextPattern", routeKey);
            if (focusedResult.Success)
            {
                routes.RecordDirectSuccess(routeKey, UiaRouteDescriptor.FocusedTextPattern);
                return focusedResult with
                {
                    RouteStatus = routeStatus,
                    RouteMode = string.IsNullOrEmpty(routeMode) ? UiaRouteMode.FocusedTextPattern.ToString() : routeMode
                };
            }

            var parentResult = TryCaptureParentChain(target, windowBounds, routeKey);
            if (parentResult.Success)
            {
                routes.RecordDirectSuccess(
                    routeKey,
                    parentResult.RouteDescriptor ?? UiaRouteDescriptor.ParentTextPattern);
                return parentResult with
                {
                    RouteStatus = routeStatus,
                    RouteMode = string.IsNullOrEmpty(routeMode) ? UiaRouteMode.ParentTextPattern.ToString() : routeMode
                };
            }

            if (!useDeepSearch)
                return UiaSearchResult.Empty with { RouteKey = routeKey, RouteStatus = routeStatus, RouteMode = routeMode };

            if (routes.TryGetStableContainerHint(routeKey, out var stableHint))
            {
                var stableResult = TryCaptureWithStableContainerHint(
                    stableHint,
                    element,
                    target,
                    windowBounds,
                    routeKey);
                if (stableResult.Success)
                {
                    RecordBoundedSuccess(routes, routeKey, stableResult);
                    return stableResult with
                    {
                        RouteStatus = routeStatus == "DirectReplayFailed"
                            ? "DirectReplayFailed+StableHintUsed"
                            : "StableHintUsed",
                        RouteMode = "StableContainerHint"
                    };
                }

                routes.RecordHintFailure(routeKey);
            }

            var hasBoundedHint = routes.TryGetBoundedHint(routeKey, out var hint);
            var preferredAnchor = hasBoundedHint ? hint.Anchor : UiaRouteAnchor.FocusedElement;
            if (hasBoundedHint)
            {
                routeStatus = routeStatus == "DirectReplayFailed"
                    ? "DirectReplayFailed+HintUsed"
                    : "HintUsed";
                routeMode = "BoundedSearchHint";
            }

            var boundedResult = TryCaptureWithBoundedSearch(
                preferredAnchor == UiaRouteAnchor.WindowRoot ? element : target,
                windowBounds,
                routeKey,
                preferredAnchor);
            if (boundedResult.Success)
            {
                RecordBoundedSuccess(routes, routeKey, boundedResult);
                return boundedResult with
                {
                    RouteStatus = routeStatus == "Miss" ? "HintLearned" : routeStatus,
                    RouteMode = string.IsNullOrEmpty(routeMode) ? "BoundedSearchHint" : routeMode
                };
            }

            var fallbackAnchor = preferredAnchor == UiaRouteAnchor.FocusedElement
                ? UiaRouteAnchor.WindowRoot
                : UiaRouteAnchor.FocusedElement;
            if ((fallbackAnchor == UiaRouteAnchor.WindowRoot && !ReferenceEquals(target, element)) ||
                fallbackAnchor == UiaRouteAnchor.FocusedElement)
            {
                boundedResult = TryCaptureWithBoundedSearch(
                    fallbackAnchor == UiaRouteAnchor.WindowRoot ? element : target,
                    windowBounds,
                    routeKey,
                    fallbackAnchor);
                if (boundedResult.Success)
                {
                    RecordBoundedSuccess(routes, routeKey, boundedResult);
                    return boundedResult with
                    {
                        RouteStatus = "HintLearned",
                        RouteMode = "BoundedSearchHint"
                    };
                }
            }

            return UiaSearchResult.Empty with
            {
                RouteKey = routeKey,
                RouteStatus = routeStatus,
                RouteMode = routeMode,
                SelectionState = UiaSelectionState.AuthoritativeEmpty
            };
        }
        catch
        {
            return UiaSearchResult.Empty with { Outcome = UiaProbeOutcome.Failed };
        }
    }

    private static void RecordBoundedSuccess(
        UiaRouteCache routes,
        string routeKey,
        UiaSearchResult result)
    {
        if (result.RouteDescriptor is null)
            return;

        routes.RecordBoundedHintSuccess(routeKey, result.RouteDescriptor.Anchor);
        routes.RecordBoundedSample(routeKey, result.RouteDescriptor);
    }

    private static UiaSearchResult ReplayCachedRoute(
        UiaRouteDescriptor route,
        AutomationElement target,
        System.Windows.Rect windowBounds,
        string routeKey)
    {
        if (route.Mode == UiaRouteMode.FocusedTextPattern)
            return TryCaptureSelection(target, "RouteCache", routeKey);

        if (route.Mode == UiaRouteMode.ParentTextPattern)
            return TryCaptureParentAtDepth(target, route.ParentDepth, windowBounds, routeKey) with { Source = "RouteCache" };

        return UiaSearchResult.Empty with { RouteKey = routeKey };
    }

    private static AutomationElement? FollowChildPath(AutomationElement start, IReadOnlyList<int> childPath)
    {
        var current = start;

        foreach (var childIndex in childPath)
        {
            if (childIndex < 0)
                return null;

            try
            {
                var child = TreeWalker.ControlViewWalker.GetFirstChild(current);
                for (var i = 0; i < childIndex && child != null; i++)
                    child = TreeWalker.ControlViewWalker.GetNextSibling(child);

                if (child == null)
                    return null;

                current = child;
            }
            catch
            {
                return null;
            }
        }

        return current;
    }

    private static UiaSearchResult TryCaptureWithStableContainerHint(
        UiaStableContainerHint hint,
        AutomationElement root,
        AutomationElement target,
        System.Windows.Rect windowBounds,
        string routeKey)
    {
        var start = hint.Anchor == UiaRouteAnchor.WindowRoot ? root : target;
        var container = FollowChildPath(start, hint.ContainerPath);
        if (container is null)
            return UiaSearchResult.Empty with { RouteKey = routeKey, RouteStatus = "StableHintReplayFailed", RouteMode = "StableContainerHint" };

        var result = TryCaptureWithBoundedSearch(container, windowBounds, routeKey, hint.Anchor);
        if (result.RouteDescriptor is null)
            return result;

        return result with
        {
            RouteDescriptor = UiaRouteDescriptor.BoundedLeafPathSample(
                hint.Anchor,
                CombinePath(hint.ContainerPath, result.RouteDescriptor.ChildPath))
        };
    }

    private static int[] CombinePath(IReadOnlyList<int> prefix, IReadOnlyList<int> suffix)
    {
        var combined = new int[prefix.Count + suffix.Count];
        for (var i = 0; i < prefix.Count; i++)
            combined[i] = prefix[i];
        for (var i = 0; i < suffix.Count; i++)
            combined[prefix.Count + i] = suffix[i];
        return combined;
    }

    private static UiaSearchResult TryCaptureParentChain(
        AutomationElement target,
        System.Windows.Rect windowBounds,
        string routeKey)
    {
        var current = target;
        for (var depth = 0; depth < MaxFastUiaParentDepth && current != null; depth++)
        {
            if (depth > 0)
            {
                var result = TryCaptureSelection(current, "ParentTextPattern", routeKey, windowBounds);
                if (result.Success)
                    return result with
                    {
                        RouteDescriptor = UiaRouteDescriptor.ParentTextPatternAtDepth(depth)
                    };
            }

            try
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch
            {
                break;
            }
        }

        return UiaSearchResult.Empty with { RouteKey = routeKey };
    }

    private static UiaSearchResult TryCaptureParentAtDepth(
        AutomationElement target,
        int parentDepth,
        System.Windows.Rect windowBounds,
        string routeKey)
    {
        if (parentDepth < 1)
            return UiaSearchResult.Empty with { RouteKey = routeKey };

        var current = target;
        try
        {
            for (var depth = 0; depth < parentDepth; depth++)
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
                if (current is null)
                    return UiaSearchResult.Empty with { RouteKey = routeKey };
            }
        }
        catch
        {
            return UiaSearchResult.Empty with
            {
                RouteKey = routeKey,
                Outcome = UiaProbeOutcome.Failed
            };
        }

        return TryCaptureSelection(current, "RouteCache", routeKey, windowBounds);
    }

    private static UiaSearchResult TryCaptureWithBoundedSearch(
        AutomationElement start,
        System.Windows.Rect windowBounds,
        string routeKey,
        UiaRouteAnchor anchor)
    {
        var visited = 0;
        var stack = new Stack<(AutomationElement Element, int Depth, int[] Path, bool AncestorOffscreen)>();
        stack.Push((start, 0, [], HasOffscreenAncestor(start)));

        while (stack.Count > 0 && visited < MaxBoundedUiaVisitedNodes)
        {
            var (current, depth, path, ancestorOffscreen) = stack.Pop();
            visited++;

            var currentOffscreen = ancestorOffscreen || IsElementItselfOffscreen(current);
            if (!currentOffscreen)
            {
                var result = TryCaptureSelection(
                    current,
                    "BoundedChildTextPattern",
                    routeKey,
                    windowBounds,
                    visited);
                if (result.Success)
                {
                    return result with
                    {
                        RouteDescriptor = UiaRouteDescriptor.BoundedLeafPathSample(anchor, path)
                    };
                }
            }

            if (depth >= MaxBoundedUiaDepth)
                continue;

            try
            {
                var children = new List<AutomationElement>();
                var child = TreeWalker.ControlViewWalker.GetFirstChild(current);
                while (child != null && visited + stack.Count + children.Count < MaxBoundedUiaVisitedNodes)
                {
                    children.Add(child);
                    child = TreeWalker.ControlViewWalker.GetNextSibling(child);
                }

                // Preserve the original LIFO traversal order: later siblings are visited first.
                // Several browser/Electron trees only hit the selected text within the bounded
                // node budget when this order is kept.
                for (var i = 0; i < children.Count; i++)
                {
                    if (visited + stack.Count >= MaxBoundedUiaVisitedNodes)
                        break;

                    stack.Push((children[i], depth + 1, AppendPath(path, i), currentOffscreen));
                }
            }
            catch
            {
            }
        }

        return UiaSearchResult.Empty with
        {
            RouteKey = routeKey,
            VisitedNodeCount = visited
        };
    }

    private static int[] AppendPath(int[] path, int childIndex)
    {
        var next = new int[path.Length + 1];
        Array.Copy(path, next, path.Length);
        next[^1] = childIndex;
        return next;
    }

    private static UiaSearchResult TryCaptureSelection(
        AutomationElement element,
        string source,
        string routeKey,
        System.Windows.Rect? windowBounds = null,
        int visitedNodeCount = 1)
    {
        try
        {
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
                return UiaSearchResult.Empty with { Source = source, RouteKey = routeKey, VisitedNodeCount = visitedNodeCount };

            var textPattern = (TextPattern)pattern;
            var selection = textPattern.GetSelection();
            if (selection is null)
            {
                return UiaSearchResult.Empty with
                {
                    Source = source,
                    RouteKey = routeKey,
                    VisitedNodeCount = visitedNodeCount,
                    Outcome = UiaProbeOutcome.Failed
                };
            }

            if (selection.Length == 0)
                return UiaSearchResult.Empty with
                {
                    Source = source,
                    RouteKey = routeKey,
                    VisitedNodeCount = visitedNodeCount,
                    Outcome = UiaProbeOutcome.Empty
                };

            var texts = new string[selection.Length];
            for (var i = 0; i < selection.Length; i++)
                texts[i] = selection[i].GetText(-1);

            var text = string.Join("", texts);
            if (string.IsNullOrWhiteSpace(text))
                return UiaSearchResult.Empty with { Source = source, RouteKey = routeKey, VisitedNodeCount = visitedNodeCount };

            if (windowBounds.HasValue &&
                !IsSelectionVisibleInWindow(selection, windowBounds.Value))
            {
                return UiaSearchResult.Empty with { Source = source, RouteKey = routeKey, VisitedNodeCount = visitedNodeCount };
            }

            return new UiaSearchResult(
                text,
                source,
                visitedNodeCount,
                routeKey,
                SelectionState: UiaSelectionState.Selected,
                Outcome: UiaProbeOutcome.Selected);
        }
        catch
        {
            return UiaSearchResult.Empty with
            {
                Source = source,
                RouteKey = routeKey,
                VisitedNodeCount = visitedNodeCount,
                Outcome = UiaProbeOutcome.Failed
            };
        }
    }

    private static string BuildUiaRouteKey(IntPtr hwnd, AutomationElement root, AutomationElement target)
    {
        return string.Join('|',
            GetProcessNameForWindow(hwnd),
            GetElementClassName(root),
            GetElementClassName(target),
            GetElementControlTypeName(target));
    }

    private static string GetProcessNameForWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
            return "";

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? process.ProcessName
                : process.ProcessName + ".exe";
        }
        catch
        {
            return "";
        }
    }

    private static string GetElementClassName(AutomationElement element)
    {
        try { return element.Current.ClassName ?? ""; }
        catch { return ""; }
    }

    private static string GetElementControlTypeName(AutomationElement element)
    {
        try { return element.Current.ControlType?.ProgrammaticName ?? ""; }
        catch { return ""; }
    }

    private enum UiaProbeOutcome
    {
        PatternUnavailable,
        Empty,
        Selected,
        Failed
    }

    private sealed record UiaSearchResult(
        string Text,
        string Source,
        int VisitedNodeCount,
        string RouteKey,
        string RouteStatus = "",
        string RouteMode = "",
        UiaRouteDescriptor? RouteDescriptor = null,
        UiaSelectionState SelectionState = UiaSelectionState.Indeterminate,
        UiaProbeOutcome Outcome = UiaProbeOutcome.PatternUnavailable)
    {
        public static UiaSearchResult Empty { get; } = new("", "", 0, "");
        public bool Success => Outcome == UiaProbeOutcome.Selected;
    }

    private static bool IsElementOffscreen(AutomationElement element)
    {
        return IsElementItselfOffscreen(element) || HasOffscreenAncestor(element);
    }

    private static bool IsElementItselfOffscreen(AutomationElement element)
    {
        try
        {
            return element.Current.IsOffscreen;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasOffscreenAncestor(AutomationElement element)
    {
        // The original check covered the element plus three parents. Bounded
        // traversal checks those parents once, then propagates their state.
        var current = element;
        for (var i = 0; i < 3 && current != null; i++)
        {
            try
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
                if (current != null && IsElementItselfOffscreen(current))
                    return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static bool BelongsToWindow(AutomationElement element, IntPtr targetHwnd)
    {
        // Walk up the tree (bounded by depth, typically < 30 levels even for CEF)
        // to check whether the element lives inside the target window.
        var current = element;
        for (var i = 0; i < 32 && current != null; i++)
        {
            try
            {
                var hwnd = current.Current.NativeWindowHandle;
                if (hwnd != IntPtr.Zero && hwnd == targetHwnd)
                    return true;
            }
            catch
            {
                return false;
            }

            try
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static bool IsSelectionVisibleInWindow(TextPatternRange[] selection, System.Windows.Rect windowBounds)
    {
        var selectionBounds = new List<System.Windows.Rect>();
        foreach (var range in selection)
        {
            try
            {
                selectionBounds.AddRange(range.GetBoundingRectangles());
            }
            catch
            {
            }
        }

        return UiaSelectionBoundsFilter.HasVisibleSelectionInWindow(selectionBounds, windowBounds);
    }

    private static System.Windows.Rect GetElementBoundingRectangle(AutomationElement element)
    {
        try
        {
            return element.Current.BoundingRectangle;
        }
        catch
        {
            return System.Windows.Rect.Empty;
        }
    }

    internal static string GetSelectedTextViaClipboard(int waitTimeoutMs)
    {
        return GetSelectedTextViaClipboardResult(
            waitTimeoutMs,
            IsScanCodePreferredForegroundProcess()).Text;
    }

    internal static CaptureProbeResult GetSelectedTextViaClipboardResult(
        int waitTimeoutMs,
        bool preferScanCodeFirst = false)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return GetSelectedTextViaClipboardResultOnCurrentThread(waitTimeoutMs, preferScanCodeFirst: preferScanCodeFirst);

        var progress = new ClipboardProbeProgress();
        try
        {
            return RunOnClipboardSta(
                () => GetSelectedTextViaClipboardResultOnCurrentThread(waitTimeoutMs, progress, preferScanCodeFirst),
                GetClipboardOperationTimeout(waitTimeoutMs));
        }
        catch (TimeoutException)
        {
            var lastStage = progress.LastStage;
            return new CaptureProbeResult
            {
                Success = false,
                ElapsedMs = GetClipboardOperationTimeout(waitTimeoutMs),
                Error = FormatClipboardError(
                    "ClipboardThread",
                    string.IsNullOrWhiteSpace(lastStage)
                        ? $"timed out after {GetClipboardOperationTimeout(waitTimeoutMs)}ms"
                        : $"timed out after {GetClipboardOperationTimeout(waitTimeoutMs)}ms; LastStage: {lastStage}"),
                Timings = progress.SnapshotTimings()
            };
        }
    }

    private static CaptureProbeResult GetSelectedTextViaClipboardResultOnCurrentThread(
        int waitTimeoutMs,
        ClipboardProbeProgress? progress = null,
        bool preferScanCodeFirst = false)
    {
        progress ??= new ClipboardProbeProgress();
        var totalStopwatch = Stopwatch.StartNew();
        var timings = new Dictionary<string, long>();
        ClipboardSnapshot previousClipboard = ClipboardSnapshot.Empty;
        var sentinel = $"__FlowLingClipboardProbe_{Guid.NewGuid():N}__";
        uint sentinelClipboardSequence = 0;

        try
        {
            var stage = Stopwatch.StartNew();
            try
            {
                progress.StartStage("SavePreviousClipboard");
                previousClipboard = RetryClipboardOperation(CreateClipboardSnapshot);
            }
            catch (Exception ex)
            {
                stage.Stop();
                timings["SavePreviousClipboard"] = stage.ElapsedMilliseconds;
                progress.CompleteStage("SavePreviousClipboard", stage.ElapsedMilliseconds);
                return CreateClipboardErrorResult(totalStopwatch, timings, "SavePreviousClipboard", ex);
            }
            stage.Stop();
            timings["SavePreviousClipboard"] = stage.ElapsedMilliseconds;
            progress.CompleteStage("SavePreviousClipboard", stage.ElapsedMilliseconds);

            stage.Restart();
            try
            {
                progress.StartStage("WriteSentinel");
                SetClipboardTextWithRetry(sentinel);
            }
            catch (Exception ex)
            {
                stage.Stop();
                timings["WriteSentinel"] = stage.ElapsedMilliseconds;
                progress.CompleteStage("WriteSentinel", stage.ElapsedMilliseconds);
                return CreateClipboardErrorResult(totalStopwatch, timings, "WriteSentinel", ex);
            }
            stage.Stop();
            timings["WriteSentinel"] = stage.ElapsedMilliseconds;
            progress.CompleteStage("WriteSentinel", stage.ElapsedMilliseconds);
            sentinelClipboardSequence = GetClipboardSequenceNumber();
        }
        catch (Exception ex)
        {
            return CreateClipboardErrorResult(totalStopwatch, timings, "PrepareClipboard", ex);
        }

        string result = "";
        string error = "";
        try
        {
            if (!preferScanCodeFirst && (string.IsNullOrEmpty(result) || result == sentinel))
            {
                var sendCopyStopwatch = Stopwatch.StartNew();
                try
                {
                    var modifierWaitStopwatch = Stopwatch.StartNew();
                    progress.StartStage("WaitForModifierKeysReleased");
                    WaitForModifierKeysReleased(ModifierReleaseWaitMs);
                    modifierWaitStopwatch.Stop();
                    timings["WaitForModifierKeysReleased"] = modifierWaitStopwatch.ElapsedMilliseconds;
                    progress.CompleteStage("WaitForModifierKeysReleased", modifierWaitStopwatch.ElapsedMilliseconds);

                    progress.StartStage("SendCopyCommand");
                    SendCopyCommand();
                }
                catch (Exception ex)
                {
                    error = FormatClipboardError("SendCopyCommand", ex);
                }
                sendCopyStopwatch.Stop();
                timings["SendCopyCommand"] = sendCopyStopwatch.ElapsedMilliseconds;
                progress.CompleteStage("SendCopyCommand", sendCopyStopwatch.ElapsedMilliseconds);

                var waitStopwatch = Stopwatch.StartNew();
                progress.StartStage("WaitForClipboard");
                var clipboardChanged = TryWaitForClipboardSequenceChange(
                    sentinelClipboardSequence,
                    waitTimeoutMs,
                    out var currentClipboardSequence);
                waitStopwatch.Stop();
                timings["WaitForClipboard"] = waitStopwatch.ElapsedMilliseconds;
                progress.CompleteStage("WaitForClipboard", waitStopwatch.ElapsedMilliseconds);
                if (clipboardChanged)
                {
                    sentinelClipboardSequence = currentClipboardSequence;
                    progress.StartStage("ReadClipboardAfterChange");
                    if (TryGetClipboardText(out var clipboardText, out var clipboardError))
                        result = clipboardText;
                    else if (!string.IsNullOrWhiteSpace(clipboardError))
                        error = FormatClipboardError("ReadClipboardAfterChange", clipboardError);
                    progress.CompleteStage("ReadClipboardAfterChange", 0);
                }

                if (string.IsNullOrEmpty(result) || result == sentinel)
                {
                    var sendScanCodeCopyStopwatch = Stopwatch.StartNew();
                    try
                    {
                        progress.StartStage("SendCopyScanCodeCommand");
                        SendCopyScanCodeCommand();
                    }
                    catch (Exception ex)
                    {
                        error = FormatClipboardError("SendCopyScanCodeCommand", ex);
                    }
                    sendScanCodeCopyStopwatch.Stop();
                    timings["SendCopyScanCodeCommand"] = sendScanCodeCopyStopwatch.ElapsedMilliseconds;
                    progress.CompleteStage("SendCopyScanCodeCommand", sendScanCodeCopyStopwatch.ElapsedMilliseconds);

                    var scanCodeWaitStopwatch = Stopwatch.StartNew();
                    progress.StartStage("WaitForClipboardAfterScanCode");
                    clipboardChanged = TryWaitForClipboardSequenceChange(
                        sentinelClipboardSequence,
                        waitTimeoutMs,
                        out currentClipboardSequence);
                    scanCodeWaitStopwatch.Stop();
                    timings["WaitForClipboardAfterScanCode"] = scanCodeWaitStopwatch.ElapsedMilliseconds;
                    progress.CompleteStage("WaitForClipboardAfterScanCode", scanCodeWaitStopwatch.ElapsedMilliseconds);
                    if (clipboardChanged)
                    {
                        sentinelClipboardSequence = currentClipboardSequence;
                        if (waitStopwatch.ElapsedMilliseconds >= waitTimeoutMs &&
                            scanCodeWaitStopwatch.ElapsedMilliseconds < 100)
                        {
                            RecordScanCodePreferredForegroundProcess();
                            timings["ScanCodePreferredLearned"] = 1;
                        }
                        progress.StartStage("ReadClipboardAfterScanCode");
                        if (TryGetClipboardText(out var scanCodeClipboardText, out var scanCodeClipboardError))
                            result = scanCodeClipboardText;
                        else if (!string.IsNullOrWhiteSpace(scanCodeClipboardError))
                            error = FormatClipboardError("ReadClipboardAfterScanCode", scanCodeClipboardError);
                        progress.CompleteStage("ReadClipboardAfterScanCode", 0);
                    }
                }
            }

            if (preferScanCodeFirst && (string.IsNullOrEmpty(result) || result == sentinel))
            {
                timings["ScanCodePreferred"] = 1;
                var sendScanCodeCopyStopwatch = Stopwatch.StartNew();
                try
                {
                    progress.StartStage("SendCopyScanCodeCommand");
                    SendCopyScanCodeCommand();
                }
                catch (Exception ex)
                {
                    error = FormatClipboardError("SendCopyScanCodeCommand", ex);
                }
                sendScanCodeCopyStopwatch.Stop();
                timings["SendCopyScanCodeCommand"] = sendScanCodeCopyStopwatch.ElapsedMilliseconds;
                progress.CompleteStage("SendCopyScanCodeCommand", sendScanCodeCopyStopwatch.ElapsedMilliseconds);

                var scanCodeWaitStopwatch = Stopwatch.StartNew();
                progress.StartStage("WaitForClipboardAfterScanCode");
                var clipboardChanged = TryWaitForClipboardSequenceChange(
                    sentinelClipboardSequence,
                    waitTimeoutMs,
                    out var currentClipboardSequence);
                scanCodeWaitStopwatch.Stop();
                timings["WaitForClipboardAfterScanCode"] = scanCodeWaitStopwatch.ElapsedMilliseconds;
                progress.CompleteStage("WaitForClipboardAfterScanCode", scanCodeWaitStopwatch.ElapsedMilliseconds);
                if (clipboardChanged)
                {
                    sentinelClipboardSequence = currentClipboardSequence;
                    progress.StartStage("ReadClipboardAfterScanCode");
                    if (TryGetClipboardText(out var scanCodeClipboardText, out var scanCodeClipboardError))
                        result = scanCodeClipboardText;
                    else if (!string.IsNullOrWhiteSpace(scanCodeClipboardError))
                        error = FormatClipboardError("ReadClipboardAfterScanCode", scanCodeClipboardError);
                    progress.CompleteStage("ReadClipboardAfterScanCode", 0);
                }
            }

            var readStopwatch = Stopwatch.StartNew();
            if (string.IsNullOrEmpty(result) || result == sentinel)
            {
                progress.StartStage("WaitForLateClipboard");
                var clipboardChanged = TryWaitForClipboardSequenceChange(
                    sentinelClipboardSequence,
                    LateClipboardGraceMs,
                    out _);
                timings["WaitForLateClipboard"] = readStopwatch.ElapsedMilliseconds;
                progress.CompleteStage("WaitForLateClipboard", readStopwatch.ElapsedMilliseconds);
                if (clipboardChanged)
                {
                    progress.StartStage("ReadLateClipboard");
                    if (TryGetClipboardText(out var lateClipboardText, out var lateClipboardError))
                        result = lateClipboardText;
                    else if (!string.IsNullOrWhiteSpace(lateClipboardError))
                        error = FormatClipboardError("ReadLateClipboard", lateClipboardError);
                    progress.CompleteStage("ReadLateClipboard", 0);
                }
            }

            readStopwatch.Stop();
            timings["ReadResult"] = readStopwatch.ElapsedMilliseconds;

            if (string.IsNullOrEmpty(result) || result == sentinel)
                error = string.IsNullOrWhiteSpace(error)
                    ? FormatClipboardError("WaitForClipboard", $"timed out after {waitTimeoutMs}ms")
                    : error;
            if (preferScanCodeFirst && (string.IsNullOrEmpty(result) || result == sentinel))
            {
                ClearScanCodePreferredForegroundProcess();
                timings["ScanCodePreferredCleared"] = 1;
            }
        }
        catch (Exception ex)
        {
            error = FormatClipboardError("WaitForClipboard", ex);
            if (preferScanCodeFirst)
            {
                ClearScanCodePreferredForegroundProcess();
                timings["ScanCodePreferredCleared"] = 1;
            }
        }
        finally
        {
            RestoreClipboardSnapshotBestEffortAsync(previousClipboard);
        }

        totalStopwatch.Stop();
        if (result == sentinel)
            result = "";

        return new CaptureProbeResult
        {
            Success = !string.IsNullOrWhiteSpace(result),
            ElapsedMs = totalStopwatch.ElapsedMilliseconds,
            Text = result,
            Error = error,
            Timings = timings
        };
    }

    private static CaptureProbeResult CreateClipboardErrorResult(
        Stopwatch totalStopwatch,
        Dictionary<string, long> timings,
        string stage,
        Exception exception)
    {
        totalStopwatch.Stop();
        return new CaptureProbeResult
        {
            Success = false,
            ElapsedMs = totalStopwatch.ElapsedMilliseconds,
            Error = FormatClipboardError(stage, exception),
            Timings = timings
        };
    }

    private static string FormatClipboardError(string stage, Exception exception)
    {
        return $"{stage}: {exception.Message}";
    }

    private static string FormatClipboardError(string stage, string message)
    {
        return $"{stage}: {message}";
    }

    private static void SendCopyCommand()
    {
        const ushort vkControl = 0x11;
        const ushort vkC = 0x43;
        const uint keyUp = 0x0002;

        SendKeyboardInput(vkControl, 0);
        Thread.Sleep(SendInputKeyHoldMs);
        SendKeyboardInput(vkC, 0);
        Thread.Sleep(SendInputKeyHoldMs);
        SendKeyboardInput(vkC, keyUp);
        Thread.Sleep(SendInputKeyHoldMs / 2);
        SendKeyboardInput(vkControl, keyUp);
    }

    private static void SendCopyScanCodeCommand()
    {
        const ushort scanControl = 0x1D;
        const ushort scanC = 0x2E;
        const uint keyUp = 0x0002;

        SendKeyboardScanCodeInput(scanControl, KEYEVENTF_SCANCODE);
        Thread.Sleep(SendInputKeyHoldMs);
        SendKeyboardScanCodeInput(scanC, KEYEVENTF_SCANCODE);
        Thread.Sleep(SendInputKeyHoldMs);
        SendKeyboardScanCodeInput(scanC, KEYEVENTF_SCANCODE | keyUp);
        Thread.Sleep(SendInputKeyHoldMs / 2);
        SendKeyboardScanCodeInput(scanControl, KEYEVENTF_SCANCODE | keyUp);
    }

    private static void WaitForModifierKeysReleased(int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            if (!IsAnyCopyModifierKeyDown())
                return;

            Thread.Sleep(ClipboardPollIntervalMs);
        }
    }

    private static bool IsAnyCopyModifierKeyDown()
    {
        return IsKeyDown(VK_CONTROL) ||
               IsKeyDown(VK_SHIFT) ||
               IsKeyDown(VK_MENU) ||
               IsKeyDown(VK_LWIN) ||
               IsKeyDown(VK_RWIN);
    }

    private static bool IsKeyDown(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    private static void SendKeyboardInput(ushort virtualKey, uint flags)
    {
        var inputs = new[] { CreateKeyboardInput(virtualKey, flags) };
        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 1)
            throw new ExternalException("SendInput failed.", Marshal.GetLastWin32Error());
    }

    private static void SendKeyboardScanCodeInput(ushort scanCode, uint flags)
    {
        var inputs = new[] { CreateKeyboardScanCodeInput(scanCode, flags) };
        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent != 1)
            throw new ExternalException("SendInput scan code failed.", Marshal.GetLastWin32Error());
    }

    private static INPUT CreateKeyboardInput(ushort virtualKey, uint flags)
    {
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            union = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
    }

    private static INPUT CreateKeyboardScanCodeInput(ushort scanCode, uint flags)
    {
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            union = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = 0,
                    wScan = scanCode,
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
    }

    private static bool TryGetClipboardText(out string text, out string error)
    {
        try
        {
            text = RetryClipboardOperation(() =>
            {
                if (!System.Windows.Forms.Clipboard.ContainsText())
                    return "";

                return System.Windows.Forms.Clipboard.GetText();
            });
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            text = "";
            error = ex.Message;
            return false;
        }
    }

    private static bool TryWaitForClipboardSequenceChange(uint previousSequence, int timeoutMs, out uint currentSequence)
    {
        currentSequence = previousSequence;
        var waitStopwatch = Stopwatch.StartNew();
        while (waitStopwatch.ElapsedMilliseconds < timeoutMs)
        {
            currentSequence = GetClipboardSequenceNumber();
            if (currentSequence != previousSequence)
            {
                return true;
            }

            Thread.Sleep(ClipboardPollIntervalMs);
        }

        return false;
    }

    private static void SetClipboardTextWithRetry(string text)
    {
        SetClipboardTextWithRetry(text, ClipboardOperationRetryCount);
    }

    private static void SetClipboardTextWithRetry(string text, int retryCount)
    {
        RetryClipboardAction(() => System.Windows.Forms.Clipboard.SetText(text), retryCount);
    }

    private static void SetClipboardDataWithRetry(System.Windows.Forms.IDataObject data)
    {
        RetryClipboardOperation(() =>
        {
            System.Windows.Forms.Clipboard.SetDataObject(data, copy: true, retryTimes: 1, retryDelay: ClipboardOperationRetryDelayMs);
            return true;
        }, retryCount: 2);
    }

    private static void RestoreClipboardSnapshotBestEffortAsync(ClipboardSnapshot snapshot)
    {
        try
        {
            _ = _clipboardRestoreSta.RunAsync(() =>
            {
                try
                {
                    if (snapshot.HasData)
                    {
                        RestoreClipboardSnapshotWithRetry(snapshot, new Dictionary<string, long>());
                    }
                    else
                    {
                        RetryClipboardAction(System.Windows.Forms.Clipboard.Clear, ClipboardRestoreRetryCount);
                    }
                }
                catch
                {
                }
                return true;
            });
        }
        catch
        {
        }
    }

    private static void RestoreClipboardSnapshotWithRetry(
        ClipboardSnapshot snapshot,
        Dictionary<string, long> timings)
    {
        try
        {
            if (snapshot.DataObject != null)
            {
                SetClipboardDataWithRetry(snapshot.DataObject);
                return;
            }
        }
        catch
        {
            if (string.IsNullOrEmpty(snapshot.Text))
                throw;
        }

        var fallbackStopwatch = Stopwatch.StartNew();
        try
        {
            SetClipboardTextWithRetry(snapshot.Text, ClipboardRestoreRetryCount);
        }
        finally
        {
            fallbackStopwatch.Stop();
            timings["RestoreClipboardTextFallback"] = fallbackStopwatch.ElapsedMilliseconds;
        }
    }

    private static ClipboardSnapshot CreateClipboardSnapshot()
    {
        var source = System.Windows.Forms.Clipboard.GetDataObject();
        if (source == null)
            return ClipboardSnapshot.Empty;

        var snapshot = new System.Windows.Forms.DataObject();
        var text = TryReadClipboardText(source);
        var copiedAny = false;
        foreach (var format in source.GetFormats(autoConvert: false))
        {
            try
            {
                var data = source.GetData(format, autoConvert: false);
                if (data == null)
                    continue;

                snapshot.SetData(format, autoConvert: false, data);
                copiedAny = true;
            }
            catch
            {
            }
        }

        if (!copiedAny)
        {
            foreach (var format in source.GetFormats(autoConvert: true))
            {
                try
                {
                    var data = source.GetData(format, autoConvert: true);
                    if (data == null)
                        continue;

                    snapshot.SetData(format, autoConvert: true, data);
                    copiedAny = true;
                }
                catch
                {
                }
            }
        }

        return copiedAny || !string.IsNullOrEmpty(text)
            ? new ClipboardSnapshot(copiedAny ? snapshot : null, text)
            : ClipboardSnapshot.Empty;
    }

    private static string TryReadClipboardText(System.Windows.Forms.IDataObject source)
    {
        try
        {
            return source.GetDataPresent(System.Windows.Forms.DataFormats.UnicodeText, autoConvert: true)
                ? source.GetData(System.Windows.Forms.DataFormats.UnicodeText, autoConvert: true)?.ToString() ?? ""
                : "";
        }
        catch
        {
            return "";
        }
    }

    private static void ClearClipboardWithRetry()
    {
        RetryClipboardAction(System.Windows.Forms.Clipboard.Clear);
    }

    private static T RetryClipboardOperation<T>(Func<T> operation)
    {
        return RetryClipboardOperation(operation, ClipboardOperationRetryCount);
    }

    private static T RetryClipboardOperation<T>(Func<T> operation, int retryCount)
    {
        Exception? lastException = null;
        for (var attempt = 0; attempt < retryCount; attempt++)
        {
            try
            {
                return operation();
            }
            catch (ExternalException ex)
            {
                lastException = ex;
                Thread.Sleep(ClipboardOperationRetryDelayMs);
            }
        }

        throw lastException ?? new ExternalException("Clipboard operation failed.");
    }

    private static void RetryClipboardAction(Action action)
    {
        RetryClipboardAction(action, ClipboardOperationRetryCount);
    }

    private static void RetryClipboardAction(Action action, int retryCount)
    {
        RetryClipboardOperation(() =>
        {
            action();
            return true;
        }, retryCount);
    }

    private sealed record ClipboardSnapshot(System.Windows.Forms.DataObject? DataObject, string Text)
    {
        public static ClipboardSnapshot Empty { get; } = new(null, "");
        public bool HasData => DataObject != null || !string.IsNullOrEmpty(Text);
    }

    private sealed class ClipboardProbeProgress
    {
        private readonly ConcurrentDictionary<string, long> _timings = new(StringComparer.Ordinal);

        public string LastStage { get; private set; } = "";

        public void StartStage(string stage)
        {
            LastStage = stage;
            _timings.TryAdd($"{stage}.Started", 0);
        }

        public void CompleteStage(string stage, long elapsedMs)
        {
            LastStage = stage;
            _timings[stage] = elapsedMs;
        }

        public Dictionary<string, long> SnapshotTimings()
        {
            return _timings
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        }
    }

    internal static CaptureProbeResult ProbeWorker(IntPtr hwnd, bool useDeepSearch, int timeoutMs)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (hwnd == IntPtr.Zero || IsOwnProcessWindow(hwnd))
            {
                stopwatch.Stop();
                return new CaptureProbeResult { Success = false, ElapsedMs = stopwatch.ElapsedMilliseconds };
            }

            var response = CaptureViaUiaWorkerAsync(hwnd, useDeepSearch, timeoutMs)
                .GetAwaiter()
                .GetResult();
            stopwatch.Stop();
            return new CaptureProbeResult
            {
                Success = response.Success,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                Text = response.Text,
                Error = response.Error,
                Source = response.Source,
                VisitedNodeCount = response.VisitedNodeCount,
                RouteKey = response.RouteKey,
                RouteStatus = response.RouteStatus,
                RouteMode = response.RouteMode
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new CaptureProbeResult
            {
                Success = false,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                Error = ex.Message
            };
        }
    }


    private static T RunOnClipboardSta<T>(Func<T> operation, int timeoutMs)
    {
        lock (ClipboardStaLock)
        {
            return RunWithHealthCheck(ref _clipboardSta, "FlowLing Clipboard STA", operation, timeoutMs);
        }
    }

    private static T RunWithHealthCheck<T>(
        ref StaThreadExecutor executor, string name, Func<T> operation, int timeoutMs)
    {
        try
        {
            return executor.Run(operation, timeoutMs);
        }
        catch (TimeoutException)
        {
            if (executor.IsLikelyDead)
            {
                var old = executor;
                executor = new StaThreadExecutor(name);
                old.Dispose(); // Dispose AFTER replacing ref so new calls use the fresh thread
            }
            else
            {
                executor.MarkSuspicious();
            }
            throw;
        }
    }

    internal static int GetClipboardOperationTimeout(int waitTimeoutMs)
    {
        return waitTimeoutMs * 2 + LateClipboardGraceMs + ClipboardOperationOverheadMs;
    }

    internal sealed class StaThreadExecutor : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new();
        private readonly Thread _thread;
        private volatile bool _disposed;
        private volatile int _consecutiveTimeouts;

        public StaThreadExecutor(string name)
        {
            _thread = new Thread(Run)
            {
                IsBackground = true,
                Name = name
            };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public bool IsLikelyDead => _consecutiveTimeouts >= 2;
        public int QueueLength => _queue.Count;
        public int ConsecutiveTimeouts => _consecutiveTimeouts;

        public void MarkSuspicious()
        {
            Interlocked.Increment(ref _consecutiveTimeouts);
        }

        public void ResetHealth()
        {
            Interlocked.Exchange(ref _consecutiveTimeouts, 0);
        }

        public Task<T> RunAsync<T>(Func<T> operation)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(StaThreadExecutor));

            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _queue.Add(() =>
                {
                    try { tcs.TrySetResult(operation()); }
                    catch (Exception ex) { tcs.TrySetException(ex); }
                });
            }
            catch (InvalidOperationException)
            {
                tcs.TrySetException(new ObjectDisposedException(nameof(StaThreadExecutor)));
            }

            return tcs.Task;
        }

        public T Run<T>(Func<T> operation, int timeoutMs)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(StaThreadExecutor));

            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _queue.Add(() =>
                {
                    try
                    {
                        completion.TrySetResult(operation());
                    }
                    catch (Exception ex)
                    {
                        completion.TrySetException(ex);
                    }
                });
            }
            catch (InvalidOperationException)
            {
                throw new ObjectDisposedException(nameof(StaThreadExecutor));
            }

            if (!completion.Task.Wait(timeoutMs))
                throw new TimeoutException();

            // Successful run; reset health counter.
            Interlocked.Exchange(ref _consecutiveTimeouts, 0);
            return completion.Task.GetAwaiter().GetResult();
        }

        private void Run()
        {
            try
            {
                foreach (var action in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        action();
                    }
                    catch
                    {
                        // Swallow exceptions on the STA thread so a single failed
                        // operation doesn't kill the entire thread.
                    }
                }
            }
            catch (ObjectDisposedException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                _queue.CompleteAdding();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }

            // Give the thread up to 2 seconds to drain and exit gracefully.
            try
            {
                _thread.Join(TimeSpan.FromSeconds(2));
            }
            catch (ThreadStateException) { }

            try
            {
                _queue.Dispose();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
    }


    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    private const uint INPUT_KEYBOARD = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MOUSEINPUT mi;

        [FieldOffset(0)]
        public KEYBDINPUT ki;

        [FieldOffset(0)]
        public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }
}
