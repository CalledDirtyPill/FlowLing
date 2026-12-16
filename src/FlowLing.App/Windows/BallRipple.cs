using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace FlowLing.App.Windows;

/// <summary>
/// Two faint rings spreading once from the floating ball, to show where it is. A window of its own: the
/// ball's window is hardly larger than the ball. Clicks pass through, and it closes when the rings are gone.
/// </summary>
internal sealed class BallRipple : Window
{
    private const double Diameter = 132;

    private BallRipple(Color color)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        Width = Height = Diameter;

        var rings = new Grid();
        Content = rings;
        for (var i = 0; i < 2; i++)
            rings.Children.Add(CreateRing(color, TimeSpan.FromMilliseconds(160 + i * 200), isLast: i == 1));

        SourceInitialized += (_, _) =>
        {
            const int GWL_EXSTYLE = -20;
            const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLong(hwnd, GWL_EXSTYLE,
                GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE);
        };
    }

    public static BallRipple Play(Point center, Color color)
    {
        var ripple = new BallRipple(color)
        {
            Left = center.X - Diameter / 2,
            Top = center.Y - Diameter / 2
        };
        ripple.Show();
        return ripple;
    }

    private Ellipse CreateRing(Color color, TimeSpan delay, bool isLast)
    {
        var scale = new ScaleTransform(0.3, 0.3);
        var ring = new Ellipse
        {
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2.5,
            Margin = new Thickness(2),
            Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = scale
        };
        var duration = TimeSpan.FromMilliseconds(900);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var grow = new DoubleAnimation(0.3, 1, duration) { BeginTime = delay, EasingFunction = ease };
        var fade = new DoubleAnimation(0.6, 0, duration) { BeginTime = delay };
        if (isLast)
            fade.Completed += (_, _) => Close();

        ring.Loaded += (_, _) =>
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            ring.BeginAnimation(OpacityProperty, fade);
        };
        return ring;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
