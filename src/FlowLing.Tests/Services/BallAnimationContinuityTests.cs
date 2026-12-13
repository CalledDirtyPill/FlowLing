using FlowLing.App.Windows;
using Xunit;

namespace FlowLing.Tests.Services;

public class BallAnimationContinuityTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Theory]
    [InlineData(-195, false, -240)]
    [InlineData(-339.7, false, -360)]
    [InlineData(209.9, true, 240)]
    [InlineData(700, true, 720)]
    [InlineData(240.2, true, 240)]
    [InlineData(-119.8, false, -120)]
    [InlineData(0, true, 0)]
    public void Spins_settle_on_the_nearest_symmetric_pose_in_their_direction(double angle, bool forward, double expected)
    {
        Assert.Equal(expected, BallWindow.NearestSymmetricAngle(angle, forward), 3);
    }

    [Fact]
    public void Clipboard_selections_reach_the_ball_like_uia_selections()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));
        var start = app.IndexOf("private void SetCurrentSelection", StringComparison.Ordinal);
        var end = app.IndexOf("private void ClearCurrentSelection", start, StringComparison.Ordinal);
        var block = app[start..end];

        Assert.Contains("_ballWindow.SetCachedText(text, transient: requiresClipboardFallback);", block);
        Assert.DoesNotContain("if (!requiresClipboardFallback)", block);
    }

    [Fact]
    public void Transient_clipboard_text_is_dropped_when_the_popup_closes()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var start = source.IndexOf("private void RestoreBallState", StringComparison.Ordinal);
        var block = source[start..source.IndexOf("private void ApplyBallState", start, StringComparison.Ordinal)];

        Assert.Contains("if (_cachedTextIsTransient && !_isPanelVisible)", block);
        Assert.Contains("_cachedOriginalText = \"\";", block);
    }

    [Fact]
    public void State_changes_transition_from_current_values_instead_of_snapping()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var start = source.IndexOf("private void SetBallState", StringComparison.Ordinal);
        var end = source.IndexOf("private static bool IsSwirlContext", start, StringComparison.Ordinal);
        var setBallState = source[start..end];

        Assert.Contains("TransitionToNeutral(previousState)", setBallState);
        Assert.DoesNotContain("ResetBallTransforms()", setBallState);
        Assert.DoesNotContain("BallIcon.Opacity = 0.88", source);
    }

    [Fact]
    public void Icon_is_a_single_layer_so_state_changes_never_cross_fade()
    {
        // Regression: a static and a swirl copy of the logo were cross-faded; mid-fade both were half
        // transparent and the icon visibly dimmed on every state change.
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));

        Assert.DoesNotContain("StaticRotor", xaml);
        Assert.DoesNotContain("StaticRotor", source);
        Assert.DoesNotContain("SwirlRotor\" Opacity", xaml);
        Assert.Contains("<BitmapCache", xaml);
    }

    [Fact]
    public void Completions_follow_animation_clocks_and_spins_decelerate_into_preview()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var start = source.IndexOf("private void StartPreviewReadyAnimation", StringComparison.Ordinal);
        var preview = source[start..source.IndexOf("private BallVisualState GetHintState", start, StringComparison.Ordinal)];

        Assert.DoesNotContain("ScheduleCompletion", source);
        Assert.Contains("animation.Completed +=", source);
        Assert.Contains("DecelerateRotation(SwirlRotorRotation", preview);
        Assert.DoesNotContain("SwirlRotorRotation.Angle =", preview);
    }

    [Fact]
    public void Explain_mode_is_told_by_a_blue_palette_while_states_keep_their_motion()
    {
        var explain = FlowLing.App.Windows.BallPalette.Explain;
        var translate = FlowLing.App.Windows.BallPalette.Translate;
        var app = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "App.xaml.cs"));

        // Every non-signal state of explain mode leans blue; success and error keep their own hue.
        foreach (var color in new[] { explain.Idle, explain.Hover, explain.Pressed, explain.TextSelected, explain.TextUncertain, explain.LongProcessing })
            Assert.True(color.B > color.R + 20, $"{color} is not in the blue family.");
        Assert.NotEqual(translate.Idle, explain.Idle);
        Assert.True(explain.Error.R > explain.Error.B);
        Assert.Contains("_ballWindow.SetExplainMode(_config.ExplainMode, animate: false);", app);
        Assert.Contains("_ballWindow.SetExplainMode(enabled, animate: true);", app);
    }

    [Fact]
    public void Popup_window_is_kept_open_and_only_faded()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml.cs"));
        var xaml = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));

        // Only EnsurePanelHost creates the popup window; show/hide paths must not toggle IsOpen.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(source, @"TranslationPopup\.IsOpen = true;"));
        Assert.Contains("ShowPanel();", source);
        Assert.Contains("LocationChanged += (_, _) => RepositionPanel();", source);
        Assert.Contains("PopupAnimation=\"None\"", xaml);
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
