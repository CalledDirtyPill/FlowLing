using System.Diagnostics;
using FlowLing.Core.Models;

namespace FlowLing.Core.Services;

// Clipboard fallback capture.
//
// The capture never writes anything of its own to the clipboard. It snapshots the user's clipboard, sends
// Ctrl+C, and detects whether the target application copied by watching GetClipboardSequenceNumber.
// Earlier versions wrote a "__FlowLingClipboardProbe_<guid>__" sentinel first; whenever the asynchronous
// restore lost a race with the next capture (which then snapshotted the sentinel as "previous" content),
// failed against a clipboard briefly locked by another process, or could not re-set the previous formats,
// that sentinel was left behind and pasted by the user. Without a sentinel, a failed copy leaves the
// clipboard untouched, and a failed restore at worst leaves the selected text, as if the user had copied it.
public partial class TextCaptureService
{
    internal static readonly ClipboardRestoreQueue ClipboardRestores = new();

    internal interface IClipboardCapturePort
    {
        uint GetSequenceNumber();
        ClipboardSnapshot CreateSnapshot();
        bool TryGetText(out string text, out string error);
        void SendCopy();
        void SendCopyScanCode();
        void WaitForModifierKeysReleased(int timeoutMs);
        void Sleep(int milliseconds);

        /// <summary>Puts the snapshot back on the clipboard; throws when that is not possible.</summary>
        void Restore(ClipboardSnapshot snapshot);
    }

    /// <summary>
    /// Holds at most one pending restore. Every capture flushes it before taking its own snapshot, so a
    /// capture can never snapshot the previous capture's copied text, and the flush is also posted to the
    /// clipboard STA so the restore happens promptly without delaying the capture result.
    /// </summary>
    internal sealed class ClipboardRestoreQueue
    {
        private readonly object _gate = new();
        private readonly Action<Exception> _onFailure;
        private PendingRestore? _pending;
        private int _failureCount;
        private int _skippedCount;

        public ClipboardRestoreQueue(Action<Exception>? onFailure = null)
        {
            _onFailure = onFailure ?? (ex => ErrorLogger.Log(ex, "Clipboard.Restore"));
        }

        public int PendingCount => Volatile.Read(ref _pending) is null ? 0 : 1;
        public int FailureCount => Volatile.Read(ref _failureCount);
        public int SkippedCount => Volatile.Read(ref _skippedCount);

        public void Schedule(IClipboardCapturePort port, ClipboardSnapshot snapshot, uint expectedSequence)
        {
            lock (_gate)
                _pending = new PendingRestore(port, snapshot, expectedSequence);
        }

        public void Flush()
        {
            lock (_gate)
            {
                var pending = _pending;
                _pending = null;
                if (pending is null)
                    return;

                // The user (or another app) wrote the clipboard after our copy: their content wins.
                if (pending.Port.GetSequenceNumber() != pending.ExpectedSequence)
                {
                    Interlocked.Increment(ref _skippedCount);
                    ErrorLogger.Trace("Clipboard restore skipped: clipboard changed after the capture.");
                    return;
                }

                try
                {
                    pending.Port.Restore(pending.Snapshot);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _failureCount);
                    _onFailure(ex);
                }
            }
        }

        private sealed record PendingRestore(IClipboardCapturePort Port, ClipboardSnapshot Snapshot, uint ExpectedSequence);
    }

    private static CaptureProbeResult GetSelectedTextViaClipboardResultOnCurrentThread(
        int waitTimeoutMs,
        ClipboardProbeProgress? progress = null,
        bool preferScanCodeFirst = false,
        bool singleAttempt = false,
        int? firstWaitMs = null,
        int lateGraceMs = LateClipboardGraceMs)
    {
        var result = CaptureSelectionViaClipboard(
            SystemClipboardPort.Instance,
            ClipboardRestores,
            waitTimeoutMs,
            lateGraceMs,
            progress,
            preferScanCodeFirst,
            ClearScanCodePreferredForegroundProcess,
            RecordScanCodePreferredForegroundProcess,
            singleAttempt,
            firstWaitMs);

        // Restore soon, but after the caller already has its result.
        try
        {
            _ = _clipboardSta.RunAsync(() =>
            {
                ClipboardRestores.Flush();
                return true;
            });
        }
        catch (ObjectDisposedException)
        {
            ClipboardRestores.Flush();
        }

        return result;
    }

    internal static CaptureProbeResult CaptureSelectionViaClipboard(
        IClipboardCapturePort port,
        ClipboardRestoreQueue restoreQueue,
        int waitTimeoutMs,
        int lateGraceMs,
        ClipboardProbeProgress? progress = null,
        bool preferScanCodeFirst = false,
        Action? onScanCodePreferenceFailed = null,
        Action? onScanCodePreferenceLearned = null,
        bool singleAttempt = false,
        int? firstWaitMs = null)
    {
        progress ??= new ClipboardProbeProgress();
        var totalStopwatch = Stopwatch.StartNew();
        var timings = new Dictionary<string, long>();

        // Finish the previous capture's restore first; otherwise this snapshot could be its copied text.
        restoreQueue.Flush();

        ClipboardSnapshot previousClipboard;
        uint lastSequence;
        var stage = Stopwatch.StartNew();
        try
        {
            progress.StartStage("SavePreviousClipboard");
            previousClipboard = port.CreateSnapshot();
            lastSequence = port.GetSequenceNumber();
        }
        catch (Exception ex)
        {
            timings["SavePreviousClipboard"] = stage.ElapsedMilliseconds;
            progress.CompleteStage("SavePreviousClipboard", stage.ElapsedMilliseconds);
            return CreateClipboardErrorResult(totalStopwatch, timings, "SavePreviousClipboard", ex);
        }
        timings["SavePreviousClipboard"] = stage.ElapsedMilliseconds;
        progress.CompleteStage("SavePreviousClipboard", stage.ElapsedMilliseconds);

        var result = "";
        var error = "";
        var clipboardChanged = false;

        bool WaitForChange(int timeoutMs)
        {
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < timeoutMs)
            {
                var current = port.GetSequenceNumber();
                if (current != lastSequence)
                {
                    lastSequence = current;
                    clipboardChanged = true;
                    return true;
                }

                port.Sleep(ClipboardPollIntervalMs);
            }

            return false;
        }

        void ReadClipboard(string readStage)
        {
            progress.StartStage(readStage);
            if (port.TryGetText(out var text, out var readError))
                result = text;
            else if (!string.IsNullOrWhiteSpace(readError))
                error = FormatClipboardError(readStage, readError);
            progress.CompleteStage(readStage, 0);
        }

        // Returns how long the wait took, or null when the clipboard did not change.
        long? SendAndWait(string sendStage, Action send, string waitStage, string readStage, int timeoutMs)
        {
            var sendStopwatch = Stopwatch.StartNew();
            try
            {
                progress.StartStage(sendStage);
                send();
            }
            catch (Exception ex)
            {
                error = FormatClipboardError(sendStage, ex);
            }
            timings[sendStage] = sendStopwatch.ElapsedMilliseconds;
            progress.CompleteStage(sendStage, sendStopwatch.ElapsedMilliseconds);

            var waitStopwatch = Stopwatch.StartNew();
            progress.StartStage(waitStage);
            var changed = WaitForChange(timeoutMs);
            timings[waitStage] = waitStopwatch.ElapsedMilliseconds;
            progress.CompleteStage(waitStage, waitStopwatch.ElapsedMilliseconds);
            if (!changed)
                return null;

            ReadClipboard(readStage);
            return waitStopwatch.ElapsedMilliseconds;
        }

        try
        {
            if (!preferScanCodeFirst)
            {
                var modifierWait = Stopwatch.StartNew();
                progress.StartStage("WaitForModifierKeysReleased");
                port.WaitForModifierKeysReleased(ModifierReleaseWaitMs);
                timings["WaitForModifierKeysReleased"] = modifierWait.ElapsedMilliseconds;
                progress.CompleteStage("WaitForModifierKeysReleased", modifierWait.ElapsedMilliseconds);

                var virtualKeyWait = SendAndWait("SendCopyCommand", port.SendCopy, "WaitForClipboard", "ReadClipboardAfterChange",
                    firstWaitMs ?? waitTimeoutMs);
                if (string.IsNullOrEmpty(result) && !singleAttempt)
                {
                    var scanCodeWait = SendAndWait("SendCopyScanCodeCommand", port.SendCopyScanCode,
                        "WaitForClipboardAfterScanCode", "ReadClipboardAfterScanCode", waitTimeoutMs);

                    // Virtual-key Ctrl+C was ignored for the whole wait but scan codes worked at once
                    // (Foxit): remember the process so the next capture sends scan codes first.
                    if (virtualKeyWait is null && scanCodeWait is { } scanCodeWaitMs &&
                        scanCodeWaitMs < 100)
                    {
                        onScanCodePreferenceLearned?.Invoke();
                        timings["ScanCodePreferredLearned"] = 1;
                    }
                }
            }
            else
            {
                timings["ScanCodePreferred"] = 1;
                SendAndWait("SendCopyScanCodeCommand", port.SendCopyScanCode,
                    "WaitForClipboardAfterScanCode", "ReadClipboardAfterScanCode", waitTimeoutMs);
            }

            var lateStopwatch = Stopwatch.StartNew();
            if (string.IsNullOrEmpty(result) && !singleAttempt)
            {
                progress.StartStage("WaitForLateClipboard");
                var changed = WaitForChange(lateGraceMs);
                timings["WaitForLateClipboard"] = lateStopwatch.ElapsedMilliseconds;
                progress.CompleteStage("WaitForLateClipboard", lateStopwatch.ElapsedMilliseconds);
                if (changed)
                    ReadClipboard("ReadLateClipboard");
            }
            timings["ReadResult"] = lateStopwatch.ElapsedMilliseconds;

            if (string.IsNullOrEmpty(result) && string.IsNullOrWhiteSpace(error))
                error = FormatClipboardError("WaitForClipboard", $"timed out after {waitTimeoutMs}ms");
        }
        catch (Exception ex)
        {
            error = FormatClipboardError("WaitForClipboard", ex);
        }
        finally
        {
            // Only a copy that actually changed the clipboard needs undoing. The expected sequence is read
            // after our own reads, so a later write by the user is detected and left alone.
            if (clipboardChanged)
                restoreQueue.Schedule(port, previousClipboard, port.GetSequenceNumber());
        }

        // A single attempt usually means nothing was selected, which says nothing about the key variant.
        if (preferScanCodeFirst && !singleAttempt && string.IsNullOrEmpty(result))
        {
            onScanCodePreferenceFailed?.Invoke();
            timings["ScanCodePreferredCleared"] = 1;
        }

        totalStopwatch.Stop();
        return new CaptureProbeResult
        {
            Success = !string.IsNullOrWhiteSpace(result),
            ElapsedMs = totalStopwatch.ElapsedMilliseconds,
            Text = result,
            Error = error,
            Timings = timings
        };
    }

    private sealed class SystemClipboardPort : IClipboardCapturePort
    {
        public static readonly SystemClipboardPort Instance = new();

        public uint GetSequenceNumber() => GetClipboardSequenceNumber();
        public ClipboardSnapshot CreateSnapshot() => RetryClipboardOperation(CreateClipboardSnapshot);
        public bool TryGetText(out string text, out string error) => TryGetClipboardText(out text, out error);
        public void SendCopy() => SendCopyCommand();
        public void SendCopyScanCode() => SendCopyScanCodeCommand();
        public void WaitForModifierKeysReleased(int timeoutMs) => TextCaptureService.WaitForModifierKeysReleased(timeoutMs);
        public void Sleep(int milliseconds) => Thread.Sleep(milliseconds);
        public void Restore(ClipboardSnapshot snapshot) => RestoreClipboardSnapshot(snapshot);
    }

    private static void RestoreClipboardSnapshot(ClipboardSnapshot snapshot)
    {
        if (!snapshot.HasData)
        {
            RetryClipboardAction(System.Windows.Forms.Clipboard.Clear, ClipboardRestoreRetryCount);
            return;
        }

        if (snapshot.DataObject != null)
        {
            try
            {
                RetryClipboardOperation(() =>
                {
                    System.Windows.Forms.Clipboard.SetDataObject(
                        snapshot.DataObject, copy: true, retryTimes: 1, retryDelay: ClipboardOperationRetryDelayMs);
                    return true;
                }, ClipboardRestoreRetryCount);
                return;
            }
            catch (Exception) when (!string.IsNullOrEmpty(snapshot.Text))
            {
                // Some formats cannot be re-set; keep at least the text.
            }
        }

        SetClipboardTextWithRetry(snapshot.Text, ClipboardRestoreRetryCount);
    }
}
