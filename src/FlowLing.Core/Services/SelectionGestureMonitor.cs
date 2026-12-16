using System.Runtime.InteropServices;
using FlowLing.Core.Services.Interop;

namespace FlowLing.Core.Services;

/// <summary>
/// Samples the mouse button, pointer shape and a few keys on its own thread and reports selection gestures.
/// It reads state instead of installing low-level hooks: a hook delays every mouse event in the system when
/// its owner is busy, and a keyboard hook looks like a key logger to antivirus tools. Keys are only reduced
/// to "extends / drops the selection"; which key it was is never kept.
/// </summary>
public sealed class SelectionGestureMonitor : IDisposable
{
    private const int ActiveIntervalMs = 15;
    private const int RestingIntervalMs = 40;
    private const int RestingAfterMs = 1000;
    private const int IdcIbeam = 32513;

    private static readonly int[] ExtendKeys = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28];
    private static readonly int[] DismissKeys =
    [
        0x08, 0x09, 0x0D, 0x1B, 0x20, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2E,
        .. Enumerable.Range(0x30, 10), .. Enumerable.Range(0x41, 26), .. Enumerable.Range(0x60, 16),
        .. Enumerable.Range(0xBA, 7), .. Enumerable.Range(0xDB, 4)
    ];

    private readonly object _gate = new();
    private readonly IntPtr _textCursor = LoadCursorW(IntPtr.Zero, IdcIbeam);
    private Thread? _thread;
    private ManualResetEventSlim? _stop;

    /// <summary>Raised on the monitor's thread.</summary>
    public event Action<SelectionGestureKind>? Gesture;

    public void Start()
    {
        lock (_gate)
        {
            if (_thread is not null)
                return;
            var stop = new ManualResetEventSlim();
            _stop = stop;
            _thread = new Thread(() => Run(stop)) { IsBackground = true, Name = "FlowLing selection gestures" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _stop?.Set();
            _stop = null;
            _thread = null;
        }
    }

    public void Dispose() => Stop();

    private void Run(ManualResetEventSlim stop)
    {
        var tracker = new SelectionGestureTracker(
            (int)GetDoubleClickTime(),
            Math.Max(4, GetSystemMetrics(SmCxDoubleClick)));
        var wasDown = false;
        var lastTick = 0u;
        var lastActivity = Environment.TickCount64;

        while (!stop.IsSet)
        {
            try
            {
                var now = Environment.TickCount64;
                NativeMethods.TryGetLastInputTick(out var tick);
                var inputChanged = tick != lastTick;
                if (inputChanged)
                {
                    lastTick = tick;
                    lastActivity = now;
                }

                var leftDown = IsDown(GetSystemMetrics(SmSwapButton) != 0 ? 0x02 : 0x01);
                GetCursorPos(out var point);
                var pressed = leftDown && !wasDown;
                wasDown = leftDown;

                var foreground = GetOtherForegroundWindow();
                var kind = tracker.Observe(new SelectionInputSample(
                    now, point.X, point.Y, leftDown,
                    ShiftDown: IsDown(0x10),
                    TextCursor: pressed && IsTextCursor(),
                    OverOwnWindow: pressed && IsOwnWindow(WindowFromPoint(point)),
                    Foreground: foreground,
                    // Typing into FlowLing's own windows does not touch the selection elsewhere.
                    Keys: foreground == IntPtr.Zero
                        ? SelectionKeyAction.None
                        : ReadKeys(tracker.HasGesture && inputChanged)));
                if (kind != SelectionGestureKind.None && !stop.IsSet)
                    Gesture?.Invoke(kind);

                stop.Wait(leftDown || now - lastActivity < RestingAfterMs ? ActiveIntervalMs : RestingIntervalMs);
            }
            catch (Exception ex)
            {
                ErrorLogger.Log(ex, "SelectionGestureMonitor");
                stop.Wait(1000);
            }
        }
    }

    private static SelectionKeyAction ReadKeys(bool checkDismiss)
    {
        var control = IsDown(0x11);
        var alt = IsDown(0x12);
        if (!alt && IsDown(0x10) && ExtendKeys.Any(IsDown))
            return SelectionKeyAction.Extend;
        if (control && !alt && IsDown(0x41))
            return SelectionKeyAction.Extend;
        if (!checkDismiss || alt)
            return SelectionKeyAction.None;

        // Ctrl+X and Ctrl+V replace the selection; other Ctrl shortcuts, above all Ctrl+C, keep it.
        if (control)
            return IsDown(0x58) || IsDown(0x56) ? SelectionKeyAction.Dismiss : SelectionKeyAction.None;
        return DismissKeys.Any(IsDown) ? SelectionKeyAction.Dismiss : SelectionKeyAction.None;
    }

    private bool IsTextCursor()
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        return _textCursor != IntPtr.Zero && GetCursorInfo(ref info) && info.hCursor == _textCursor;
    }

    private static IntPtr GetOtherForegroundWindow()
    {
        var hwnd = GetForegroundWindow();
        return IsOwnWindow(hwnd) ? IntPtr.Zero : hwnd;
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(hwnd, out var processId);
        return processId == Environment.ProcessId;
    }

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private const int SmSwapButton = 23;
    private const int SmCxDoubleClick = 36;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CURSORINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hCursor;
        public POINT ptScreenPos;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, int cursor);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
