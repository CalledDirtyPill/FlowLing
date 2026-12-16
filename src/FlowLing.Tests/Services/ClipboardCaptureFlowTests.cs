using FlowLing.Core.Services;
using Xunit;
using static FlowLing.Core.Services.TextCaptureService;

namespace FlowLing.Tests.Services;

/// <summary>
/// Clipboard fallback timing tests against a fake clipboard, so the user's real clipboard is never touched.
/// </summary>
public class ClipboardCaptureFlowTests
{
    private const int WaitMs = 40;

    [Fact]
    public void Ignored_copy_leaves_the_clipboard_completely_untouched()
    {
        var clipboard = new FakeClipboard("user text") { Selection = null };
        var restores = new ClipboardRestoreQueue(_ => { });

        var result = Capture(clipboard, restores);
        restores.Flush();

        Assert.False(result.Success);
        Assert.Equal("user text", clipboard.Content);
        Assert.Equal(0, clipboard.Writes);
        Assert.Equal(0, restores.PendingCount);
    }

    [Fact]
    public void Successful_copy_returns_the_selection_and_restores_the_previous_content()
    {
        var clipboard = new FakeClipboard("user text") { Selection = "selected words" };
        var restores = new ClipboardRestoreQueue(_ => { });

        var result = Capture(clipboard, restores);
        Assert.Equal("selected words", result.Text);
        Assert.Equal(1, restores.PendingCount);

        restores.Flush();

        Assert.Equal("user text", clipboard.Content);
    }

    [Fact]
    public void Back_to_back_captures_never_snapshot_the_previous_capture_result()
    {
        // Regression: the restore used to run on another thread, so the next capture could snapshot the
        // previous capture's clipboard state and later "restore" it, leaving it behind for the user.
        var clipboard = new FakeClipboard("user text") { Selection = "first selection" };
        var restores = new ClipboardRestoreQueue(_ => { });

        Capture(clipboard, restores);
        clipboard.Selection = "second selection";
        var second = Capture(clipboard, restores);
        restores.Flush();

        Assert.Equal("second selection", second.Text);
        Assert.Equal("user text", clipboard.Content);
    }

    [Fact]
    public void Restore_does_not_overwrite_something_the_user_copied_afterwards()
    {
        var clipboard = new FakeClipboard("user text") { Selection = "selected words" };
        var restores = new ClipboardRestoreQueue(_ => { });

        Capture(clipboard, restores);
        clipboard.UserCopies("newer user copy");
        restores.Flush();

        Assert.Equal("newer user copy", clipboard.Content);
        Assert.Equal(1, restores.SkippedCount);
    }

    [Fact]
    public void Failed_restore_is_reported_and_leaves_only_the_selected_text()
    {
        var clipboard = new FakeClipboard("user text") { Selection = "selected words", RestoreFails = true };
        var failures = new List<Exception>();
        var restores = new ClipboardRestoreQueue(failures.Add);

        Capture(clipboard, restores);
        restores.Flush();

        Assert.Single(failures);
        Assert.Equal(1, restores.FailureCount);
        Assert.Equal("selected words", clipboard.Content);
    }

    [Fact]
    public void Learns_scan_code_preference_when_only_scan_codes_copy()
    {
        var clipboard = new FakeClipboard("user text") { Selection = "foxit text", IgnoresVirtualKeyCopy = true };
        var restores = new ClipboardRestoreQueue(_ => { });
        var learned = 0;

        var result = CaptureSelectionViaClipboard(clipboard, restores, WaitMs, WaitMs,
            onScanCodePreferenceLearned: () => learned++);
        restores.Flush();

        Assert.Equal("foxit text", result.Text);
        Assert.Equal(1, learned);
        Assert.Equal("user text", clipboard.Content);
    }

    [Fact]
    public void Clipboard_capture_writes_no_sentinel()
    {
        var source = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "FlowLing.Core", "Services", "TextCaptureService.cs")) +
                     File.ReadAllText(Path.Combine(FindRepositoryRoot(), "src", "FlowLing.Core", "Services", "TextCaptureService.Clipboard.cs"));

        Assert.DoesNotContain("sentinel = $\"__FlowLingClipboardProbe", source);
        Assert.DoesNotContain("SetClipboardTextWithRetry(sentinel)", source);
        Assert.DoesNotContain("_clipboardRestoreSta", source);
    }

    private static FlowLing.Core.Models.CaptureProbeResult Capture(FakeClipboard clipboard, ClipboardRestoreQueue restores) =>
        CaptureSelectionViaClipboard(clipboard, restores, WaitMs, lateGraceMs: WaitMs);

    [Fact]
    public void Short_first_wait_still_tries_the_second_key_variant()
    {
        var clipboard = new FakeClipboard("user text");
        var restores = new ClipboardRestoreQueue();

        var result = CaptureSelectionViaClipboard(clipboard, restores, WaitMs, WaitMs, firstWaitMs: 1);

        Assert.False(result.Success);
        Assert.Contains("SendCopyCommand", result.Timings.Keys);
        Assert.Contains("SendCopyScanCodeCommand", result.Timings.Keys);
        Assert.Equal("user text", clipboard.Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Single_attempt_gives_up_quickly_and_learns_nothing(bool scanCodeFirst)
    {
        var clipboard = new FakeClipboard("user text");
        var restores = new ClipboardRestoreQueue();
        var forgotten = 0;

        var result = CaptureSelectionViaClipboard(clipboard, restores, WaitMs, WaitMs,
            preferScanCodeFirst: scanCodeFirst, onScanCodePreferenceFailed: () => forgotten++, singleAttempt: true);

        Assert.False(result.Success);
        Assert.Equal(0, forgotten);
        Assert.Equal("user text", clipboard.Content);
        Assert.DoesNotContain("WaitForLateClipboard", result.Timings.Keys);
        Assert.NotEqual(
            result.Timings.ContainsKey("SendCopyCommand"),
            result.Timings.ContainsKey("SendCopyScanCodeCommand"));
    }

    private sealed class FakeClipboard : IClipboardCapturePort
    {
        private uint _sequence = 1;

        public FakeClipboard(string content) => Content = content;

        public string Content { get; private set; }
        public string? Selection { get; set; }
        public bool RestoreFails { get; init; }
        public int Writes { get; private set; }

        public void UserCopies(string text) => Write(text);

        public uint GetSequenceNumber() => _sequence;
        public ClipboardSnapshot CreateSnapshot() => new(null, Content);

        public bool TryGetText(out string text, out string error)
        {
            text = Content;
            error = "";
            return true;
        }

        public bool IgnoresVirtualKeyCopy { get; init; }

        public void SendCopy()
        {
            if (!IgnoresVirtualKeyCopy)
                Copy();
        }

        public void SendCopyScanCode() => Copy();

        private void Copy()
        {
            if (Selection is not null)
                Write(Selection);
        }
        public void WaitForModifierKeysReleased(int timeoutMs) { }
        public void Sleep(int milliseconds) => Thread.Sleep(1);

        public void Restore(ClipboardSnapshot snapshot)
        {
            if (RestoreFails)
                throw new InvalidOperationException("clipboard is locked");
            Write(snapshot.Text);
        }

        private void Write(string text)
        {
            Content = text;
            Writes++;
            _sequence++;
        }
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

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
