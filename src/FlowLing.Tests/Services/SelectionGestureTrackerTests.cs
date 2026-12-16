using FlowLing.Core.Services;
using Xunit;
using Kind = FlowLing.Core.Services.SelectionGestureKind;

namespace FlowLing.Tests.Services;

public class SelectionGestureTrackerTests
{
    private readonly User _user = new();

    [Fact]
    public void Dragging_from_a_text_cursor_selects_once_on_release()
    {
        _user.Press(100, 100, onText: true).Move(160, 100).Move(240, 102);
        Assert.Empty(_user.Events);

        _user.Release().Wait(1000);

        Assert.Equal([Kind.TextSelected], _user.Events);
    }

    [Fact]
    public void Dragging_from_another_cursor_is_only_a_candidate()
    {
        _user.Press(100, 100, onText: false).Move(100, 300).Release();

        Assert.Equal([Kind.Candidate], _user.Events);
    }

    [Fact]
    public void Scrolling_by_drag_keeps_the_existing_selection()
    {
        _user.Press(100, 100, onText: true).Move(200, 100).Release();
        _user.Wait(800).Press(900, 100, onText: false).Move(900, 400).Release().Wait(1000);

        Assert.Equal([Kind.TextSelected, Kind.Candidate], _user.Events);
        Assert.True(_user.Tracker.HasGesture);
    }

    [Fact]
    public void Double_click_selects_a_word_without_blinking_off_first()
    {
        _user.Press(100, 100, onText: true).Move(200, 100).Release().Wait(800);
        _user.Click(300, 100, onText: true).Wait(90).Click(301, 100, onText: true).Wait(1000);

        Assert.Equal([Kind.TextSelected, Kind.TextSelected], _user.Events);
    }

    [Fact]
    public void Slow_or_distant_clicks_are_not_a_double_click()
    {
        _user.Click(100, 100, onText: true).Wait(700).Click(100, 100, onText: true).Wait(90).Click(160, 100, onText: true).Wait(1000);

        Assert.Empty(_user.Events);
    }

    [Fact]
    public void Plain_click_clears_the_selection_once()
    {
        _user.Press(100, 100, onText: true).Move(200, 100).Release().Wait(800);
        _user.Click(400, 300, onText: true).Wait(100);
        Assert.Equal([Kind.TextSelected], _user.Events);

        _user.Wait(1000);

        Assert.Equal([Kind.TextSelected, Kind.Cleared], _user.Events);
        Assert.False(_user.Tracker.HasGesture);
    }

    [Fact]
    public void Shaky_click_is_not_a_drag()
    {
        _user.Press(100, 100, onText: true).Move(103, 102).Release().Wait(1000);

        Assert.Empty(_user.Events);
    }

    [Fact]
    public void Shift_click_extends_a_text_selection()
    {
        _user.Shift = true;
        _user.Click(300, 200, onText: true);

        Assert.Equal([Kind.TextSelected], _user.Events);
    }

    [Fact]
    public void Clicking_or_dragging_the_ball_leaves_the_selection_alone()
    {
        _user.Press(100, 100, onText: true).Move(200, 100).Release().Wait(800);
        _user.Press(500, 500, onText: false, ownWindow: true).Move(600, 600).Release();
        _user.Press(600, 600, onText: false, ownWindow: true).Release().Wait(1000);

        Assert.Equal([Kind.TextSelected], _user.Events);
        Assert.True(_user.Tracker.HasGesture);
    }

    [Fact]
    public void Keyboard_selection_is_reported_once_when_the_keys_are_released()
    {
        _user.Keys = SelectionKeyAction.Extend;
        _user.Wait(400);
        Assert.Empty(_user.Events);

        _user.Keys = SelectionKeyAction.None;
        _user.Wait(400);

        Assert.Equal([Kind.KeyboardSelected], _user.Events);
    }

    [Fact]
    public void Typing_clears_only_an_existing_selection()
    {
        _user.Keys = SelectionKeyAction.Dismiss;
        _user.Wait(100);
        Assert.Empty(_user.Events);

        _user.Keys = SelectionKeyAction.None;
        _user.Press(100, 100, onText: true).Move(200, 100).Release();
        _user.Keys = SelectionKeyAction.Dismiss;
        _user.Wait(200);

        Assert.Equal([Kind.TextSelected, Kind.Cleared], _user.Events);
    }

    [Fact]
    public void Switching_windows_clears_but_opening_flowling_does_not()
    {
        _user.Press(100, 100, onText: true).Move(200, 100).Release();
        _user.Foreground = IntPtr.Zero; // one of FlowLing's own windows
        _user.Wait(500);
        _user.Foreground = new IntPtr(1);
        _user.Wait(500);
        Assert.Equal([Kind.TextSelected], _user.Events);

        _user.Foreground = new IntPtr(2);
        _user.Wait(500);

        Assert.Equal([Kind.TextSelected, Kind.Cleared], _user.Events);
    }

    [Fact]
    public void Dragging_text_in_a_background_window_selects_there()
    {
        _user.Press(100, 100, onText: true).Move(200, 100).Release().Wait(800);
        _user.Press(700, 100, onText: true);
        _user.Foreground = new IntPtr(2);
        _user.Move(800, 100).Release().Wait(1000);

        Assert.Equal([Kind.TextSelected, Kind.Cleared, Kind.TextSelected], _user.Events);
    }

    [Theory]
    [InlineData("terminal", true, ClipboardCopyMode.Never)]
    [InlineData("terminal", false, ClipboardCopyMode.Never)]
    [InlineData("ide", true, ClipboardCopyMode.Full)]
    [InlineData("ide", false, ClipboardCopyMode.Never)]
    [InlineData("chat", true, ClipboardCopyMode.Full)]
    [InlineData(null, false, ClipboardCopyMode.Quick)]
    public void Simulated_copy_depends_on_the_app_and_the_gesture(string? category, bool gesture, ClipboardCopyMode expected)
    {
        Assert.Equal(expected, ClipboardCopyPolicy.Decide(category, gesture));
    }

    /// <summary>Plays input to the tracker the way the monitor samples it, every 15 ms.</summary>
    private sealed class User
    {
        private long _now = 10_000;
        private int _x, _y;
        private bool _down;

        public SelectionGestureTracker Tracker { get; } = new();
        public List<Kind> Events { get; } = [];
        public IntPtr Foreground { get; set; } = new(1);
        public SelectionKeyAction Keys { get; set; }
        public bool Shift { get; set; }

        public User Press(int x, int y, bool onText, bool ownWindow = false)
        {
            (_x, _y, _down) = (x, y, true);
            return Sample(onText, ownWindow);
        }

        public User Move(int x, int y)
        {
            (_x, _y) = (x, y);
            return Sample();
        }

        public User Release()
        {
            _down = false;
            return Sample();
        }

        public User Click(int x, int y, bool onText) => Press(x, y, onText).Wait(45).Release();

        public User Wait(int ms)
        {
            for (var elapsed = 0; elapsed < ms; elapsed += 15)
                Sample();
            return this;
        }

        private User Sample(bool onText = false, bool ownWindow = false)
        {
            _now += 15;
            var kind = Tracker.Observe(new SelectionInputSample(
                _now, _x, _y, _down, Shift, onText, ownWindow, Foreground, Keys));
            if (kind != Kind.None)
                Events.Add(kind);
            return this;
        }
    }
}
