using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace FlowLing.App.Windows;

/// <summary>
/// Short transitions for the main window, declared in styles: a trigger sets the target value and the element
/// eases to it. Values set before an element is loaded apply at once, so nothing animates while a page opens,
/// and everything is instant when Windows' "Animation effects" setting is off.
/// </summary>
public static class Motion
{
    private static readonly Duration Quick = TimeSpan.FromMilliseconds(130);
    private static readonly Duration Move = TimeSpan.FromMilliseconds(180);
    private static readonly IEasingFunction Ease = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    internal static bool IsEnabled => SystemParameters.ClientAreaAnimation;

    private static bool CanAnimate(DependencyObject target) => IsEnabled && target is FrameworkElement { IsLoaded: true };

    // ── Colours ──────────────────────────────────────────────

    /// <summary>Background of a Border, or Fill of a Shape.</summary>
    public static readonly DependencyProperty FillProperty = DependencyProperty.RegisterAttached(
        "Fill", typeof(Brush), typeof(Motion), new PropertyMetadata(null, (d, e) => ChangeBrush(
            d, d is Shape ? Shape.FillProperty : Border.BackgroundProperty, (Brush?)e.NewValue)));

    public static Brush? GetFill(DependencyObject d) => (Brush?)d.GetValue(FillProperty);
    public static void SetFill(DependencyObject d, Brush? value) => d.SetValue(FillProperty, value);

    public static readonly DependencyProperty OutlineProperty = DependencyProperty.RegisterAttached(
        "Outline", typeof(Brush), typeof(Motion), new PropertyMetadata(null, (d, e) =>
            ChangeBrush(d, Border.BorderBrushProperty, (Brush?)e.NewValue)));

    public static Brush? GetOutline(DependencyObject d) => (Brush?)d.GetValue(OutlineProperty);
    public static void SetOutline(DependencyObject d, Brush? value) => d.SetValue(OutlineProperty, value);

    private static void ChangeBrush(DependencyObject target, DependencyProperty property, Brush? brush)
    {
        if (!CanAnimate(target) || brush is not SolidColorBrush solid || target.GetValue(property) is not SolidColorBrush current)
        {
            target.SetValue(property, brush);
            return;
        }

        var (from, to) = (current.Color, solid.Color);
        // "Transparent" is transparent white; fade the visible colour instead of passing through white.
        if (from.A == 0)
            from = Color.FromArgb(0, to.R, to.G, to.B);
        if (to.A == 0)
            to = Color.FromArgb(0, from.R, from.G, from.B);

        // A fresh brush per change: the resource brushes are shared and frozen.
        var animated = new SolidColorBrush(from);
        animated.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(from, to, Quick) { EasingFunction = Ease });
        target.SetValue(property, animated);
    }

    // ── Position ─────────────────────────────────────────────

    /// <summary>Horizontal offset. The element's RenderTransform must be a TranslateTransform.</summary>
    public static readonly DependencyProperty OffsetXProperty = DependencyProperty.RegisterAttached(
        "OffsetX", typeof(double), typeof(Motion), new PropertyMetadata(0d, (d, e) =>
            ChangeTransform<TranslateTransform>(d, TranslateTransform.XProperty, (double)e.NewValue)));

    public static double GetOffsetX(DependencyObject d) => (double)d.GetValue(OffsetXProperty);
    public static void SetOffsetX(DependencyObject d, double value) => d.SetValue(OffsetXProperty, value);

    public static readonly DependencyProperty AngleProperty = DependencyProperty.RegisterAttached(
        "Angle", typeof(double), typeof(Motion), new PropertyMetadata(0d, (d, e) =>
            ChangeTransform<RotateTransform>(d, RotateTransform.AngleProperty, (double)e.NewValue)));

    public static double GetAngle(DependencyObject d) => (double)d.GetValue(AngleProperty);
    public static void SetAngle(DependencyObject d, double value) => d.SetValue(AngleProperty, value);

    private static void ChangeTransform<T>(DependencyObject target, DependencyProperty property, double value)
        where T : Transform, new()
    {
        var element = (UIElement)target;
        // Transforms written in a template are frozen and shared between its instances.
        if (element.RenderTransform is not T { IsFrozen: false } transform)
        {
            transform = element.RenderTransform is T shared ? (T)shared.Clone() : new T();
            element.RenderTransform = transform;
        }

        To(transform, property, value, CanAnimate(target));
    }

    internal static void To(IAnimatable target, DependencyProperty property, double value, bool animate)
    {
        if (animate)
        {
            target.BeginAnimation(property, new DoubleAnimation(value, Move) { EasingFunction = Ease });
            return;
        }

        target.BeginAnimation(property, null);
        ((DependencyObject)target).SetValue(property, value);
    }

    // ── Appearance ───────────────────────────────────────────

    /// <summary>Slow breathing while work is in progress.</summary>
    public static readonly DependencyProperty PulseProperty = DependencyProperty.RegisterAttached(
        "Pulse", typeof(bool), typeof(Motion), new PropertyMetadata(false, (d, e) =>
        {
            var element = (UIElement)d;
            if ((bool)e.NewValue && IsEnabled)
            {
                element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.3, TimeSpan.FromMilliseconds(700))
                {
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                });
            }
            else
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
            }
        }));

    public static bool GetPulse(DependencyObject d) => (bool)d.GetValue(PulseProperty);
    public static void SetPulse(DependencyObject d, bool value) => d.SetValue(PulseProperty, value);

    public static void FadeIn(UIElement? element)
    {
        // Released afterwards: text renders sharper without a lingering opacity animation.
        if (element is not null && CanAnimate(element))
        {
            element.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, Move) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop });
        }
    }

    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}

/// <summary>
/// Slides one highlight under the selected tab instead of giving every tab its own, and fades the page in.
/// The TabControl's template provides "TabIndicator" (in a Canvas behind the tabs) and the content host.
/// </summary>
internal sealed class TabIndicator
{
    private readonly TabControl _tabs;
    private readonly bool _vertical;

    private TabIndicator(TabControl tabs, bool vertical)
    {
        _tabs = tabs;
        _vertical = vertical;
        tabs.Loaded += (_, _) => Place(animate: false);
        tabs.SelectionChanged += (_, e) =>
        {
            // ComboBoxes and lists inside the pages raise the same routed event.
            if (!ReferenceEquals(e.OriginalSource, tabs))
                return;
            Place(animate: true);
            Motion.FadeIn(Part("PART_SelectedContentHost"));
        };
        // Switching the interface language changes the widths of the tabs.
        foreach (var tab in tabs.Items.OfType<TabItem>())
            tab.SizeChanged += (_, _) => Place(animate: false);
    }

    public static void Attach(TabControl tabs, bool vertical) => _ = new TabIndicator(tabs, vertical);

    private FrameworkElement? Part(string name) => _tabs.Template?.FindName(name, _tabs) as FrameworkElement;

    private void Place(bool animate)
    {
        if (!_tabs.IsLoaded || _tabs.SelectedItem is not TabItem tab ||
            Part("TabIndicator") is not { } indicator ||
            VisualTreeHelper.GetParent(indicator) is not FrameworkElement track)
            return;

        _tabs.UpdateLayout();
        var position = tab.TranslatePoint(new Point(), track);
        animate = animate && Motion.IsEnabled && indicator.ActualWidth > 0;
        if (_vertical)
        {
            indicator.Width = track.ActualWidth;
            indicator.Height = tab.ActualHeight;
            Motion.To(indicator, Canvas.TopProperty, position.Y, animate);
        }
        else
        {
            indicator.Height = tab.ActualHeight;
            Motion.To(indicator, Canvas.LeftProperty, position.X, animate);
            Motion.To(indicator, FrameworkElement.WidthProperty, tab.ActualWidth, animate);
        }
    }
}
