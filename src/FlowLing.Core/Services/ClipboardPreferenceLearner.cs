using FlowLing.Core.Models;

namespace FlowLing.Core.Services;

public enum ClipboardPreferenceDecision
{
    NoChange,
    Promoted,
    Demoted
}

public sealed class ClipboardPreferenceLearner
{
    public const int MaxTrackedProcesses = 64;
    public const int MaxPreferredProcesses = 32;

    private const int HistoryLimit = 20;
    private const int RecentRecoveryWindow = 10;
    private const int PromotionCaptureFailures = 2;
    private const int PromotionClipboardSuccesses = 2;
    private const int PromotionMaxUiAutomationSuccesses = 1;

    // A preferred process skips UIA, so it can only recover if we occasionally try UIA again.
    // Probe on the first active capture of each session, then every Nth. One UIA success with text is
    // strong evidence that UIA works there, so it demotes immediately.
    public const int UiAutomationReprobeInterval = 4;
    private const int DemotionUiAutomationSuccesses = 1;

    private readonly Dictionary<string, int> _preferredCaptureCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ProcessProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _preferredProcesses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _preferredInsertionOrder = new();
    private long _sequence;

    public ClipboardPreferenceLearner(IEnumerable<string>? initialPreferredProcesses = null)
    {
        if (initialPreferredProcesses is null)
            return;

        foreach (var processName in initialPreferredProcesses)
        {
            var normalized = NormalizeProcessName(processName);
            if (string.IsNullOrEmpty(normalized))
                continue;

            if (_preferredProcesses.Count >= MaxPreferredProcesses)
                break;

            if (_preferredProcesses.Add(normalized))
                _preferredInsertionOrder.Enqueue(normalized);
        }
    }

    public IReadOnlyCollection<string> PreferredProcesses => _preferredProcesses;

    public ClipboardPreferenceDecision RecordCapture(
        string processName,
        TextCaptureSource source,
        bool userInitiated)
    {
        if (!userInitiated)
            return ClipboardPreferenceDecision.NoChange;

        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
            return ClipboardPreferenceDecision.NoChange;

        var profile = GetOrCreateProfile(normalized);
        if (profile is null)
            return ClipboardPreferenceDecision.NoChange;

        profile.Record(source, ++_sequence);

        if (_preferredProcesses.Contains(normalized))
        {
            if (source == TextCaptureSource.UiAutomation &&
                CountRecent(profile, TextCaptureSource.UiAutomation, RecentRecoveryWindow) >= DemotionUiAutomationSuccesses)
            {
                _preferredProcesses.Remove(normalized);
                _preferredCaptureCounts.Remove(normalized);
                CompactPreferredInsertionOrder();
                return ClipboardPreferenceDecision.Demoted;
            }

            return ClipboardPreferenceDecision.NoChange;
        }

        if (_preferredProcesses.Count >= MaxPreferredProcesses)
            return ClipboardPreferenceDecision.NoChange;

        var clipboardSuccesses = profile.History.Count(static item => item == TextCaptureSource.Clipboard);
        var captureFailures = profile.History.Count(static item => item == TextCaptureSource.None);
        var uiAutomationSuccesses = profile.History.Count(static item => item == TextCaptureSource.UiAutomation);

        if ((clipboardSuccesses >= PromotionClipboardSuccesses ||
             captureFailures >= PromotionCaptureFailures) &&
            uiAutomationSuccesses <= PromotionMaxUiAutomationSuccesses)
        {
            _preferredProcesses.Add(normalized);
            _preferredInsertionOrder.Enqueue(normalized);
            return ClipboardPreferenceDecision.Promoted;
        }

        return ClipboardPreferenceDecision.NoChange;
    }

    public bool IsPreferred(string processName)
    {
        var normalized = NormalizeProcessName(processName);
        return !string.IsNullOrEmpty(normalized) && _preferredProcesses.Contains(normalized);
    }

    /// <summary>
    /// Called once per user-initiated capture in a preferred process. Returns true when this capture
    /// should try UIA first (the normal path) instead of going straight to the clipboard.
    /// </summary>
    public bool ShouldReprobeUiAutomation(string processName)
    {
        var normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized) || !_preferredProcesses.Contains(normalized))
            return false;

        _preferredCaptureCounts.TryGetValue(normalized, out var count);
        _preferredCaptureCounts[normalized] = count + 1;
        return count % UiAutomationReprobeInterval == 0;
    }

    public IReadOnlyList<string> GetPreferredProcessesForPersistence()
    {
        return _preferredProcesses
            .Order(StringComparer.OrdinalIgnoreCase)
            .Take(MaxPreferredProcesses)
            .ToList();
    }

    public void Clear()
    {
        _profiles.Clear();
        _preferredCaptureCounts.Clear();
        _preferredProcesses.Clear();
        _preferredInsertionOrder.Clear();
    }

    private ProcessProfile? GetOrCreateProfile(string normalizedProcessName)
    {
        if (_profiles.TryGetValue(normalizedProcessName, out var profile))
            return profile;

        if (_profiles.Count >= MaxTrackedProcesses)
            EvictOldestNonPreferredProfile();

        if (_profiles.Count >= MaxTrackedProcesses)
            return null;

        profile = new ProcessProfile();
        _profiles[normalizedProcessName] = profile;
        return profile;
    }

    private void EvictOldestNonPreferredProfile()
    {
        var oldest = _profiles
            .Where(pair => !_preferredProcesses.Contains(pair.Key))
            .OrderBy(pair => pair.Value.LastUpdatedSequence)
            .Select(pair => pair.Key)
            .FirstOrDefault();

        if (oldest is not null)
            _profiles.Remove(oldest);
    }

    private static int CountRecent(ProcessProfile profile, TextCaptureSource source, int window)
    {
        return profile.History
            .Reverse()
            .Take(window)
            .Count(item => item == source);
    }

    private void CompactPreferredInsertionOrder()
    {
        var retained = _preferredInsertionOrder
            .Where(_preferredProcesses.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        _preferredInsertionOrder.Clear();
        foreach (var processName in retained)
            _preferredInsertionOrder.Enqueue(processName);
    }

    private static string NormalizeProcessName(string processName)
    {
        var trimmed = processName.Trim();
        if (trimmed.Length == 0)
            return "";

        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : trimmed + ".exe";
    }

    private sealed class ProcessProfile
    {
        public Queue<TextCaptureSource> History { get; } = new();
        public long LastUpdatedSequence { get; private set; }

        public void Record(TextCaptureSource source, long sequence)
        {
            History.Enqueue(source);
            while (History.Count > HistoryLimit)
                History.Dequeue();

            LastUpdatedSequence = sequence;
        }
    }
}
