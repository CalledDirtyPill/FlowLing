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
    public void Demotes_preferred_process_on_first_uia_recovery()
    {
        var learner = new ClipboardPreferenceLearner(new[] { "chrome.exe" });

        learner.RecordCapture("chrome", TextCaptureSource.Clipboard, userInitiated: true);
        var decision = learner.RecordCapture("chrome", TextCaptureSource.UiAutomation, userInitiated: true);

        Assert.Equal(ClipboardPreferenceDecision.Demoted, decision);
        Assert.False(learner.IsPreferred("chrome.exe"));
    }

    [Fact]
    public void Clipboard_captures_keep_preferred_process_listed()
    {
        var learner = new ClipboardPreferenceLearner(new[] { "FoxitPhantom.exe" });

        for (var i = 0; i < 6; i++)
            Assert.Equal(
                ClipboardPreferenceDecision.NoChange,
                learner.RecordCapture("FoxitPhantom", TextCaptureSource.Clipboard, userInitiated: true));

        Assert.True(learner.IsPreferred("FoxitPhantom.exe"));
    }

    [Fact]
    public void Preferred_processes_reprobe_uia_on_first_capture_and_then_periodically()
    {
        var learner = new ClipboardPreferenceLearner(new[] { "Notepad.exe" });

        var probes = Enumerable.Range(0, ClipboardPreferenceLearner.UiAutomationReprobeInterval * 2)
            .Select(_ => learner.ShouldReprobeUiAutomation("Notepad"))
            .ToList();

        Assert.True(probes[0]);
        Assert.True(probes[ClipboardPreferenceLearner.UiAutomationReprobeInterval]);
        Assert.Equal(2, probes.Count(probe => probe));
        Assert.False(learner.ShouldReprobeUiAutomation("chrome"));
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
