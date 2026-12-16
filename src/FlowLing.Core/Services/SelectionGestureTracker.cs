namespace FlowLing.Core.Services;

public enum SelectionKeyAction
{
    None,
    /// <summary>Shift+arrows/Home/End/PageUp/PageDown or Ctrl+A is held down.</summary>
    Extend,
    /// <summary>A key that replaces or drops a selection (typing, Delete, Escape, plain arrows, cut, paste).</summary>
    Dismiss
}

/// <summary>One reading of the mouse and keyboard.</summary>
/// <param name="TextCursor">The pointer is the system I-beam. Only read when the left button goes down.</param>
/// <param name="OverOwnWindow">The pointer is over a FlowLing window. Only read when the button goes down.</param>
/// <param name="Foreground">The foreground window, or zero when it is one of FlowLing's own.</param>
public readonly record struct SelectionInputSample(
    long TimeMs,
    int X,
    int Y,
    bool LeftDown,
    bool ShiftDown,
    bool TextCursor,
    bool OverOwnWindow,
    IntPtr Foreground,
    SelectionKeyAction Keys);

public enum SelectionGestureKind
{
    None,
    /// <summary>Dragged or double-clicked starting on an I-beam: text was almost certainly selected.</summary>
    TextSelected,
    /// <summary>Selected with the keyboard; what was selected (text, files) is not known.</summary>
    KeyboardSelected,
    /// <summary>Dragged or double-clicked elsewhere: text in an app that draws its own pointer, or a
    /// scrollbar or window being moved. Only a UIA check can tell.</summary>
    Candidate,
    /// <summary>The selection is gone: a plain click, typing, or another window.</summary>
    Cleared
}

/// <summary>
/// Recognises text selection from what the user does instead of asking the application. The floating ball's
/// selected state follows this alone, so it changes once per gesture; it used to follow repeated UIA polls,
/// whose answers flickered between "selected", "empty" and "unknown" and restarted the ball's animation.
/// Pure logic: <see cref="SelectionGestureMonitor"/> feeds it samples.
/// </summary>
public sealed class SelectionGestureTracker
{
    /// <summary>Shorter movements are clicks with an unsteady hand.</summary>
    internal const int DragThresholdPx = 6;
    /// <summary>A click clears only after this pause, so a double-click does not blink off and on.</summary>
    internal const int ClickClearDelayMs = 250;

    private readonly int _doubleClickMs;
    private readonly int _doubleClickDistancePx;
    private bool _wasDown;
    private bool _ignorePress;
    private bool _pressOnText;
    private bool _pressWithShift;
    private bool _pressIsDoubleClick;
    private int _pressX;
    private int _pressY;
    private long _maxDistanceSquared;
    private long _lastClickMs = long.MinValue / 2;
    private int _lastClickX;
    private int _lastClickY;
    private long? _clearAtMs;
    private bool _extending;
    private IntPtr _foreground;

    public SelectionGestureTracker(int doubleClickMs = 500, int doubleClickDistancePx = 4)
    {
        _doubleClickMs = doubleClickMs;
        _doubleClickDistancePx = doubleClickDistancePx;
    }

    /// <summary>A gesture happened and nothing has cleared it since.</summary>
    public bool HasGesture { get; private set; }

    public SelectionGestureKind Observe(SelectionInputSample sample)
    {
        if (sample.Foreground != IntPtr.Zero && sample.Foreground != _foreground)
        {
            var first = _foreground == IntPtr.Zero;
            _foreground = sample.Foreground;
            // A press that activates the window belongs to the new window; keep tracking it below.
            if (!first && Clear())
            {
                TrackButton(sample);
                return SelectionGestureKind.Cleared;
            }
        }

        var mouse = TrackButton(sample);
        if (mouse != SelectionGestureKind.None)
            return mouse;

        if (sample.Keys == SelectionKeyAction.Extend)
        {
            _extending = true;
        }
        else if (_extending)
        {
            // Report once the keys are released, not for every character the selection grows by.
            _extending = false;
            return Begin(SelectionGestureKind.KeyboardSelected);
        }
        else if (sample.Keys == SelectionKeyAction.Dismiss && Clear())
        {
            return SelectionGestureKind.Cleared;
        }

        if (_clearAtMs is { } clearAt && sample.TimeMs >= clearAt && !sample.LeftDown && Clear())
            return SelectionGestureKind.Cleared;

        return SelectionGestureKind.None;
    }

    private SelectionGestureKind TrackButton(SelectionInputSample sample)
    {
        if (sample.LeftDown)
        {
            if (!_wasDown)
                BeginPress(sample);
            else
                _maxDistanceSquared = Math.Max(_maxDistanceSquared, DistanceSquared(sample.X, sample.Y, _pressX, _pressY));
            _wasDown = true;
            return SelectionGestureKind.None;
        }

        if (!_wasDown)
            return SelectionGestureKind.None;

        _wasDown = false;
        if (_ignorePress)
            return SelectionGestureKind.None;

        _maxDistanceSquared = Math.Max(_maxDistanceSquared, DistanceSquared(sample.X, sample.Y, _pressX, _pressY));
        var dragged = _maxDistanceSquared >= DragThresholdPx * DragThresholdPx;
        if (dragged || _pressIsDoubleClick)
            return Begin(_pressOnText ? SelectionGestureKind.TextSelected : SelectionGestureKind.Candidate);
        if (_pressWithShift && _pressOnText)
            return Begin(SelectionGestureKind.TextSelected);

        _clearAtMs = sample.TimeMs + ClickClearDelayMs;
        return SelectionGestureKind.None;
    }

    private void BeginPress(SelectionInputSample sample)
    {
        _ignorePress = sample.OverOwnWindow;
        if (_ignorePress)
            return;

        _pressX = sample.X;
        _pressY = sample.Y;
        _maxDistanceSquared = 0;
        _pressOnText = sample.TextCursor;
        _pressWithShift = sample.ShiftDown;
        _pressIsDoubleClick =
            sample.TimeMs - _lastClickMs <= _doubleClickMs &&
            DistanceSquared(sample.X, sample.Y, _lastClickX, _lastClickY) <= (long)_doubleClickDistancePx * _doubleClickDistancePx;
        _lastClickMs = sample.TimeMs;
        _lastClickX = sample.X;
        _lastClickY = sample.Y;
        _clearAtMs = null;
    }

    private SelectionGestureKind Begin(SelectionGestureKind kind)
    {
        _clearAtMs = null;
        HasGesture = true;
        return kind;
    }

    private bool Clear()
    {
        _clearAtMs = null;
        _extending = false;
        var had = HasGesture;
        HasGesture = false;
        return had;
    }

    private static long DistanceSquared(int x1, int y1, int x2, int y2)
    {
        long dx = x1 - x2, dy = y1 - y2;
        return dx * dx + dy * dy;
    }
}
