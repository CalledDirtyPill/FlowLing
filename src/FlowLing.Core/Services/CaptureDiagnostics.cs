using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using FlowLing.Core.Models;

namespace FlowLing.Core.Services;

internal static class CaptureDiagnostics
{
    // ── Shared configuration set by TextCaptureService constructor ──
    internal static int UiaDeepTimeoutMs;
    internal static int DiagnosticClipboardTimeoutMs;
    internal static bool ClipboardFallbackEnabled;
    internal static int ClipboardTimeoutMs;

    // ── Handle type name cache ──
    internal static readonly ConcurrentDictionary<int, string> HandleTypeNameCache = new();
    private static string? _typeMapBootstrapError;

    // ── Nested types ──

    internal sealed record StressCaptureResult(
        TextCaptureResult Result,
        string Error,
        Dictionary<string, long> Timings);

    internal sealed record FocusedElementSnapshot(IntPtr Hwnd, FocusedElementDiagnostics Diagnostics);

    // ══════════════════════════════════════════════════════════════════
    //  Public diagnostics API
    // ══════════════════════════════════════════════════════════════════

    internal static TextCaptureDiagnostics RunDiagnostics()
    {
        var hwnd = TextCaptureService.GetForegroundWindow();
        var hints = new List<string>();
        var currentElevated = IsCurrentProcessElevated();

        var title = hwnd == IntPtr.Zero ? "" : GetWindowTitle(hwnd);
        var processName = "";
        var processPath = "";
        var foregroundElevation = "Unknown";
        var isOwnWindow = TextCaptureService.IsOwnProcessWindow(hwnd);

        if (hwnd != IntPtr.Zero)
        {
            TextCaptureService.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0)
            {
                try
                {
                    using var process = Process.GetProcessById((int)pid);
                    processName = process.ProcessName + ".exe";
                    try { processPath = process.MainModule?.FileName ?? ""; } catch { }
                    foregroundElevation = TryIsProcessElevated(process, out var elevated)
                        ? elevated ? "Elevated" : "Normal"
                        : "Unknown";
                }
                catch
                {
                    hints.Add("无法读取前台进程信息，可能存在权限隔离。");
                }
            }
        }

        var focused = GetFocusedElementDiagnostics(hwnd);
        var fast = isOwnWindow
            ? new CaptureProbeResult { Success = false, Error = "Skipped because foreground window belongs to FlowLing." }
            : TextCaptureService.ProbeWorker(hwnd, useDeepSearch: false, timeoutMs: Math.Min(UiaDeepTimeoutMs, 300));
        var deep = isOwnWindow
            ? new CaptureProbeResult { Success = false, Error = "Skipped because foreground window belongs to FlowLing." }
            : TextCaptureService.ProbeWorker(hwnd, useDeepSearch: true, timeoutMs: UiaDeepTimeoutMs);
        var clipboard = isOwnWindow
            ? new CaptureProbeResult { Success = false, Error = "Skipped because foreground window belongs to FlowLing." }
            : TextCaptureService.GetSelectedTextViaClipboardResult(DiagnosticClipboardTimeoutMs);

        if (isOwnWindow)
            hints.Add("当前前台窗口是 FlowLing 自身窗口，请切回目标应用后再触发诊断。");

        if (foregroundElevation == "Elevated" && !currentElevated)
            hints.Add("疑似权限不匹配：目标软件以管理员权限运行，FlowLing 不是管理员权限。");
        var uiaAvailable = fast.Success || deep.Success;
        if (!uiaAvailable)
            hints.Add("UIA 未识别到文本。");
        if (!clipboard.Success)
        {
            hints.Add(uiaAvailable
                ? "剪贴板回退探测失败，但当前目标已可通过 UIA 识别。"
                : "剪贴板回退未识别到文本，目标软件可能未响应 Ctrl+C 或复制耗时过长。");
        }
        if (clipboard.Timings.TryGetValue("WaitForClipboard", out var waitForClipboardMs) &&
            waitForClipboardMs >= DiagnosticClipboardTimeoutMs)
        {
            hints.Add(uiaAvailable
                ? "复制命令未产生剪贴板文本，可能是诊断入口改变了键盘焦点，或目标控件不响应模拟 Ctrl+C。"
                : "目标软件可能没有响应 Ctrl+C，或当前选区在触发诊断时已经丢失。");
        }
        if (clipboard.Error.Contains("RestoreClipboard", StringComparison.Ordinal))
            hints.Add("恢复剪贴板失败，说明剪贴板可能被目标软件、输入法或安全软件短暂占用。");
        if (clipboard.Timings.ContainsKey("RestoreClipboardTextFallback") &&
            !clipboard.Error.Contains("RestoreClipboard", StringComparison.Ordinal))
            hints.Add("完整剪贴板格式恢复失败，已回退恢复纯文本。");
        if (clipboard.ElapsedMs > 1000)
            hints.Add("剪贴板访问本身耗时较长，可能被系统、输入法、安全软件或目标应用阻塞。");
        if (deep.Error.Contains("timed out", StringComparison.OrdinalIgnoreCase))
            hints.Add("UIA Worker 深度识别超时，目标窗口的可访问性树可能过大，已改用后续回退路径。");
        if (deep.Success)
            hints.Add("UIA Worker 深度识别可用。");
        if (clipboard.Success)
            hints.Add("剪贴板回退可用。");

        return new TextCaptureDiagnostics
        {
            Timestamp = DateTimeOffset.Now,
            ForegroundWindowTitle = title,
            ForegroundProcessName = processName,
            ForegroundProcessPath = processPath,
            ForegroundElevation = foregroundElevation,
            CurrentProcessElevated = currentElevated,
            FocusedElement = focused.Diagnostics,
            FastUia = fast,
            DeepUia = deep,
            ClipboardFallback = clipboard,
            FailureHints = hints,
            UiaRouteCacheSummary = TextCaptureService.DescribeUiaRouteCache()
        };
    }

    internal static TextCaptureStressReport RunStressTest(TextCaptureStressOptions? options = null)
    {
        options ??= new TextCaptureStressOptions();
        var iterations = Math.Clamp(options.Iterations, 1, 10_000);
        var delayMs = Math.Clamp(options.DelayMs, 0, 10_000);
        var elapsedSamples = new List<long>(iterations);
        var before = CaptureResourceSnapshot(options.MainProcessSampler);
        var peak = before;
        var totalStopwatch = Stopwatch.StartNew();
        var successCount = 0;
        var clipboardSuccessCount = 0;
        var uiaSuccessCount = 0;
        var emptyCount = 0;
        var errorCount = 0;
        var completed = 0;
        var iterationSummaries = new List<StressIterationSummary>(iterations);

        for (var i = 0; i < iterations; i++)
        {
            var iterationStopwatch = Stopwatch.StartNew();
            StressCaptureResult capture = new(TextCaptureResult.Empty, "", new Dictionary<string, long>());
            try
            {
                capture = GetStressCaptureResult(
                    allowClipboardFallback: options.UseClipboardFallback,
                    useDeepSearch: true);
                var result = capture.Result;
                if (string.IsNullOrWhiteSpace(result.Text))
                {
                    emptyCount++;
                }
                else
                {
                    successCount++;
                    if (result.Source == TextCaptureSource.Clipboard)
                        clipboardSuccessCount++;
                    else if (result.Source == TextCaptureSource.UiAutomation)
                        uiaSuccessCount++;
                }
            }
            catch (Exception ex)
            {
                errorCount++;
                capture = new StressCaptureResult(TextCaptureResult.Empty, ex.Message, new Dictionary<string, long>());
            }
            finally
            {
                iterationStopwatch.Stop();
                elapsedSamples.Add(iterationStopwatch.ElapsedMilliseconds);
                iterationSummaries.Add(new StressIterationSummary
                {
                    Index = i + 1,
                    Source = capture.Result.Source.ToString(),
                    ElapsedMs = iterationStopwatch.ElapsedMilliseconds,
                    TextLength = capture.Result.Text.Length,
                    Error = capture.Error,
                    Timings = capture.Timings
                });
                completed++;
                peak = MaxResourceSnapshot(peak, CaptureResourceSnapshot(options.MainProcessSampler));
            }

            if (delayMs > 0 && i < iterations - 1)
                Thread.Sleep(delayMs);
        }

        totalStopwatch.Stop();
        var after = CaptureResourceSnapshot(options.MainProcessSampler);
        peak = MaxResourceSnapshot(peak, after);

        return new TextCaptureStressReport
        {
            Timestamp = DateTimeOffset.Now,
            IterationsRequested = iterations,
            IterationsCompleted = completed,
            SuccessCount = successCount,
            ClipboardSuccessCount = clipboardSuccessCount,
            UiaSuccessCount = uiaSuccessCount,
            EmptyCount = emptyCount,
            ErrorCount = errorCount,
            TotalElapsedMs = totalStopwatch.ElapsedMilliseconds,
            AverageElapsedMs = elapsedSamples.Count == 0 ? 0 : (long)elapsedSamples.Average(),
            P95ElapsedMs = Percentile(elapsedSamples, 0.95),
            P99ElapsedMs = Percentile(elapsedSamples, 0.99),
            Before = before,
            After = after,
            Peak = peak,
            ElapsedBuckets = BuildElapsedBuckets(elapsedSamples),
            SlowestIteration = iterationSummaries
                .OrderByDescending(iteration => iteration.ElapsedMs)
                .FirstOrDefault() ?? new StressIterationSummary(),
            ClipboardStageSummaries = BuildClipboardStageSummaries(iterationSummaries),
            Warnings = BuildStressWarnings(before, after, peak)
        };
    }

    internal static BackgroundResourceMonitorReport RunBackgroundResourceMonitor(
        BackgroundResourceMonitorOptions? options = null)
    {
        options ??= new BackgroundResourceMonitorOptions();
        var durationSeconds = Math.Clamp(options.DurationSeconds, 5, 3600);
        var intervalMs = Math.Clamp(options.IntervalMs, 250, 60_000);
        var samplesRequested = Math.Max(2, (int)Math.Ceiling(durationSeconds * 1000d / intervalMs) + 1);
        var samples = new List<ResourceSnapshot>(samplesRequested);
        var stopwatch = Stopwatch.StartNew();
        ResourceSnapshot? previousSample = null;
        long previousElapsedMs = 0;

        while (samples.Count < samplesRequested)
        {
            var elapsedMs = stopwatch.ElapsedMilliseconds;
            var sample = CaptureResourceSnapshot(options.MainProcessSampler);
            if (previousSample != null)
            {
                var cpuIntervalMs = Math.Max(1, elapsedMs - previousElapsedMs);
                sample = WithCpuPercent(sample, previousSample, cpuIntervalMs);
            }
            samples.Add(sample);
            previousSample = sample;
            previousElapsedMs = elapsedMs;
            if (samples.Count >= samplesRequested)
                break;

            var remainingMs = durationSeconds * 1000L - stopwatch.ElapsedMilliseconds;
            if (remainingMs <= 0)
                break;

            Thread.Sleep((int)Math.Min(intervalMs, remainingMs));
        }

        stopwatch.Stop();
        var first = samples.FirstOrDefault() ?? new ResourceSnapshot();
        var last = samples.LastOrDefault() ?? first;
        var peak = samples.Aggregate(first, MaxResourceSnapshot);
        ForceFullCollectionForDiagnostics();
        var afterGc = CaptureResourceSnapshot(options.MainProcessSampler);

        return new BackgroundResourceMonitorReport
        {
            Timestamp = DateTimeOffset.Now,
            SamplesRequested = samplesRequested,
            SamplesCompleted = samples.Count,
            DurationMs = stopwatch.ElapsedMilliseconds,
            First = first,
            Last = last,
            AfterGc = afterGc,
            Peak = peak,
            Samples = samples,
            Warnings = BuildBackgroundMonitorWarnings(first, last, afterGc, peak)
        };
    }

    // ══════════════════════════════════════════════════════════════════
    //  Stress capture helper
    // ══════════════════════════════════════════════════════════════════

    internal static StressCaptureResult GetStressCaptureResult(bool allowClipboardFallback, bool useDeepSearch)
    {
        var hwnd = TextCaptureService.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || TextCaptureService.IsOwnProcessWindow(hwnd))
            return new StressCaptureResult(TextCaptureResult.Empty, "", new Dictionary<string, long>());

        try
        {
            var text = TextCaptureService.GetSelectedTextFromWindowViaWorker(
                hwnd,
                useDeepSearch,
                useDeepSearch ? UiaDeepTimeoutMs : Math.Min(UiaDeepTimeoutMs, 300));
            if (!string.IsNullOrEmpty(text))
                return new StressCaptureResult(
                    new TextCaptureResult(text, TextCaptureSource.UiAutomation),
                    "",
                    new Dictionary<string, long>());
        }
        catch (Exception ex)
        {
            if (!allowClipboardFallback || !ClipboardFallbackEnabled)
                return new StressCaptureResult(TextCaptureResult.Empty, ex.Message, new Dictionary<string, long>());
        }

        if (allowClipboardFallback && ClipboardFallbackEnabled)
        {
            var clipboard = TextCaptureService.GetSelectedTextViaClipboardResult(
                ClipboardTimeoutMs,
                TextCaptureService.IsScanCodePreferredForegroundProcess());
            return string.IsNullOrWhiteSpace(clipboard.Text)
                ? new StressCaptureResult(TextCaptureResult.Empty, clipboard.Error, clipboard.Timings)
                : new StressCaptureResult(
                    new TextCaptureResult(clipboard.Text, TextCaptureSource.Clipboard),
                    clipboard.Error,
                    clipboard.Timings);
        }

        return new StressCaptureResult(TextCaptureResult.Empty, "", new Dictionary<string, long>());
    }

    // ══════════════════════════════════════════════════════════════════
    //  Resource snapshots
    // ══════════════════════════════════════════════════════════════════

    internal static ResourceSnapshot CaptureResourceSnapshot(Func<MainProcessSnapshot>? mainProcessSampler = null)
    {
        using var current = Process.GetCurrentProcess();
        current.Refresh();
        var workerProcesses = GetUiaWorkerProcessSnapshots(current.Id);
        return new ResourceSnapshot
        {
            PrivateMemoryBytes = current.PrivateMemorySize64,
            WorkingSetBytes = current.WorkingSet64,
            ThreadCount = current.Threads.Count,
            HandleCount = current.HandleCount,
            TotalProcessorTimeMs = (long)current.TotalProcessorTime.TotalMilliseconds,
            UiaWorkerTotalProcessorTimeMs = TextCaptureService.UiaWorkers.TotalProcessorTimeMs,
            UiaWorkerProcessCount = workerProcesses.Count,
            UiaWorkerStartCount = TextCaptureService.UiaWorkers.ProcessStartCount,
            UiaWorkerTimeoutCount = TextCaptureService.UiaWorkers.TimeoutCount,
            UiaWorkerCooldownSkipCount = TextCaptureService.UiaWorkers.CooldownSkipCount,
            UiaWorkerRequestCount = TextCaptureService.UiaWorkers.RequestCount,
            WorkerProcesses = workerProcesses,
            ClipboardQueueLength = TextCaptureService._clipboardSta.QueueLength,
            ClipboardRestoreQueueLength = TextCaptureService.ClipboardRestores.PendingCount,
            ClipboardConsecutiveTimeouts = TextCaptureService._clipboardSta.ConsecutiveTimeouts,
            ClipboardRestoreConsecutiveTimeouts = TextCaptureService.ClipboardRestores.FailureCount,
            HandleTypeCounts = EnumerateHandleTypeCounts(),
            MainProcess = CaptureMainProcessSnapshot(mainProcessSampler)
        };
    }

    internal static ResourceSnapshot WithCpuPercent(
        ResourceSnapshot current,
        ResourceSnapshot previous,
        long intervalMs)
    {
        var cpuPercent = CalculateCpuPercent(
            current.TotalProcessorTimeMs - previous.TotalProcessorTimeMs,
            intervalMs);
        var workerCpuPercent = CalculateCpuPercent(
            current.UiaWorkerTotalProcessorTimeMs - previous.UiaWorkerTotalProcessorTimeMs,
            intervalMs);

        return new ResourceSnapshot
        {
            PrivateMemoryBytes = current.PrivateMemoryBytes,
            WorkingSetBytes = current.WorkingSetBytes,
            ThreadCount = current.ThreadCount,
            HandleCount = current.HandleCount,
            TotalProcessorTimeMs = current.TotalProcessorTimeMs,
            UiaWorkerTotalProcessorTimeMs = current.UiaWorkerTotalProcessorTimeMs,
            CpuPercent = cpuPercent,
            UiaWorkerCpuPercent = workerCpuPercent,
            PeakCpuPercent = Math.Max(current.PeakCpuPercent, cpuPercent),
            PeakUiaWorkerCpuPercent = Math.Max(current.PeakUiaWorkerCpuPercent, workerCpuPercent),
            UiaWorkerProcessCount = current.UiaWorkerProcessCount,
            UiaWorkerStartCount = current.UiaWorkerStartCount,
            UiaWorkerTimeoutCount = current.UiaWorkerTimeoutCount,
            UiaWorkerCooldownSkipCount = current.UiaWorkerCooldownSkipCount,
            UiaWorkerRequestCount = current.UiaWorkerRequestCount,
            WorkerProcesses = current.WorkerProcesses,
            ClipboardQueueLength = current.ClipboardQueueLength,
            ClipboardRestoreQueueLength = current.ClipboardRestoreQueueLength,
            ClipboardConsecutiveTimeouts = current.ClipboardConsecutiveTimeouts,
            ClipboardRestoreConsecutiveTimeouts = current.ClipboardRestoreConsecutiveTimeouts,
            HandleTypeCounts = current.HandleTypeCounts,
            MainProcess = current.MainProcess
        };
    }

    internal static double CalculateCpuPercent(long processorTimeDeltaMs, long elapsedMs)
    {
        if (processorTimeDeltaMs <= 0 || elapsedMs <= 0)
            return 0;

        return processorTimeDeltaMs * 100d / elapsedMs / Environment.ProcessorCount;
    }

    internal static MainProcessSnapshot CaptureMainProcessSnapshot(Func<MainProcessSnapshot>? sampler)
    {
        if (sampler is null)
            return new MainProcessSnapshot();

        try
        {
            return sampler();
        }
        catch
        {
            return new MainProcessSnapshot();
        }
    }

    internal static List<WorkerProcessSnapshot> GetUiaWorkerProcessSnapshots(int currentProcessId)
    {
        try
        {
            return Process.GetProcessesByName("FlowLing.UiaWorker.Fast")
                .Concat(Process.GetProcessesByName("FlowLing.UiaWorker.Deep"))
                .Select(process =>
                {
                    using (process)
                    {
                        var parentProcessId = GetParentProcessId(process);
                        return new WorkerProcessSnapshot
                        {
                            ProcessId = process.Id,
                            ParentProcessId = parentProcessId,
                            IsOwnedByCurrentProcess = parentProcessId == currentProcessId,
                            StartTime = TryGetProcessStartTime(process),
                            TotalProcessorTimeMs = TryGetTotalProcessorTimeMs(process)
                        };
                    }
                })
                .OrderBy(worker => worker.ProcessId)
                .ToList();
        }
        catch
        {
            return new List<WorkerProcessSnapshot>();
        }
    }

    internal static ResourceSnapshot MaxResourceSnapshot(ResourceSnapshot left, ResourceSnapshot right)
    {
        return new ResourceSnapshot
        {
            PrivateMemoryBytes = Math.Max(left.PrivateMemoryBytes, right.PrivateMemoryBytes),
            WorkingSetBytes = Math.Max(left.WorkingSetBytes, right.WorkingSetBytes),
            ThreadCount = Math.Max(left.ThreadCount, right.ThreadCount),
            HandleCount = Math.Max(left.HandleCount, right.HandleCount),
            UiaWorkerProcessCount = Math.Max(left.UiaWorkerProcessCount, right.UiaWorkerProcessCount),
            UiaWorkerStartCount = Math.Max(left.UiaWorkerStartCount, right.UiaWorkerStartCount),
            UiaWorkerTimeoutCount = Math.Max(left.UiaWorkerTimeoutCount, right.UiaWorkerTimeoutCount),
            UiaWorkerCooldownSkipCount = Math.Max(left.UiaWorkerCooldownSkipCount, right.UiaWorkerCooldownSkipCount),
            UiaWorkerRequestCount = Math.Max(left.UiaWorkerRequestCount, right.UiaWorkerRequestCount),
            TotalProcessorTimeMs = Math.Max(left.TotalProcessorTimeMs, right.TotalProcessorTimeMs),
            UiaWorkerTotalProcessorTimeMs = Math.Max(left.UiaWorkerTotalProcessorTimeMs, right.UiaWorkerTotalProcessorTimeMs),
            CpuPercent = Math.Max(left.CpuPercent, right.CpuPercent),
            UiaWorkerCpuPercent = Math.Max(left.UiaWorkerCpuPercent, right.UiaWorkerCpuPercent),
            PeakCpuPercent = Math.Max(left.PeakCpuPercent, right.PeakCpuPercent),
            PeakUiaWorkerCpuPercent = Math.Max(left.PeakUiaWorkerCpuPercent, right.PeakUiaWorkerCpuPercent),
            ClipboardQueueLength = Math.Max(left.ClipboardQueueLength, right.ClipboardQueueLength),
            ClipboardRestoreQueueLength = Math.Max(left.ClipboardRestoreQueueLength, right.ClipboardRestoreQueueLength),
            ClipboardConsecutiveTimeouts = Math.Max(left.ClipboardConsecutiveTimeouts, right.ClipboardConsecutiveTimeouts),
            ClipboardRestoreConsecutiveTimeouts = Math.Max(left.ClipboardRestoreConsecutiveTimeouts, right.ClipboardRestoreConsecutiveTimeouts),
            HandleTypeCounts = MaxHandleTypeCounts(left.HandleTypeCounts, right.HandleTypeCounts),
            MainProcess = MaxMainProcessSnapshot(left.MainProcess, right.MainProcess),
            WorkerProcesses = left.UiaWorkerProcessCount >= right.UiaWorkerProcessCount
                ? left.WorkerProcesses
                : right.WorkerProcesses
        };
    }

    internal static Dictionary<string, int> MaxHandleTypeCounts(
        Dictionary<string, int> left, Dictionary<string, int> right)
    {
        var merged = new Dictionary<string, int>(left);
        foreach (var (key, value) in right)
        {
            merged.TryGetValue(key, out var existing);
            merged[key] = Math.Max(existing, value);
        }
        return merged;
    }

    internal static MainProcessSnapshot MaxMainProcessSnapshot(MainProcessSnapshot left, MainProcessSnapshot right)
    {
        return new MainProcessSnapshot
        {
            ApplicationWindows = Math.Max(left.ApplicationWindows, right.ApplicationWindows),
            MainWindows = Math.Max(left.MainWindows, right.MainWindows),
            DiagnosticsWindows = Math.Max(left.DiagnosticsWindows, right.DiagnosticsWindows),
            BallWindows = Math.Max(left.BallWindows, right.BallWindows),
            SelectionPollTicks = Math.Max(left.SelectionPollTicks, right.SelectionPollTicks),
            IsSelectionPolling = left.IsSelectionPolling || right.IsSelectionPolling
        };
    }

    // ══════════════════════════════════════════════════════════════════
    //  Handle enumeration (kernel object type index → name)
    // ══════════════════════════════════════════════════════════════════

    internal static void PopulateTypeIndexMapFromKernel()
    {
        IntPtr tempBuffer = IntPtr.Zero;
        int actualLength = 0;

        try
        {
            var tempBufferSize = 0x40000;

            for (var attempt = 0; attempt < 3; attempt++)
            {
                tempBuffer = Marshal.AllocHGlobal(tempBufferSize);
                var status = NtQueryObject(
                    IntPtr.Zero, ObjectAllTypesInformation,
                    tempBuffer, tempBufferSize, out actualLength);
                if (status == STATUS_SUCCESS)
                    break;

                Marshal.FreeHGlobal(tempBuffer);
                tempBuffer = IntPtr.Zero;
                if (status == STATUS_INFO_LENGTH_MISMATCH)
                    tempBufferSize = Math.Max(actualLength, tempBufferSize * 2);
                else
                {
                    _typeMapBootstrapError = $"NtQueryObject failed: status=0x{status:X8}";
                    return;
                }
            }

            if (tempBuffer == IntPtr.Zero)
            {
                _typeMapBootstrapError = "NtQueryObject buffer=null";
                return;
            }

            var numberOfTypes = Marshal.ReadInt32(tempBuffer);
            if (numberOfTypes <= 0 || numberOfTypes > 256)
            {
                Marshal.FreeHGlobal(tempBuffer);
                _typeMapBootstrapError = $"numberOfTypes out of range: {numberOfTypes}";
                return;
            }

            var bufferStartVal = tempBuffer.ToInt64();
            var bufferEndVal = bufferStartVal + actualLength;
            var headerSize = IntPtr.Size == 8 ? 8 : 4;
            var entryPtr = IntPtr.Add(tempBuffer, headerSize);

            // Scan candidate entry sizes. Pick the one that produces the most
            // valid TypeName+TypeIndex pairs (majority voting).
            var bestResolved = 0;
            var bestEntrySize = 0;
            var bestCache = new Dictionary<int, string>();

            for (var candidateSize = 0x60; candidateSize <= 0xC0; candidateSize += 4)
            {
                var localCache = new Dictionary<int, string>();
                for (var i = 0; i < numberOfTypes; i++)
                {
                    var entryOffset = i * candidateSize;
                    if (entryOffset + candidateSize > actualLength - headerSize)
                        break;

                    var currentEntry = IntPtr.Add(entryPtr, entryOffset);
                    var length = Marshal.ReadInt16(currentEntry);
                    var maxLength = Marshal.ReadInt16(currentEntry, 2);
                    var nameBuffer = Marshal.ReadIntPtr(currentEntry, 8);

                    var nameBufVal = nameBuffer.ToInt64();
                    if (length <= 0 || length > maxLength || maxLength > 256
                        || nameBufVal < bufferStartVal || nameBufVal + length >= bufferEndVal)
                        continue;

                    string? typeName = null;
                    try { typeName = Marshal.PtrToStringUni(nameBuffer, length / 2); }
                    catch { continue; }
                    if (string.IsNullOrWhiteSpace(typeName))
                        continue;

                    var typeIndex = -1;
                    for (var off = 0x40; off < candidateSize; off++)
                    {
                        var b = Marshal.ReadByte(currentEntry, off);
                        if (b >= 2 && b < 128)
                        {
                            typeIndex = b;
                            break;
                        }
                    }
                    if (typeIndex < 0)
                        continue;
                    if (localCache.ContainsKey(typeIndex))
                        continue; // duplicate index = wrong entry size

                    localCache[typeIndex] = typeName;
                }

                if (localCache.Count > bestResolved)
                {
                    bestResolved = localCache.Count;
                    bestEntrySize = candidateSize;
                    bestCache = localCache;
                }
            }

            Marshal.FreeHGlobal(tempBuffer);

            if (bestResolved >= 5)
            {
                foreach (var kv in bestCache)
                    HandleTypeNameCache.TryAdd(kv.Key, kv.Value);
                _typeMapBootstrapError = null;
            }
            else
            {
                _typeMapBootstrapError = $"Best candidate size 0x{bestEntrySize:x} only resolved {bestResolved}/{numberOfTypes} types";
            }
        }
        catch (Exception ex)
        {
            if (tempBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(tempBuffer);
            _typeMapBootstrapError = $"PopulateTypeIndexMapFromKernel exception: {ex.GetType().Name}";
        }
    }

    internal static Dictionary<string, int> EnumerateHandleTypeCounts()
    {
        var result = new Dictionary<string, int>();
        var currentPid = Environment.ProcessId;

        // Bootstrap the type index → name cache from the kernel once.
        // This uses ObjectAllTypesInformation which needs zero handles — it queries
        // the kernel's object type directory directly. If it succeeds, per-handle
        // DuplicateHandle resolution is never needed.
        if (HandleTypeNameCache.IsEmpty)
            PopulateTypeIndexMapFromKernel();

        try
        {
            var typeIndexCounts = new Dictionary<int, int>();

            var bufferSize = 0x200000; // 2 MB initial buffer
            IntPtr buffer = IntPtr.Zero;

            for (var attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    buffer = Marshal.AllocHGlobal(bufferSize);
                    var status = NtQuerySystemInformation(
                        SystemExtendedHandleInformation, buffer, bufferSize, out var returnLength);

                    if (status == STATUS_SUCCESS)
                        break;

                    Marshal.FreeHGlobal(buffer);
                    buffer = IntPtr.Zero;

                    if (status == STATUS_INFO_LENGTH_MISMATCH)
                        bufferSize = Math.Max(returnLength, bufferSize * 2);
                    else
                        return result;
                }
                catch
                {
                    if (buffer != IntPtr.Zero)
                    {
                        Marshal.FreeHGlobal(buffer);
                        buffer = IntPtr.Zero;
                    }
                    return result;
                }
            }

            if (buffer == IntPtr.Zero)
                return result;

            try
            {
                var info = Marshal.PtrToStructure<SYSTEM_HANDLE_INFORMATION_EX>(buffer);
                var handleCount = info.NumberOfHandles.ToInt64();
                var entrySize = Marshal.SizeOf<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>();
                var entriesPtr = IntPtr.Add(buffer, IntPtr.Size * 2);

                for (long i = 0; i < handleCount; i++)
                {
                    var entryPtr = IntPtr.Add(entriesPtr, (int)(i * entrySize));
                    var entry = Marshal.PtrToStructure<SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX>(entryPtr);

                    var entryPid = entry.UniqueProcessId.ToInt32();
                    var typeIndex = entry.ObjectTypeIndex;
                    var isOurs = entryPid == currentPid;

                    if (isOurs)
                    {
                        typeIndexCounts.TryGetValue(typeIndex, out var count);
                        typeIndexCounts[typeIndex] = count + 1;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            // Build result using cached names
            foreach (var (typeIndex, count) in typeIndexCounts)
            {
                var typeName = HandleTypeNameCache.GetValueOrDefault(typeIndex, $"Type_0x{typeIndex:X}");
                result[typeName] = count;
            }
        }
        catch
        {
            // Never let handle enumeration crash the snapshot
        }

        return result;
    }

    // ══════════════════════════════════════════════════════════════════
    //  Warning builders
    // ══════════════════════════════════════════════════════════════════

    internal static List<string> BuildStressWarnings(
        ResourceSnapshot before,
        ResourceSnapshot after,
        ResourceSnapshot peak)
    {
        var warnings = new List<string>();
        if (after.ThreadCount - before.ThreadCount > 2)
            warnings.Add($"Thread count increased by {after.ThreadCount - before.ThreadCount}; possible worker or STA thread leak.");
        if (after.HandleCount - before.HandleCount > 100)
            warnings.Add($"Handle count increased by {after.HandleCount - before.HandleCount}; possible native resource leak.");
        if (after.PrivateMemoryBytes - before.PrivateMemoryBytes > 32L * 1024 * 1024)
            warnings.Add("Private memory increased by more than 32 MB during the stress test.");
        if (after.ClipboardRestoreQueueLength > before.ClipboardRestoreQueueLength + 2)
            warnings.Add($"Clipboard restore queue increased to {after.ClipboardRestoreQueueLength}; possible restore backlog.");
        if (after.MainProcess.ApplicationWindows > before.MainProcess.ApplicationWindows)
            warnings.Add($"Application window count increased by {after.MainProcess.ApplicationWindows - before.MainProcess.ApplicationWindows}.");
        if (peak.UiaWorkerProcessCount > 2)
            warnings.Add($"Observed {peak.UiaWorkerProcessCount} FlowLing.UiaWorker processes; expected at most 2 (Fast + Deep).");
        if (after.UiaWorkerTimeoutCount > before.UiaWorkerTimeoutCount)
            warnings.Add($"UIA worker timed out {after.UiaWorkerTimeoutCount - before.UiaWorkerTimeoutCount} time(s); the foreground application likely has a slow or unstable UIA provider.");
        if (after.UiaWorkerCooldownSkipCount > before.UiaWorkerCooldownSkipCount)
            warnings.Add($"Skipped {after.UiaWorkerCooldownSkipCount - before.UiaWorkerCooldownSkipCount} UIA request(s) due to timeout cooldown; this prevents repeated worker restarts on the same slow window.");
        var orphanWorkers = peak.WorkerProcesses
            .Where(worker => !worker.IsOwnedByCurrentProcess)
            .Select(worker => worker.ProcessId)
            .ToList();
        if (orphanWorkers.Count > 0)
            warnings.Add($"Observed orphan FlowLing.UiaWorker process IDs: {string.Join(", ", orphanWorkers)}.");
        if (_typeMapBootstrapError is { } err)
            warnings.Add($"HandleTypeMap bootstrap failed: {err}");
        return warnings;
    }

    internal static List<string> BuildBackgroundMonitorWarnings(
        ResourceSnapshot first,
        ResourceSnapshot last,
        ResourceSnapshot afterGc,
        ResourceSnapshot peak)
    {
        var warnings = new List<string>();
        if (last.PrivateMemoryBytes - first.PrivateMemoryBytes > 32L * 1024 * 1024)
            warnings.Add("Private memory increased by more than 32 MB during background monitoring.");
        if (afterGc.PrivateMemoryBytes - first.PrivateMemoryBytes > 32L * 1024 * 1024)
            warnings.Add("Private memory remained more than 32 MB above baseline after diagnostic GC.");
        if (last.WorkingSetBytes - first.WorkingSetBytes > 64L * 1024 * 1024)
            warnings.Add("Working set increased by more than 64 MB during background monitoring.");
        if (last.ThreadCount - first.ThreadCount > 2)
            warnings.Add($"Thread count increased by {last.ThreadCount - first.ThreadCount} during background monitoring.");
        if (afterGc.ThreadCount - first.ThreadCount > 2)
            warnings.Add($"Thread count remained {afterGc.ThreadCount - first.ThreadCount} above baseline after diagnostic GC.");
        if (last.HandleCount - first.HandleCount > 100)
            warnings.Add($"Handle count increased by {last.HandleCount - first.HandleCount} during background monitoring.");
        if (afterGc.HandleCount - first.HandleCount > 100)
            warnings.Add($"Handle count remained {afterGc.HandleCount - first.HandleCount} above baseline after diagnostic GC.");
        if (peak.PeakCpuPercent > 10)
            warnings.Add($"FlowLing.App peak CPU reached {peak.PeakCpuPercent:0.0}% during background monitoring.");
        if (peak.PeakUiaWorkerCpuPercent > 10)
            warnings.Add($"FlowLing.UiaWorker peak CPU reached {peak.PeakUiaWorkerCpuPercent:0.0}% during background monitoring.");
        if (last.ClipboardQueueLength > first.ClipboardQueueLength + 2 ||
            last.ClipboardRestoreQueueLength > first.ClipboardRestoreQueueLength + 2)
        {
            warnings.Add("Clipboard STA queue increased during background monitoring.");
        }
        if (peak.UiaWorkerProcessCount > 2)
            warnings.Add($"Observed {peak.UiaWorkerProcessCount} FlowLing.UiaWorker processes during background monitoring; expected at most 2 (Fast + Deep).");
        if (last.UiaWorkerStartCount > first.UiaWorkerStartCount)
            warnings.Add($"UIA worker started {last.UiaWorkerStartCount - first.UiaWorkerStartCount} time(s) during background monitoring.");
        if (last.UiaWorkerTimeoutCount > first.UiaWorkerTimeoutCount)
            warnings.Add($"UIA worker timed out {last.UiaWorkerTimeoutCount - first.UiaWorkerTimeoutCount} time(s) during background monitoring.");
        if (_typeMapBootstrapError is { } err)
            warnings.Add($"HandleTypeMap bootstrap failed: {err}");
        return warnings;
    }

    internal static void ForceFullCollectionForDiagnostics()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // ══════════════════════════════════════════════════════════════════
    //  Statistics helpers
    // ══════════════════════════════════════════════════════════════════

    internal static StressElapsedBuckets BuildElapsedBuckets(List<long> samples)
    {
        return new StressElapsedBuckets
        {
            Under100Ms = samples.Count(value => value < 100),
            From100To500Ms = samples.Count(value => value >= 100 && value < 500),
            From500To1500Ms = samples.Count(value => value >= 500 && value < 1500),
            AtLeast1500Ms = samples.Count(value => value >= 1500)
        };
    }

    internal static List<ClipboardStageSummary> BuildClipboardStageSummaries(
        IReadOnlyCollection<StressIterationSummary> iterations)
    {
        return iterations
            .SelectMany(iteration => iteration.Timings)
            .Where(pair => !pair.Key.EndsWith(".Started", StringComparison.Ordinal))
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var values = group.Select(pair => pair.Value).ToList();
                return new ClipboardStageSummary
                {
                    Stage = group.Key,
                    Count = values.Count,
                    AverageMs = values.Count == 0 ? 0 : (long)values.Average(),
                    MaxMs = values.Count == 0 ? 0 : values.Max()
                };
            })
            .ToList();
    }

    internal static long Percentile(List<long> samples, double percentile)
    {
        if (samples.Count == 0)
            return 0;

        samples.Sort();
        var index = (int)Math.Ceiling(percentile * samples.Count) - 1;
        return samples[Math.Clamp(index, 0, samples.Count - 1)];
    }

    // ══════════════════════════════════════════════════════════════════
    //  Process / window helpers
    // ══════════════════════════════════════════════════════════════════

    internal static int GetParentProcessId(Process process)
    {
        try
        {
            var info = new PROCESS_BASIC_INFORMATION();
            var status = NtQueryInformationProcess(
                process.Handle,
                0,
                ref info,
                Marshal.SizeOf<PROCESS_BASIC_INFORMATION>(),
                out _);
            return status == 0 ? info.InheritedFromUniqueProcessId.ToInt32() : -1;
        }
        catch
        {
            return -1;
        }
    }

    internal static DateTimeOffset TryGetProcessStartTime(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime);
        }
        catch
        {
            return DateTimeOffset.MinValue;
        }
    }

    internal static long TryGetTotalProcessorTimeMs(Process process)
    {
        try
        {
            return (long)process.TotalProcessorTime.TotalMilliseconds;
        }
        catch
        {
            return 0;
        }
    }

    internal static FocusedElementSnapshot GetFocusedElementDiagnostics(IntPtr foregroundHwnd)
    {
        var focusedHwnd = GetFocusedChildHwnd(foregroundHwnd);
        if (focusedHwnd == IntPtr.Zero)
        {
            return new FocusedElementSnapshot(IntPtr.Zero, new FocusedElementDiagnostics
            {
                Hwnd = "<empty>",
                Error = foregroundHwnd == IntPtr.Zero ? "No foreground window." : "No focused child hwnd."
            });
        }

        var className = GetClassNameText(focusedHwnd);
        var name = "";
        var controlType = "";
        var hasTextPattern = false;
        var error = "UIA element details are captured by the worker only.";

        return new FocusedElementSnapshot(focusedHwnd, new FocusedElementDiagnostics
        {
            Hwnd = $"0x{focusedHwnd.ToInt64():X}",
            ClassName = className,
            Name = name,
            ControlType = controlType,
            HasTextPattern = hasTextPattern,
            Error = error
        });
    }

    internal static IntPtr GetFocusedChildHwnd(IntPtr foregroundHwnd)
    {
        if (foregroundHwnd == IntPtr.Zero)
            return IntPtr.Zero;

        var threadId = TextCaptureService.GetWindowThreadProcessId(foregroundHwnd, out _);
        var info = new GUITHREADINFO
        {
            cbSize = Marshal.SizeOf<GUITHREADINFO>()
        };

        if (!GetGUIThreadInfo(threadId, ref info))
            return foregroundHwnd;

        return info.hwndFocus != IntPtr.Zero ? info.hwndFocus : foregroundHwnd;
    }

    internal static string GetWindowTitle(IntPtr hwnd)
    {
        var length = GetWindowTextLength(hwnd);
        if (length <= 0)
            return "";

        var builder = new StringBuilder(length + 1);
        return GetWindowText(hwnd, builder, builder.Capacity) > 0 ? builder.ToString() : "";
    }

    internal static string GetClassNameText(IntPtr hwnd)
    {
        var builder = new StringBuilder(256);
        return GetClassName(hwnd, builder, builder.Capacity) > 0 ? builder.ToString() : "";
    }

    internal static bool IsCurrentProcessElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static bool TryIsProcessElevated(Process process, out bool elevated)
    {
        elevated = false;
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(process.Handle, TOKEN_QUERY, out token))
                return false;

            var elevation = new TOKEN_ELEVATION();
            var size = Marshal.SizeOf<TOKEN_ELEVATION>();
            if (!GetTokenInformation(token, TOKEN_INFORMATION_CLASS.TokenElevation, ref elevation, size, out _))
                return false;

            elevated = elevation.TokenIsElevated != 0;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (token != IntPtr.Zero)
                CloseHandle(token);
        }
    }

    // ══════════════════════════════════════════════════════════════════
    //  Native interop (diagnostics-only)
    // ══════════════════════════════════════════════════════════════════

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, int desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, TOKEN_INFORMATION_CLASS tokenInformationClass,
        ref TOKEN_ELEVATION tokenInformation, int tokenInformationLength, out int returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        ref PROCESS_BASIC_INFORMATION processInformation,
        int processInformationLength,
        out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryObject(
        IntPtr handle,
        int objectInformationClass,
        IntPtr objectInformation,
        int objectInformationLength,
        out int returnLength);

    // ══════════════════════════════════════════════════════════════════
    //  Native constants (diagnostics-only)
    // ══════════════════════════════════════════════════════════════════

    private const int TOKEN_QUERY = 0x0008;
    private const int SystemExtendedHandleInformation = 0x40;
    private const int ObjectAllTypesInformation = 3;
    private const int STATUS_SUCCESS = 0x00000000;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    // ══════════════════════════════════════════════════════════════════
    //  Native structs (diagnostics-only)
    // ══════════════════════════════════════════════════════════════════

    private enum TOKEN_INFORMATION_CLASS
    {
        TokenElevation = 20
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_ELEVATION
    {
        public int TokenIsElevated;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_BASIC_INFORMATION
    {
        public IntPtr Reserved1;
        public IntPtr PebBaseAddress;
        public IntPtr Reserved2_0;
        public IntPtr Reserved2_1;
        public IntPtr UniqueProcessId;
        public IntPtr InheritedFromUniqueProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_HANDLE_TABLE_ENTRY_INFO_EX
    {
        public IntPtr Object;
        public IntPtr UniqueProcessId;
        public IntPtr HandleValue;
        public uint GrantedAccess;
        public ushort CreatorBackTraceIndex;
        public ushort ObjectTypeIndex;
        public uint HandleAttributes;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_HANDLE_INFORMATION_EX
    {
        public IntPtr NumberOfHandles;
        public IntPtr Reserved;
    }
}
