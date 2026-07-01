using System.Text;

namespace FlowLing.Core.Models;

public sealed class TextCaptureStressOptions
{
    public int Iterations { get; init; } = 30;
    public int DelayMs { get; init; } = 100;
    public bool UseClipboardFallback { get; init; } = true;
    public Func<MainProcessSnapshot>? MainProcessSampler { get; init; }
}

public sealed class TextCaptureStressReport
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public int IterationsRequested { get; init; }
    public int IterationsCompleted { get; init; }
    public int SuccessCount { get; init; }
    public int ClipboardSuccessCount { get; init; }
    public int UiaSuccessCount { get; init; }
    public int EmptyCount { get; init; }
    public int ErrorCount { get; init; }
    public long TotalElapsedMs { get; init; }
    public long AverageElapsedMs { get; init; }
    public long P95ElapsedMs { get; init; }
    public long P99ElapsedMs { get; init; }
    public ResourceSnapshot Before { get; init; } = new();
    public ResourceSnapshot After { get; init; } = new();
    public ResourceSnapshot Peak { get; init; } = new();
    public StressElapsedBuckets ElapsedBuckets { get; init; } = new();
    public StressIterationSummary SlowestIteration { get; init; } = new();
    public List<ClipboardStageSummary> ClipboardStageSummaries { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    public string ToReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FlowLing Text Capture Stress Diagnostics");
        sb.AppendLine($"Time: {Timestamp:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"IterationsRequested: {IterationsRequested}");
        sb.AppendLine($"IterationsCompleted: {IterationsCompleted}");
        sb.AppendLine($"TotalElapsed: {TotalElapsedMs}ms");
        sb.AppendLine($"AverageElapsed: {AverageElapsedMs}ms");
        sb.AppendLine($"P95Elapsed: {P95ElapsedMs}ms");
        sb.AppendLine($"P99Elapsed: {P99ElapsedMs}ms");
        sb.AppendLine();
        sb.AppendLine("Elapsed Buckets:");
        sb.AppendLine($"<100ms: {ElapsedBuckets.Under100Ms}");
        sb.AppendLine($"100-500ms: {ElapsedBuckets.From100To500Ms}");
        sb.AppendLine($"500-1500ms: {ElapsedBuckets.From500To1500Ms}");
        sb.AppendLine($">=1500ms: {ElapsedBuckets.AtLeast1500Ms}");
        sb.AppendLine();
        sb.AppendLine("Slowest Iteration:");
        sb.AppendLine($"Index: {SlowestIteration.Index}");
        sb.AppendLine($"Source: {SlowestIteration.Source}");
        sb.AppendLine($"Elapsed: {SlowestIteration.ElapsedMs}ms");
        sb.AppendLine($"TextLength: {SlowestIteration.TextLength}");
        sb.AppendLine($"Error: {ValueOrEmpty(SlowestIteration.Error)}");
        if (SlowestIteration.Timings.Count > 0)
        {
            sb.AppendLine("Timing:");
            foreach (var timing in SlowestIteration.Timings)
                sb.AppendLine($"  {timing.Key}: {timing.Value}ms");
        }
        sb.AppendLine();
        sb.AppendLine("Capture Results:");
        sb.AppendLine($"Success: {SuccessCount}");
        sb.AppendLine($"UIA: {UiaSuccessCount}");
        sb.AppendLine($"Clipboard: {ClipboardSuccessCount}");
        sb.AppendLine($"Empty: {EmptyCount}");
        sb.AppendLine($"Errors: {ErrorCount}");
        sb.AppendLine();
        AppendSnapshot(sb, "Before", Before);
        AppendSnapshot(sb, "After", After);
        AppendSnapshot(sb, "Peak", Peak);
        AppendMainProcess(sb);
        sb.AppendLine("Resource Delta:");
        sb.AppendLine($"PrivateMemory: {FormatBytes(After.PrivateMemoryBytes - Before.PrivateMemoryBytes)}");
        sb.AppendLine($"Threads: {After.ThreadCount - Before.ThreadCount}");
        sb.AppendLine($"Handles: {After.HandleCount - Before.HandleCount}");
        sb.AppendLine($"UiaWorkerProcesses: {After.UiaWorkerProcessCount - Before.UiaWorkerProcessCount}");
        sb.AppendLine($"UiaWorkerStarts: {After.UiaWorkerStartCount - Before.UiaWorkerStartCount}");
        sb.AppendLine($"UiaWorkerTimeouts: {After.UiaWorkerTimeoutCount - Before.UiaWorkerTimeoutCount}");
        sb.AppendLine($"UiaWorkerCooldownSkips: {After.UiaWorkerCooldownSkipCount - Before.UiaWorkerCooldownSkipCount}");
        sb.AppendLine($"UiaWorkerRequests: {After.UiaWorkerRequestCount - Before.UiaWorkerRequestCount}");
        sb.AppendLine();
        AppendHandleTypeDelta(sb, Before.HandleTypeCounts, After.HandleTypeCounts);
        sb.AppendLine("Clipboard Stage Summary:");
        if (ClipboardStageSummaries.Count == 0)
        {
            sb.AppendLine("- <none>");
        }
        else
        {
            foreach (var stage in ClipboardStageSummaries)
            {
                sb.AppendLine($"- {stage.Stage}: count={stage.Count}, avg={stage.AverageMs}ms, max={stage.MaxMs}ms");
            }
        }
        sb.AppendLine();
        sb.AppendLine("Worker Processes:");
        AppendWorkerProcesses(sb, Peak.WorkerProcesses);
        sb.AppendLine();
        sb.AppendLine("Warnings:");
        if (Warnings.Count == 0)
            sb.AppendLine("- <none>");
        else
            foreach (var warning in Warnings)
                sb.AppendLine($"- {warning}");

        return sb.ToString();
    }

    private static void AppendWorkerProcesses(StringBuilder sb, IReadOnlyList<WorkerProcessSnapshot> workers)
    {
        if (workers.Count == 0)
        {
            sb.AppendLine("- <none>");
            return;
        }

        foreach (var worker in workers)
        {
            sb.AppendLine(
                $"- PID={worker.ProcessId}, ParentPID={worker.ParentProcessId}, OwnedByCurrent={worker.IsOwnedByCurrentProcess.ToString().ToLowerInvariant()}, Started={worker.StartTime:yyyy-MM-dd HH:mm:ss zzz}");
        }
    }

    private static void AppendSnapshot(StringBuilder sb, string title, ResourceSnapshot snapshot)
    {
        sb.AppendLine($"{title}:");
        sb.AppendLine($"PrivateMemory: {FormatBytes(snapshot.PrivateMemoryBytes)}");
        sb.AppendLine($"WorkingSet: {FormatBytes(snapshot.WorkingSetBytes)}");
        sb.AppendLine($"Threads: {snapshot.ThreadCount}");
        sb.AppendLine($"Handles: {snapshot.HandleCount}");
        sb.AppendLine($"UiaWorkerProcesses: {snapshot.UiaWorkerProcessCount}");
        sb.AppendLine($"UiaWorkerStarts: {snapshot.UiaWorkerStartCount}");
        sb.AppendLine($"UiaWorkerTimeouts: {snapshot.UiaWorkerTimeoutCount}");
        sb.AppendLine($"UiaWorkerCooldownSkips: {snapshot.UiaWorkerCooldownSkipCount}");
        sb.AppendLine($"UiaWorkerRequests: {snapshot.UiaWorkerRequestCount}");
        sb.AppendLine($"ClipboardQueueLength: {snapshot.ClipboardQueueLength}");
        sb.AppendLine($"ClipboardRestoreQueueLength: {snapshot.ClipboardRestoreQueueLength}");
        sb.AppendLine($"ClipboardConsecutiveTimeouts: {snapshot.ClipboardConsecutiveTimeouts}");
        sb.AppendLine($"ClipboardRestoreConsecutiveTimeouts: {snapshot.ClipboardRestoreConsecutiveTimeouts}");
        AppendHandleTypeCounts(sb, snapshot.HandleTypeCounts);
        sb.AppendLine();
    }

    private static void AppendHandleTypeCounts(StringBuilder sb, Dictionary<string, int> handleTypeCounts)
    {
        sb.AppendLine("HandleTypeCounts:");
        if (handleTypeCounts.Count == 0)
        {
            sb.AppendLine("  - <none>");
            return;
        }
        foreach (var (typeName, count) in handleTypeCounts
                     .OrderByDescending(kv => kv.Value)
                     .ThenBy(kv => kv.Key, StringComparer.Ordinal))
            sb.AppendLine($"  - {typeName}: {count}");
    }

    private static void AppendHandleTypeDelta(StringBuilder sb,
        Dictionary<string, int> before, Dictionary<string, int> after)
    {
        var allTypes = new HashSet<string>(before.Keys);
        foreach (var key in after.Keys)
            allTypes.Add(key);

        var hasDelta = false;
        foreach (var type in allTypes.OrderBy(t => t, StringComparer.Ordinal))
        {
            var firstCount = before.GetValueOrDefault(type, 0);
            var lastCount = after.GetValueOrDefault(type, 0);
            var delta = lastCount - firstCount;
            if (delta != 0)
            {
                if (!hasDelta)
                {
                    sb.AppendLine("HandleType Delta (After - Before):");
                    hasDelta = true;
                }
                sb.AppendLine($"  - {type}: {delta:+0;-0;0}");
            }
        }
        if (!hasDelta)
            sb.AppendLine("HandleType Delta (After - Before): <none>");
        sb.AppendLine();
    }

    private void AppendMainProcess(StringBuilder sb)
    {
        sb.AppendLine("Main Process:");
        sb.AppendLine($"ApplicationWindows: {After.MainProcess.ApplicationWindows}");
        sb.AppendLine($"MainWindows: {After.MainProcess.MainWindows}");
        sb.AppendLine($"DiagnosticsWindows: {After.MainProcess.DiagnosticsWindows}");
        sb.AppendLine($"BallWindows: {After.MainProcess.BallWindows}");
        sb.AppendLine($"ApplicationWindowsDelta: {After.MainProcess.ApplicationWindows - Before.MainProcess.ApplicationWindows}");
        sb.AppendLine($"DiagnosticsWindowsDelta: {After.MainProcess.DiagnosticsWindows - Before.MainProcess.DiagnosticsWindows}");
        sb.AppendLine();
    }

    private static string FormatBytes(long bytes)
    {
        var sign = bytes < 0 ? "-" : "";
        var absolute = Math.Abs(bytes);
        return absolute >= 1024 * 1024
            ? $"{sign}{absolute / 1024d / 1024d:0.0} MB"
            : $"{sign}{absolute / 1024d:0.0} KB";
    }

    private static string ValueOrEmpty(string value)
    {
        return string.IsNullOrWhiteSpace(value) ? "<empty>" : value;
    }
}

public sealed class StressElapsedBuckets
{
    public int Under100Ms { get; init; }
    public int From100To500Ms { get; init; }
    public int From500To1500Ms { get; init; }
    public int AtLeast1500Ms { get; init; }
}

public sealed class StressIterationSummary
{
    public int Index { get; init; }
    public string Source { get; init; } = "None";
    public long ElapsedMs { get; init; }
    public int TextLength { get; init; }
    public string Error { get; init; } = "";
    public Dictionary<string, long> Timings { get; init; } = new();
}

public sealed class ClipboardStageSummary
{
    public string Stage { get; init; } = "";
    public int Count { get; init; }
    public long AverageMs { get; init; }
    public long MaxMs { get; init; }
}

public sealed class ResourceSnapshot
{
    public long PrivateMemoryBytes { get; init; }
    public long WorkingSetBytes { get; init; }
    public int ThreadCount { get; init; }
    public int HandleCount { get; init; }
    public long TotalProcessorTimeMs { get; init; }
    public long UiaWorkerTotalProcessorTimeMs { get; init; }
    public double CpuPercent { get; init; }
    public double UiaWorkerCpuPercent { get; init; }
    public double PeakCpuPercent { get; init; }
    public double PeakUiaWorkerCpuPercent { get; init; }
    public int UiaWorkerProcessCount { get; init; }
    public int UiaWorkerStartCount { get; init; }
    public int UiaWorkerTimeoutCount { get; init; }
    public int UiaWorkerCooldownSkipCount { get; init; }
    public long UiaWorkerRequestCount { get; init; }
    public List<WorkerProcessSnapshot> WorkerProcesses { get; init; } = new();
    public int ClipboardQueueLength { get; init; }
    public int ClipboardRestoreQueueLength { get; init; }
    public int ClipboardConsecutiveTimeouts { get; init; }
    public int ClipboardRestoreConsecutiveTimeouts { get; init; }
    public Dictionary<string, int> HandleTypeCounts { get; init; } = new();
    public MainProcessSnapshot MainProcess { get; init; } = new();
}

public sealed class WorkerProcessSnapshot
{
    public int ProcessId { get; init; }
    public int ParentProcessId { get; init; }
    public bool IsOwnedByCurrentProcess { get; init; }
    public DateTimeOffset StartTime { get; init; }
    public long TotalProcessorTimeMs { get; init; }
}

public sealed class MainProcessSnapshot
{
    public int ApplicationWindows { get; init; }
    public int MainWindows { get; init; }
    public int DiagnosticsWindows { get; init; }
    public int BallWindows { get; init; }
    public int SelectionPollTicks { get; init; }
    public bool IsSelectionPolling { get; init; }
}
