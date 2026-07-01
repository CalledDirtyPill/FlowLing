using System.Text;

namespace FlowLing.Core.Models;

public sealed class BackgroundResourceMonitorOptions
{
    public int DurationSeconds { get; init; } = 60;
    public int IntervalMs { get; init; } = 2000;
    public Func<MainProcessSnapshot>? MainProcessSampler { get; init; }
}

public sealed class BackgroundResourceMonitorReport
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public int SamplesRequested { get; init; }
    public int SamplesCompleted { get; init; }
    public long DurationMs { get; init; }
    public ResourceSnapshot First { get; init; } = new();
    public ResourceSnapshot Last { get; init; } = new();
    public ResourceSnapshot AfterGc { get; init; } = new();
    public ResourceSnapshot Peak { get; init; } = new();
    public List<ResourceSnapshot> Samples { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    public string ToReport()
    {
        var sb = new StringBuilder();
        sb.AppendLine("FlowLing Background Resource Monitor");
        sb.AppendLine($"Time: {Timestamp:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"SamplesRequested: {SamplesRequested}");
        sb.AppendLine($"SamplesCompleted: {SamplesCompleted}");
        sb.AppendLine($"Duration: {DurationMs}ms");
        sb.AppendLine();
        AppendSnapshot(sb, "First", First);
        AppendSnapshot(sb, "Last", Last);
        AppendSnapshot(sb, "AfterGc", AfterGc);
        AppendSnapshot(sb, "Peak", Peak);
        sb.AppendLine("Resource Delta:");
        sb.AppendLine($"PrivateMemory: {FormatBytes(Last.PrivateMemoryBytes - First.PrivateMemoryBytes)}");
        sb.AppendLine($"WorkingSet: {FormatBytes(Last.WorkingSetBytes - First.WorkingSetBytes)}");
        sb.AppendLine($"Threads: {Last.ThreadCount - First.ThreadCount}");
        sb.AppendLine($"Handles: {Last.HandleCount - First.HandleCount}");
        sb.AppendLine($"UiaWorkerProcesses: {Last.UiaWorkerProcessCount - First.UiaWorkerProcessCount}");
        sb.AppendLine($"UiaWorkerStarts: {Last.UiaWorkerStartCount - First.UiaWorkerStartCount}");
        sb.AppendLine($"UiaWorkerTimeouts: {Last.UiaWorkerTimeoutCount - First.UiaWorkerTimeoutCount}");
        sb.AppendLine($"UiaWorkerCooldownSkips: {Last.UiaWorkerCooldownSkipCount - First.UiaWorkerCooldownSkipCount}");
        sb.AppendLine($"UiaWorkerRequests: {Last.UiaWorkerRequestCount - First.UiaWorkerRequestCount}");
        sb.AppendLine($"CpuTime: {Last.TotalProcessorTimeMs - First.TotalProcessorTimeMs}ms");
        sb.AppendLine($"UiaWorkerCpuTime: {Last.UiaWorkerTotalProcessorTimeMs - First.UiaWorkerTotalProcessorTimeMs}ms");
        sb.AppendLine($"PeakCpuPercent: {Peak.PeakCpuPercent:0.0}%");
        sb.AppendLine($"PeakUiaWorkerCpuPercent: {Peak.PeakUiaWorkerCpuPercent:0.0}%");
        sb.AppendLine($"SelectionPollTicksDelta: {Last.MainProcess.SelectionPollTicks - First.MainProcess.SelectionPollTicks}");
        sb.AppendLine();
        sb.AppendLine("Post-GC Delta:");
        sb.AppendLine($"PrivateMemory: {FormatBytes(AfterGc.PrivateMemoryBytes - First.PrivateMemoryBytes)}");
        sb.AppendLine($"WorkingSet: {FormatBytes(AfterGc.WorkingSetBytes - First.WorkingSetBytes)}");
        sb.AppendLine($"Threads: {AfterGc.ThreadCount - First.ThreadCount}");
        sb.AppendLine($"Handles: {AfterGc.HandleCount - First.HandleCount}");
        sb.AppendLine($"CpuTime: {AfterGc.TotalProcessorTimeMs - First.TotalProcessorTimeMs}ms");
        sb.AppendLine($"UiaWorkerCpuTime: {AfterGc.UiaWorkerTotalProcessorTimeMs - First.UiaWorkerTotalProcessorTimeMs}ms");
        sb.AppendLine($"UiaWorkerRequests: {AfterGc.UiaWorkerRequestCount - First.UiaWorkerRequestCount}");
        sb.AppendLine();
        AppendHandleTypeDelta(sb, "HandleType Delta (Last - First):", First.HandleTypeCounts, Last.HandleTypeCounts);
        AppendHandleTypeDelta(sb, "HandleType Delta (AfterGc - First):", First.HandleTypeCounts, AfterGc.HandleTypeCounts);
        sb.AppendLine("Warnings:");
        if (Warnings.Count == 0)
            sb.AppendLine("- <none>");
        else
            foreach (var warning in Warnings)
                sb.AppendLine($"- {warning}");

        return sb.ToString();
    }

    private static void AppendSnapshot(StringBuilder sb, string title, ResourceSnapshot snapshot)
    {
        sb.AppendLine($"{title}:");
        sb.AppendLine($"PrivateMemory: {FormatBytes(snapshot.PrivateMemoryBytes)}");
        sb.AppendLine($"WorkingSet: {FormatBytes(snapshot.WorkingSetBytes)}");
        sb.AppendLine($"Threads: {snapshot.ThreadCount}");
        sb.AppendLine($"Handles: {snapshot.HandleCount}");
        sb.AppendLine($"CpuTime: {snapshot.TotalProcessorTimeMs}ms");
        sb.AppendLine($"UiaWorkerCpuTime: {snapshot.UiaWorkerTotalProcessorTimeMs}ms");
        sb.AppendLine($"CpuPercent: {snapshot.CpuPercent:0.0}%");
        sb.AppendLine($"UiaWorkerCpuPercent: {snapshot.UiaWorkerCpuPercent:0.0}%");
        sb.AppendLine($"PeakCpuPercent: {snapshot.PeakCpuPercent:0.0}%");
        sb.AppendLine($"PeakUiaWorkerCpuPercent: {snapshot.PeakUiaWorkerCpuPercent:0.0}%");
        sb.AppendLine($"SelectionPollTicks: {snapshot.MainProcess.SelectionPollTicks}");
        sb.AppendLine($"IsSelectionPolling: {snapshot.MainProcess.IsSelectionPolling.ToString().ToLowerInvariant()}");
        sb.AppendLine($"UiaWorkerProcesses: {snapshot.UiaWorkerProcessCount}");
        sb.AppendLine($"UiaWorkerStarts: {snapshot.UiaWorkerStartCount}");
        sb.AppendLine($"UiaWorkerTimeouts: {snapshot.UiaWorkerTimeoutCount}");
        sb.AppendLine($"UiaWorkerCooldownSkips: {snapshot.UiaWorkerCooldownSkipCount}");
        sb.AppendLine($"UiaWorkerRequests: {snapshot.UiaWorkerRequestCount}");
        sb.AppendLine($"ClipboardQueueLength: {snapshot.ClipboardQueueLength}");
        sb.AppendLine($"ClipboardRestoreQueueLength: {snapshot.ClipboardRestoreQueueLength}");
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

    private static void AppendHandleTypeDelta(StringBuilder sb, string title,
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
                    sb.AppendLine(title);
                    hasDelta = true;
                }
                sb.AppendLine($"  - {type}: {delta:+0;-0;0}");
            }
        }
        if (!hasDelta)
            sb.AppendLine($"{title} <none>");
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
}
