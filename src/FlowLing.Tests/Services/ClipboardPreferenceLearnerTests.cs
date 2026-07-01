using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class ClipboardPreferenceLearnerTests
{
    [Fact]
    public void Does_not_promote_after_single_clipboard_success()
    {
        var learner = new ClipboardPreferenceLearner();

        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);

        Assert.False(learner.IsPreferred("chrome.exe"));
    }

    [Fact]
    public void Does_not_promote_after_single_active_capture_failure()
    {
        var learner = new ClipboardPreferenceLearner();

        var decision = learner.RecordCapture("FoxitPhantom", TextCaptureSource.None, userInitiated: true);

        Assert.Equal(ClipboardPreferenceDecision.NoChange, decision);
        Assert.False(learner.IsPreferred("FoxitPhantom.exe"));
    }

    [Fact]
    public void Promotes_after_repeated_active_capture_failures_when_uia_has_not_recovered()
    {
        var learner = new ClipboardPreferenceLearner();

        learner.RecordCapture("FoxitPhantom", TextCaptureSource.None, userInitiated: true);
        var decision = learner.RecordCapture("FoxitPhantom", TextCaptureSource.None, userInitiated: true);

        Assert.Equal(ClipboardPreferenceDecision.Promoted, decision);
        Assert.True(learner.IsPreferred("FoxitPhantom.exe"));
    }

    [Fact]
    public void Promotes_after_repeated_clipboard_fallback_when_uia_rarely_succeeds()
    {
        var learner = new ClipboardPreferenceLearner();

        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);
        var decision = learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);

        Assert.Equal(ClipboardPreferenceDecision.Promoted, decision);
        Assert.True(learner.IsPreferred("chrome.exe"));
    }

    [Fact]
    public void Does_not_promote_when_uia_succeeds_more_than_once()
    {
        var learner = new ClipboardPreferenceLearner();

        learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);

        Assert.False(learner.IsPreferred("chrome.exe"));
    }

    [Fact]
    public void Demotes_preferred_process_after_recent_uia_recovery()
    {
        var learner = new ClipboardPreferenceLearner(new[] { "chrome.exe" });

        learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.None, userInitiated: true);
        learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);
        var decision = learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);

        Assert.Equal(ClipboardPreferenceDecision.Demoted, decision);
        Assert.False(learner.IsPreferred("chrome.exe"));
    }

    [Fact]
    public void Ignores_background_polling_for_learning()
    {
        var learner = new ClipboardPreferenceLearner();

        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: false);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: false);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: false);
        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: false);

        Assert.False(learner.IsPreferred("chrome.exe"));
    }

    [Fact]
    public void Caps_persisted_preferred_processes()
    {
        var learner = new ClipboardPreferenceLearner();

        for (var i = 0; i < ClipboardPreferenceLearner.MaxPreferredProcesses + 5; i++)
        {
            var processName = $"process{i}";
            learner.RecordCapture(processName, TextCaptureSource.Clipboard, userInitiated: true);
            learner.RecordCapture(processName, TextCaptureSource.Clipboard, userInitiated: true);
            learner.RecordCapture(processName, TextCaptureSource.Clipboard, userInitiated: true);
            learner.RecordCapture(processName, TextCaptureSource.Clipboard, userInitiated: true);
        }

        Assert.Equal(
            ClipboardPreferenceLearner.MaxPreferredProcesses,
            learner.GetPreferredProcessesForPersistence().Count);
    }
}
