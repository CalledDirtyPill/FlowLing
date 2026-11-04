using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using FlowLing.App.Localization;
using FlowLing.Core.Services;

namespace FlowLing.App.Windows;

public partial class BallWindow : Window
{
    private readonly System.Windows.Threading.DispatcherTimer _hideTimer;
    private readonly System.Windows.Threading.DispatcherTimer _outsideClickTimer;
    private readonly System.Windows.Threading.DispatcherTimer _toastTimer;
    private string _cachedOriginalText = "";
    private Point _leftButtonDownPoint;
    private bool _hasEnteredDragMode;
    private bool _hasTranslationResult;
    private TranslationPanelContent? _translationPanelContent;
    private BallVisualState _currentVisualState = BallVisualState.Unset;
    private readonly List<(DependencyObject target, DependencyProperty property)> _activeAnimations = new();
    private readonly List<System.Windows.Threading.DispatcherTimer> _completionTimers = new();
    private System.Windows.Threading.DispatcherTimer? _loopDelayTimer;
    private System.Windows.Threading.DispatcherTimer? _holdTimer;
    private BallVisualState _copyReturnState = BallVisualState.TextSelected;
    private BallVisualState _contextMenuReturnState = BallVisualState.Idle;
    private double _heldSwirlAngle;
    private bool _isCopyGesturePending;
    private bool _isLongPressActive;
    private bool _isFeedbackAnimationPlaying;
    private bool _isCopyConfirmPlaying;
    private bool _isContextMenuOpen;
    private bool _outsideClickArmed;
    private ContextMenu? _activeContextMenu;
    private readonly HoverTranslationSession _hoverTranslationSession = new();
    private readonly ILocalizationService _localization;
    private BallHintKind _currentHintKind = BallHintKind.Information;
    private const double DragThreshold = 4.0;

    // ── 色板 §4 ──────────────────────────────────────────
    private static readonly Color IdleColor = Color.FromRgb(0x67, 0x67, 0x72);
    private static readonly Color HoverColor = Color.FromRgb(0x5B, 0x5B, 0x65);
    private static readonly Color PressedColor = Color.FromRgb(0x4F, 0x4F, 0x58);
    private static readonly Color TextSelectedColor = Color.FromRgb(0x5F, 0x64, 0x70);
    private static readonly Color TextUncertainColor = Color.FromRgb(0x61, 0x5F, 0x70);
    private static readonly Color LongProcessingColor = Color.FromRgb(0x5E, 0x65, 0x73);
    private static readonly Color SuccessColor = Color.FromRgb(0x5F, 0x75, 0x67);
    private static readonly Color ErrorColor = Color.FromRgb(0x7A, 0x5B, 0x58);

    // ── 缓动曲线 §6.1 ─────────────────────────────────────
    private static readonly KeySpline EaseOut = new(0.22, 1, 0.36, 1);
    private static readonly KeySpline EaseIn = new(0.4, 0, 1, 1);
    private static readonly KeySpline SoftSpring = new(0.2, 1.25, 0.32, 1);
    private static readonly KeySpline SmoothInOut = new(0.65, 0, 0.35, 1);
    private static readonly KeySpline RollerCoaster = new(0.76, 0.08, 0.12, 1);
    // Like EaseOut but with a finite starting slope, so a late first frame cannot pop the hover scale.
    private static readonly KeySpline GentleOut = new(0.3, 0.3, 0.2, 1);

    public event EventHandler<HoverTranslationRequestEventArgs>? TranslationRequested;
    public event EventHandler<TranslationPanelContent>? OpenInGuiRequested;
    public event EventHandler? CopyRequested;
    public event EventHandler? ReTranslationRequested;
    public event EventHandler? TranslationCacheClearRequested;
    public event EventHandler? MainPanelRequested;
    public event EventHandler? DiagnosticsRequested;
    public event EventHandler? ContextMenuRequested;
    public event EventHandler? CloseTranslationModeRequested;
    public event EventHandler? ComparisonRequested;

    public string CachedText => _cachedOriginalText;
    public bool IsFeedbackAnimationPlaying => _isFeedbackAnimationPlaying;

    public BallWindow()
        : this(new LocalizationService(Application.Current?.Resources ?? new ResourceDictionary()))
    {
    }

    public BallWindow(ILocalizationService localization)
    {
        _localization = localization;
        InitializeComponent();
        SetBallState(BallVisualState.Idle);

        _hideTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            if (!_isContextMenuOpen && !BallRoot.IsMouseOver && !PopupRoot.IsMouseOver)
            {
                HidePanel();
                RestoreBallState();
            }
        };

        _outsideClickTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _outsideClickTimer.Tick += (_, _) => CloseTransientSurfacesOnOutsideClick();

        _toastTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (_currentHintKind == BallHintKind.NoText)
                HidePopup();
        };

        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;

        var exStyle = (int)GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);

        // Pay the popup window creation cost (60ms+ on first open) once, off the animation path.
        LocationChanged += (_, _) => RepositionPanel();
        _ = Dispatcher.BeginInvoke(EnsurePanelHost, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    // ── 弹窗宿主 ─────────────────────────────────────────────
    // The popup HWND is created once and kept open while the ball is visible; showing and hiding only
    // animate opacity and hit-testing. Toggling Popup.IsOpen recreated the layered window every time and
    // blocked the UI thread (~8ms, up to 18ms, 60ms+ the first time) exactly when a translation started,
    // which stalled the ball animation. Transparent pixels of a layered window are click-through.

    private bool _isPanelVisible;

    private void EnsurePanelHost()
    {
        if (IsVisible && !TranslationPopup.IsOpen)
            TranslationPopup.IsOpen = true;
    }

    private void ShowPanel()
    {
        _isPanelVisible = true;
        EnsurePanelHost();
        RepositionPanel();
        PopupRoot.IsHitTestVisible = true;
        PopupRoot.BeginAnimation(OpacityProperty,
            DoubleAnim(PopupRoot.Opacity, 1, TimeSpan.FromMilliseconds(120), EaseOut));
    }

    private void HidePanel()
    {
        _isPanelVisible = false;
        PopupRoot.IsHitTestVisible = false;
        PopupRoot.BeginAnimation(OpacityProperty,
            DoubleAnim(PopupRoot.Opacity, 0, TimeSpan.FromMilliseconds(100), EaseIn));
    }

    /// <summary>Popup placement is only computed on open; nudge it so the panel follows the ball.</summary>
    private void RepositionPanel()
    {
        if (!TranslationPopup.IsOpen)
            return;

        var offset = TranslationPopup.HorizontalOffset;
        TranslationPopup.HorizontalOffset = offset + 0.01;
        TranslationPopup.HorizontalOffset = offset;
    }

    /// <param name="transient">
    /// True for clipboard-captured text: polling cannot re-verify it, so it only lives while the popup is
    /// shown and is dropped by <see cref="RestoreBallState"/> once the popup closes.
    /// </param>
    public void SetCachedText(string text, bool transient = false)
    {
        _cachedTextIsTransient = transient;
        if (text == _cachedOriginalText)
            return;

        _cachedOriginalText = text;
        _translationPanelContent = null;
        _hasTranslationResult = false;
        SetBallState(BallVisualState.TextSelected);
    }

    public void ShowActive()
    {
        SetBallState(BallVisualState.TextSelected);
    }

    public void ShowUncertain()
    {
        if (string.IsNullOrWhiteSpace(_cachedOriginalText) && !_isPanelVisible)
            SetBallState(BallVisualState.TextUncertain);
    }

    public void ShowIdle()
    {
        if (string.IsNullOrWhiteSpace(_cachedOriginalText) && !_isPanelVisible)
            SetBallState(BallVisualState.Idle);
    }

    public bool IsPopupOpen => _isPanelVisible;

    public void ClearSelection()
    {
        _cachedOriginalText = "";
        _hasTranslationResult = false;
        _translationPanelContent = null;
        _toastTimer.Stop();
        HidePanel();
        UpdateOutsideClickMonitor();
        SetBallState(BallVisualState.Idle);
    }

    public void ShowResult(TranslationPresentationDecision presentation)
    {
        _toastTimer.Stop();
        SetBallState(BallVisualState.PreviewReady);
        _hasTranslationResult = true;
        _translationPanelContent = presentation.Content;
        // Notice: the quick result was shown although it failed the translation checks (see TranslationOutcome).
        SetPopupMeta(string.Join(" · ", new[]
        {
            presentation.Notice,
            presentation.IsTruncatedPreview ? L("Ball.Meta.LongText") : null
        }.Where(part => !string.IsNullOrWhiteSpace(part))));
        PopupResultText.Text = presentation.PopupText;
        SetPopupActionsVisible(true);
        ShowPanel();
        UpdateOutsideClickMonitor();
    }

    private void SetPopupMeta(string text)
    {
        PopupMetaText.Text = text;
        PopupMetaChip.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CopyResultButton_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Hints and toasts have no actions; hide the whole action bar instead of leaving it empty.</summary>
    private void SetPopupActionsVisible(bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        CopyResultButton.Visibility = visibility;
        ComparisonButton.Visibility = visibility;
        OpenInGuiButton.Visibility = visibility;
        PopupActions.Visibility = visibility;
    }

    public void ShowHint(string message, BallHintKind hintKind = BallHintKind.Information)
    {
        _currentHintKind = hintKind;
        if (hintKind == BallHintKind.NoText)
        {
            if (_isContextMenuOpen)
                return;

            ShowNoTextToast(message);
            return;
        }

        _toastTimer.Stop();
        var hintState = GetHintState(hintKind);
        SetBallState(hintState);
        _hasTranslationResult = false;
        SetPopupMeta("");
        PopupResultText.Text = message;
        SetPopupActionsVisible(false);
        ShowPanel();
        UpdateOutsideClickMonitor();
    }

    private void ShowNoTextToast(string message)
    {
        SetBallState(BallVisualState.Idle);
        _hasTranslationResult = false;
        SetPopupMeta("");
        PopupResultText.Text = message;
        SetPopupActionsVisible(false);
        ShowPanel();
        _toastTimer.Stop();
        _toastTimer.Start();
        UpdateOutsideClickMonitor();
    }

    public void ShowBallContextMenu(string toggleHotkey, bool diagnosticsEnabled = false)
    {
        _isContextMenuOpen = true;
        _contextMenuReturnState = _currentVisualState;
        _hideTimer.Stop();
        _toastTimer.Stop();
        HidePanel();
        if (!IsSwirlContext(_currentVisualState))
            SetBallState(BallVisualState.TextSelected);
        ApplyHoverOverlay();
        var menu = CreateContextMenu();
        _activeContextMenu = menu;
        menu.Closed += (_, _) =>
        {
            _isContextMenuOpen = false;
            _activeContextMenu = null;
            ContextMenu = null;
            if (_currentVisualState == BallVisualState.TextSelected && !IsSwirlContext(_contextMenuReturnState))
                SetBallState(_contextMenuReturnState);
            else
                RestoreHoverOverlay();
            UpdateOutsideClickMonitor();
        };
        var openPanelItem = new MenuItem
        {
            Header = L("Ball.Menu.OpenMainPanel")
        };
        openPanelItem.Click += (_, _) => MainPanelRequested?.Invoke(this, EventArgs.Empty);

        var copyItem = new MenuItem
        {
            Header = L("Ball.Menu.CopyQuickTranslation"),
            IsEnabled = _hasTranslationResult
        };
        copyItem.Click += (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty);

        var retryItem = new MenuItem
        {
            Header = L("Ball.Menu.RetryQuickTranslation")
        };
        retryItem.Click += (_, _) => ReTranslationRequested?.Invoke(this, EventArgs.Empty);

        var clearCacheItem = new MenuItem
        {
            Header = L("Ball.Menu.ClearCache")
        };
        clearCacheItem.Click += (_, _) => TranslationCacheClearRequested?.Invoke(this, EventArgs.Empty);

        var closeItem = new MenuItem
        {
            Header = _localization.Format("Ball.Menu.Close", toggleHotkey)
        };
        closeItem.Click += (_, _) => CloseTranslationModeRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(openPanelItem);
        menu.Items.Add(copyItem);
        menu.Items.Add(retryItem);
        menu.Items.Add(clearCacheItem);
        menu.Items.Add(new Separator());
        if (diagnosticsEnabled)
        {
            var diagnosticsItem = new MenuItem
            {
                Header = L("Ball.Menu.Diagnostics")
            };
            diagnosticsItem.Click += (_, _) => DiagnosticsRequested?.Invoke(this, EventArgs.Empty);
            menu.Items.Add(diagnosticsItem);
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(closeItem);
        menu.PlacementTarget = BallShape;
        menu.StaysOpen = false;
        ContextMenu = menu;
        menu.IsOpen = true;
        UpdateOutsideClickMonitor();
    }

    private static ContextMenu CreateContextMenu()
    {
        var menu = new ContextMenu
        {
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(216, 217, 222)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4)
        };
        menu.Resources[SystemColors.HighlightBrushKey] = new SolidColorBrush(Color.FromRgb(229, 231, 235));
        menu.Resources[SystemColors.HighlightTextBrushKey] = new SolidColorBrush(Color.FromRgb(36, 36, 40));
        menu.Resources[typeof(MenuItem)] = CreateMenuItemStyle();
        return menu;
    }

    private static Style CreateMenuItemStyle()
    {
        var style = new Style(typeof(MenuItem));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 156.0));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 6, 18, 6)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, new SolidColorBrush(Color.FromRgb(36, 36, 40))));
        style.Setters.Add(new Setter(Control.FontFamilyProperty, new FontFamily("Microsoft YaHei UI, Segoe UI")));
        style.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
        style.Setters.Add(new Setter(Control.TemplateProperty, CreateMenuItemTemplate()));
        return style;
    }

    private static ControlTemplate CreateMenuItemTemplate()
    {
        var template = new ControlTemplate(typeof(MenuItem));

        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "ItemBorder";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);

        template.VisualTree = border;
        template.Triggers.Add(new Trigger
        {
            Property = MenuItem.IsHighlightedProperty,
            Value = true,
            Setters =
            {
                new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromRgb(242, 243, 245)), "ItemBorder")
            }
        });
        template.Triggers.Add(new Trigger
        {
            Property = MenuItem.IsEnabledProperty,
            Value = false,
            Setters =
            {
                new Setter(UIElement.OpacityProperty, 0.45, "ItemBorder")
            }
        });

        return template;
    }

    public void HidePopup()
    {
        _toastTimer.Stop();
        HidePanel();
        UpdateOutsideClickMonitor();
        RestoreBallState();
    }

    public void SetMode(bool isActive)
    {
        Visibility = isActive ? Visibility.Visible : Visibility.Collapsed;
        if (!isActive)
        {
            HidePopup();
            TranslationPopup.IsOpen = false;
        }
        else
        {
            _ = Dispatcher.BeginInvoke(EnsurePanelHost, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        SetBallState(isActive && !string.IsNullOrWhiteSpace(_cachedOriginalText) ? BallVisualState.TextSelected : BallVisualState.Idle);
    }

    // ════════════════════════════════════════════════════════════
    // 动效系统 —— 基于 BeginAnimation（不依赖 Storyboard 时钟树）
    // ════════════════════════════════════════════════════════════

    private void SetBallState(BallVisualState state)
    {
        if (state == BallVisualState.Error)
        {
            _isFeedbackAnimationPlaying = false;
            _isCopyConfirmPlaying = false;
            _isCopyGesturePending = false;
            _isLongPressActive = false;
            CancelHoldTimer();
        }

        if (_isCopyConfirmPlaying && state != BallVisualState.Error)
            return;

        if (_currentVisualState == state && state != BallVisualState.LongProcessing)
            return;

        if (state == BallVisualState.PreviewReady)
            _heldSwirlAngle = NormalizeAngle(SwirlRotorRotation.Angle);

        var previousState = _currentVisualState;
        var preserveSwirl = IsSwirlContext(previousState) && IsSwirlContext(state);
        var exitSwirlToIdle = IsSwirlContext(previousState) && state == BallVisualState.Idle;
        _currentVisualState = state;
        StopAnimations();
        if (exitSwirlToIdle)
        {
            StartSwirlToIdleAnimation(swirlSpinning: previousState == BallVisualState.LongProcessing);
            return;
        }

        if (!preserveSwirl)
            TransitionToNeutral(previousState);
        else
            SettleOuterIconLayer();
        ApplyBallState(state);
        if (state == BallVisualState.LongProcessing || BallRoot.IsMouseOver || PopupRoot.IsMouseOver)
            ApplyHoverOverlay();
    }

    private static bool IsSwirlContext(BallVisualState state)
    {
        return state is BallVisualState.TextSelected
            or BallVisualState.LongProcessing
            or BallVisualState.PreviewReady;
    }

    private bool _cachedTextIsTransient;

    private void RestoreBallState()
    {
        if (_cachedTextIsTransient && !_isPanelVisible)
        {
            _cachedOriginalText = "";
            _cachedTextIsTransient = false;
        }

        SetBallState(string.IsNullOrWhiteSpace(_cachedOriginalText) ? BallVisualState.Idle : BallVisualState.TextSelected);
    }

    private void ApplyBallState(BallVisualState state)
    {
        switch (state)
        {
            case BallVisualState.Idle:
                AnimatePetalColor(CurrentStaticColor(), IdleColor, TimeSpan.FromMilliseconds(180), SmoothInOut);
                AnimateSwirlColor(CurrentSwirlColor(), IdleColor, TimeSpan.FromMilliseconds(180), SmoothInOut);
                AnimateRotorOpacity(1, 0, NeutralDuration);
                break;
            case BallVisualState.TextSelected:
                StartTextSelectedAnimation(weakened: false);
                break;
            case BallVisualState.TextUncertain:
                StartTextSelectedAnimation(weakened: true);
                break;
            case BallVisualState.LongProcessing:
                AnimatePetalColor(CurrentStaticColor(), LongProcessingColor, TimeSpan.FromMilliseconds(180), SmoothInOut);
                StartLongProcessingAnimation();
                break;
            case BallVisualState.PreviewReady:
                StartPreviewReadyAnimation();
                break;
            case BallVisualState.Error:
                StartErrorAnimation();
                break;
        }
    }

    private void ResetBallTransforms()
    {
        StaticRotor.Opacity = 1;
        SwirlRotor.Opacity = 0;
        BallIcon.Opacity = 1;
        BallIconScale.ScaleX = 1;
        BallIconScale.ScaleY = 1;
        BallIconRotation.Angle = 0;
        SwirlRotorRotation.Angle = 0;

        ResetPetalTransforms(Petal1Scale, Petal1Skew, Petal1Rotation, Petal1Translate, 0);
        ResetPetalTransforms(Petal2Scale, Petal2Skew, Petal2Rotation, Petal2Translate, 0);
        ResetPetalTransforms(Petal3Scale, Petal3Skew, Petal3Rotation, Petal3Translate, 0);
        ResetSwirlTransforms();
    }

    private static readonly TimeSpan NeutralDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// The outer icon layer (rotation + opacity) is owned by the uncertain state. Swirl-to-swirl changes
    /// call StopAnimations, which would freeze an unfinished settle of this layer mid-way and leave it to be
    /// snapped later, so those paths keep settling it from where it is.
    /// </summary>
    private void SettleOuterIconLayer()
    {
        SettleRotation(BallIconRotation, forward: false, inMotion: true);
        AnimateDoubleTo(BallIcon, OpacityProperty, 1, NeutralDuration, SmoothInOut);
    }

    /// <summary>
    /// Moves every transform from wherever the previous state left it back to the neutral pose.
    /// Unlike <see cref="ResetBallTransforms"/> this starts from the current on-screen values, so a state
    /// change never produces a single-frame jump. The next state's animations override what they own.
    /// </summary>
    private void TransitionToNeutral(BallVisualState previousState)
    {
        var d = NeutralDuration;
        AnimateDoubleTo(BallIcon, OpacityProperty, 1, d, SmoothInOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, 1, d, EaseOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, 1, d, EaseOut);
        SettleRotation(BallIconRotation, forward: false, inMotion: previousState == BallVisualState.TextUncertain);
        SettleRotation(SwirlRotorRotation, forward: true, inMotion: previousState == BallVisualState.LongProcessing);

        foreach (var (scale, skew, rotation, translate) in new[]
        {
            (Petal1Scale, Petal1Skew, Petal1Rotation, Petal1Translate),
            (Petal2Scale, Petal2Skew, Petal2Rotation, Petal2Translate),
            (Petal3Scale, Petal3Skew, Petal3Rotation, Petal3Translate)
        })
        {
            AnimateDoubleTo(scale, ScaleTransform.ScaleXProperty, 1, d, SmoothInOut);
            AnimateDoubleTo(scale, ScaleTransform.ScaleYProperty, 1, d, SmoothInOut);
            AnimateDoubleTo(skew, SkewTransform.AngleXProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(rotation, RotateTransform.AngleProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(translate, TranslateTransform.XProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(translate, TranslateTransform.YProperty, 0, d, SmoothInOut);
        }

        foreach (var (rotation, translate) in new[]
        {
            (SwirlPetal1Rotation, SwirlPetal1Translate),
            (SwirlPetal2Rotation, SwirlPetal2Translate),
            (SwirlPetal3Rotation, SwirlPetal3Translate)
        })
        {
            AnimateDoubleTo(rotation, RotateTransform.AngleProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(translate, TranslateTransform.XProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(translate, TranslateTransform.YProperty, 0, d, SmoothInOut);
        }
    }

    /// <summary>Animates from the current value; if already there, pins the value and drops any running animation.</summary>
    private void AnimateDoubleTo(DependencyObject target, DependencyProperty property, double to,
        TimeSpan duration, KeySpline easing)
    {
        var current = (double)target.GetValue(property);
        if (Math.Abs(current - to) < 0.0001)
        {
            ClearTrackedAnimation(target, property);
            target.SetValue(property, to);
            return;
        }

        TrackedBeginAnimation(target, property, DoubleAnim(current, to, duration, easing));
    }

    /// <summary>
    /// Brings a spinning layer to rest on the nearest 120° multiple in its direction of travel.
    /// The three-petal icon is 3-fold symmetric, so that pose looks identical to 0° and the spin
    /// decelerates instead of snapping back or unwinding several turns.
    /// </summary>
    private void SettleRotation(RotateTransform rotation, bool forward, bool inMotion)
    {
        var current = rotation.Angle;
        var target = NearestSymmetricAngle(current, forward);
        if (Math.Abs(target - current) < 0.01)
        {
            ClearTrackedAnimation(rotation, RotateTransform.AngleProperty);
            rotation.Angle = target;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(Math.Clamp(Math.Abs(target - current) * 3, 140, 380));
        // Continuing a spin keeps moving immediately (GentleOut, finite start slope); starting from rest must
        // accelerate (SmoothInOut). A steep start (EaseOut) let one late frame show a large chunk at once;
        // the machine does produce occasional 20-30ms frames.
        TrackedBeginAnimation(rotation, RotateTransform.AngleProperty,
            DoubleAnim(current, target, duration, inMotion ? GentleOut : SmoothInOut));
    }

    internal static double NearestSymmetricAngle(double angle, bool forward)
    {
        const double step = 120;
        const double tolerance = 0.5;
        var lower = Math.Floor(angle / step) * step;
        if (Math.Abs(angle - lower) < tolerance)
            return lower;
        if (Math.Abs(lower + step - angle) < tolerance)
            return lower + step;
        return forward ? lower + step : lower;
    }

    private Color CurrentStaticColor() => (BallPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;

    private Color CurrentSwirlColor() => (SwirlPetal1.Fill as SolidColorBrush)?.Color ?? TextSelectedColor;

    private static void ResetPetalTransforms(ScaleTransform scale, SkewTransform skew,
        RotateTransform rotation, TranslateTransform translate, double baseAngle)
    {
        scale.ScaleX = 1;
        scale.ScaleY = 1;
        skew.AngleX = 0;
        rotation.Angle = baseAngle;
        translate.X = 0;
        translate.Y = 0;
    }

    // ── 动画生命周期 ─────────────────────────────────────────

    private void StartSwirlToIdleAnimation(bool swirlSpinning)
    {
        var dur = TimeSpan.FromMilliseconds(220);

        // Everything starts from the current on-screen values: this exit can interrupt a fade-in
        // that is still running, and snapping rotor opacity/colour here was a visible jump.
        SettleOuterIconLayer();
        AnimatePetalColor(CurrentStaticColor(), IdleColor, TimeSpan.FromMilliseconds(180), SmoothInOut);
        AnimateSwirlColor(CurrentSwirlColor(), IdleColor, TimeSpan.FromMilliseconds(180), SmoothInOut);
        AnimateSwirlPetalsTo(0, 0, 0, dur, SmoothInOut);
        SettleRotation(SwirlRotorRotation, forward: true, inMotion: swirlSpinning);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty,
            DoubleAnim(BallIconScale.ScaleX, 1, TimeSpan.FromMilliseconds(180), EaseOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty,
            DoubleAnim(BallIconScale.ScaleY, 1, TimeSpan.FromMilliseconds(180), EaseOut));
        AnimateRotorOpacity(1, 0, dur);

        ScheduleCompletion(dur, () =>
        {
            ResetBallTransforms();
            SetPetalColor(IdleColor);
            if (BallRoot.IsMouseOver || PopupRoot.IsMouseOver)
                ApplyHoverOverlay();
        });
    }

    private void StopAnimations()
    {
        foreach (var t in _completionTimers) t.Stop();
        _completionTimers.Clear();
        _loopDelayTimer?.Stop();
        _loopDelayTimer = null;

        foreach (var (target, prop) in _activeAnimations)
        {
            var currentValue = target.GetValue(prop);
            BeginAnimation(target, prop, null);
            target.SetValue(prop, currentValue);
        }
        _activeAnimations.Clear();
    }

    private void UpdateOutsideClickMonitor()
    {
        if (_isPanelVisible || _isContextMenuOpen)
        {
            _outsideClickArmed = false;
            _outsideClickTimer.Start();
        }
        else
        {
            _outsideClickArmed = false;
            _outsideClickTimer.Stop();
        }
    }

    private void CloseTransientSurfacesOnOutsideClick()
    {
        var isMouseDown = IsGlobalMouseButtonDown();
        if (!isMouseDown)
        {
            _outsideClickArmed = true;
            return;
        }

        if (!_outsideClickArmed)
            return;

        if (BallRoot.IsMouseOver || PopupRoot.IsMouseOver || IsCursorOverContextMenu())
            return;

        _activeContextMenu?.SetCurrentValue(ContextMenu.IsOpenProperty, false);
        _activeContextMenu = null;
        ContextMenu = null;
        _isContextMenuOpen = false;

        if (_isPanelVisible)
        {
            HidePanel();
            RestoreBallState();
        }
        else
        {
            RestoreHoverOverlay();
        }

        UpdateOutsideClickMonitor();
    }

    private static bool IsGlobalMouseButtonDown()
    {
        const int VK_LBUTTON = 0x01;
        const int VK_RBUTTON = 0x02;
        const int VK_MBUTTON = 0x04;
        return IsKeyDown(VK_LBUTTON) || IsKeyDown(VK_RBUTTON) || IsKeyDown(VK_MBUTTON);
    }

    private static bool IsKeyDown(int virtualKey)
    {
        return (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    private bool IsCursorOverContextMenu()
    {
        if (_activeContextMenu == null || !_activeContextMenu.IsVisible)
            return false;

        if (!GetCursorPos(out var cursorPt))
            return false;

        try
        {
            var pt = _activeContextMenu.PointFromScreen(
                new Point(cursorPt.X, cursorPt.Y));
            return _activeContextMenu.InputHitTest(pt) != null;
        }
        catch
        {
            return false;
        }
    }

    private void TrackedBeginAnimation(DependencyObject target,
        DependencyProperty property, AnimationTimeline animation)
    {
        _activeAnimations.RemoveAll(a => a.target == target && a.property == property);
        BeginAnimation(target, property, animation);
        _activeAnimations.Add((target, property));
    }

    private void ClearTrackedAnimation(DependencyObject target, DependencyProperty property)
    {
        if (_activeAnimations.RemoveAll(a => a.target == target && a.property == property) > 0)
            BeginAnimation(target, property, null);
    }

    private static void BeginAnimation(DependencyObject target,
        DependencyProperty property, AnimationTimeline? animation)
    {
        switch (target)
        {
            case Animatable animatable:
                animatable.BeginAnimation(property, animation);
                break;
            case UIElement element:
                element.BeginAnimation(property, animation);
                break;
            case ContentElement element:
                element.BeginAnimation(property, animation);
                break;
            default:
                throw new InvalidOperationException($"Target {target.GetType().Name} does not support animation.");
        }
    }

    private void ScheduleCompletion(TimeSpan delay, Action callback)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = delay };
        _completionTimers.Add(timer);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _completionTimers.Remove(timer);
            callback();
        };
        timer.Start();
    }

    private void StartHoldTimer()
    {
        _holdTimer?.Stop();
        _holdTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _holdTimer.Tick += (_, _) =>
        {
            _holdTimer?.Stop();
            _holdTimer = null;
            if (_isCopyGesturePending && !_hasEnteredDragMode && !_isFeedbackAnimationPlaying)
                BeginLongPressVisual();
        };
        _holdTimer.Start();
    }

    private void CancelHoldTimer()
    {
        _holdTimer?.Stop();
        _holdTimer = null;
    }

    private void BeginLongPressVisual()
    {
        _isLongPressActive = true;
        _isCopyGesturePending = false;
        var currentColor = (SwirlPetal1.Fill as SolidColorBrush)?.Color ?? TextSelectedColor;
        AnimateSwirlColor(currentColor, PressedColor, TimeSpan.FromMilliseconds(120), EaseIn);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty,
            DoubleAnim(BallIconScale.ScaleX, 0.94, TimeSpan.FromMilliseconds(120), EaseIn));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty,
            DoubleAnim(BallIconScale.ScaleY, 0.94, TimeSpan.FromMilliseconds(120), EaseIn));
    }

    private void ReleaseLongPressVisual()
    {
        _isLongPressActive = false;
        var targetColor = _copyReturnState == BallVisualState.PreviewReady ? SuccessColor : TextSelectedColor;
        AnimateSwirlColor((SwirlPetal1.Fill as SolidColorBrush)?.Color ?? PressedColor,
            targetColor, TimeSpan.FromMilliseconds(160), EaseOut);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty,
            DoubleAnim(BallIconScale.ScaleX, BallRoot.IsMouseOver ? 1.08 : 1, TimeSpan.FromMilliseconds(180), SoftSpring));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty,
            DoubleAnim(BallIconScale.ScaleY, BallRoot.IsMouseOver ? 1.08 : 1, TimeSpan.FromMilliseconds(180), SoftSpring));
    }

    // ── 颜色 ─────────────────────────────────────────────────

    private void SetPetalColor(Color color)
    {
        SetPathFill(BallPetal1, color);
        SetPathFill(BallPetal2, color);
        SetPathFill(BallPetal3, color);
        SetSwirlColor(color);
    }

    private void SetStaticPetalColor(Color color)
    {
        SetPathFill(BallPetal1, color);
        SetPathFill(BallPetal2, color);
        SetPathFill(BallPetal3, color);
    }

    private void SetSwirlColor(Color color)
    {
        SetPathFill(SwirlPetal1, color);
        SetPathFill(SwirlPetal2, color);
        SetPathFill(SwirlPetal3, color);
    }

    private void AnimatePetalColor(Color from, Color to, TimeSpan duration, KeySpline easing)
    {
        foreach (var petal in new[] { BallPetal1, BallPetal2, BallPetal3 })
        {
            var brush = PrepareAnimatedFill(petal, from);
            var anim = new ColorAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new SplineColorKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new SplineColorKeyFrame(to, KeyTime.FromTimeSpan(duration), easing));
            TrackedBeginAnimation(brush, SolidColorBrush.ColorProperty, anim);
        }
    }

    private void AnimateSwirlColor(Color from, Color to, TimeSpan duration, KeySpline easing)
    {
        foreach (var petal in new[] { SwirlPetal1, SwirlPetal2, SwirlPetal3 })
        {
            var brush = PrepareAnimatedFill(petal, from);
            var anim = new ColorAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new SplineColorKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new SplineColorKeyFrame(to, KeyTime.FromTimeSpan(duration), easing));
            TrackedBeginAnimation(brush, SolidColorBrush.ColorProperty, anim);
        }
    }

    private static double NormalizeAngle(double angle)
    {
        var normalized = angle % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }

    // ── Transform 动效辅助 ───────────────────────────────────

    private static DoubleAnimationUsingKeyFrames DoubleAnim(double from, double to,
        TimeSpan duration, KeySpline easing)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(duration), easing));
        return anim;
    }

    private void AnimatePetalCompress(ScaleTransform scale, SkewTransform skew,
        TranslateTransform translate, double scaleX, double scaleY, double skewX,
        double translateY, TimeSpan duration, KeySpline easing)
    {
        TrackedBeginAnimation(scale, ScaleTransform.ScaleXProperty, DoubleAnim(1, scaleX, duration, easing));
        TrackedBeginAnimation(scale, ScaleTransform.ScaleYProperty, DoubleAnim(1, scaleY, duration, easing));
        TrackedBeginAnimation(skew, SkewTransform.AngleXProperty, DoubleAnim(0, skewX, duration, easing));
        TrackedBeginAnimation(translate, TranslateTransform.YProperty, DoubleAnim(0, translateY, duration, easing));
    }

    private void AnimateAllPetalsCompressed(double scaleX, double scaleY, double skewX,
        double translateY, TimeSpan duration, KeySpline easing)
    {
        AnimatePetalCompress(Petal1Scale, Petal1Skew, Petal1Translate, scaleX, scaleY, skewX, translateY, duration, easing);
        AnimatePetalCompress(Petal2Scale, Petal2Skew, Petal2Translate, scaleX, scaleY, skewX, translateY, duration, easing);
        AnimatePetalCompress(Petal3Scale, Petal3Skew, Petal3Translate, scaleX, scaleY, skewX, translateY, duration, easing);
    }

    private void AnimateRotorOpacity(double staticTo, double swirlTo, TimeSpan duration)
    {
        TrackedBeginAnimation(StaticRotor, OpacityProperty,
            DoubleAnim(StaticRotor.Opacity, staticTo, duration, SmoothInOut));
        TrackedBeginAnimation(SwirlRotor, OpacityProperty,
            DoubleAnim(SwirlRotor.Opacity, swirlTo, duration, SmoothInOut));
    }

    private static DoubleAnimation LinearDoubleAnim(double from, double to, TimeSpan duration)
    {
        return new DoubleAnimation(from, to, duration);
    }

    private void ResetSwirlTransforms()
    {
        SwirlPetal1Rotation.Angle = 0;
        SwirlPetal2Rotation.Angle = 0;
        SwirlPetal3Rotation.Angle = 0;
        SwirlPetal1Translate.X = 0;
        SwirlPetal1Translate.Y = 0;
        SwirlPetal2Translate.X = 0;
        SwirlPetal2Translate.Y = 0;
        SwirlPetal3Translate.X = 0;
        SwirlPetal3Translate.Y = 0;
    }

    // ── TextSelected / TextSelectedSwirl ──

    private void StartTextSelectedAnimation(bool weakened)
    {
        var currentColor = SwirlRotor.Opacity > 0
            ? (SwirlPetal1.Fill as SolidColorBrush)?.Color ?? TextSelectedColor
            : (BallPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;
        var targetColor = weakened ? TextUncertainColor : TextSelectedColor;
        var dur = TimeSpan.FromMilliseconds(180);

        AnimatePetalColor(currentColor, targetColor, dur, SmoothInOut);
        AnimateSwirlColor(currentColor, targetColor, dur, SmoothInOut);

        if (!weakened)
        {
            AnimateRotorOpacity(0, 1, TimeSpan.FromMilliseconds(220));
            AnimateSwirlPetalsTo(-8.96, -49.19, 80, TimeSpan.FromMilliseconds(260), SmoothInOut);
            return;
        }

        AnimateRotorOpacity(1, 0, TimeSpan.FromMilliseconds(160));
        AnimateDoubleTo(BallIcon, OpacityProperty, 0.88, NeutralDuration, SmoothInOut);
        var spinStart = BallIconRotation.Angle;
        var uncertainSpin = DoubleAnim(spinStart, spinStart - 360, TimeSpan.FromSeconds(3.8), RollerCoaster);
        uncertainSpin.RepeatBehavior = RepeatBehavior.Forever;
        TrackedBeginAnimation(BallIconRotation, RotateTransform.AngleProperty, uncertainSpin);
    }

    private void ScheduleLoopStart(TimeSpan delay, Action startLoops)
    {
        _loopDelayTimer?.Stop();
        _loopDelayTimer = new System.Windows.Threading.DispatcherTimer { Interval = delay };
        _loopDelayTimer.Tick += (_, _) =>
        {
            _loopDelayTimer.Stop();
            _loopDelayTimer = null;
            startLoops();
        };
        _loopDelayTimer.Start();
    }

    // ── LongProcessing：TextSelectedSwirl + HoverOverlay + 2x spin ─────

    private void StartLongProcessingAnimation()
    {
        AnimateSwirlColor(CurrentSwirlColor(), LongProcessingColor, TimeSpan.FromMilliseconds(180), SmoothInOut);
        AnimateRotorOpacity(0, 1, TimeSpan.FromMilliseconds(180));
        AnimateSwirlPetalsTo(-8.96, -49.19, 80, TimeSpan.FromMilliseconds(220), SmoothInOut);
        ApplyHoverOverlay();
        var currentAngle = NormalizeAngle(SwirlRotorRotation.Angle);
        var spin = LinearDoubleAnim(currentAngle, currentAngle + 360, TimeSpan.FromSeconds(2.8));
        spin.RepeatBehavior = RepeatBehavior.Forever;
        TrackedBeginAnimation(SwirlRotorRotation, RotateTransform.AngleProperty, spin);
    }

    private void AnimateSwirlPetalsTo(double translateX, double translateY, double angle,
        TimeSpan duration, KeySpline easing)
    {
        foreach (var (rotation, translate) in new[]
        {
            (SwirlPetal1Rotation, SwirlPetal1Translate),
            (SwirlPetal2Rotation, SwirlPetal2Translate),
            (SwirlPetal3Rotation, SwirlPetal3Translate)
        })
        {
            TrackedBeginAnimation(translate, TranslateTransform.XProperty,
                DoubleAnim(translate.X, translateX, duration, easing));
            TrackedBeginAnimation(translate, TranslateTransform.YProperty,
                DoubleAnim(translate.Y, translateY, duration, easing));
            TrackedBeginAnimation(rotation, RotateTransform.AngleProperty,
                DoubleAnim(rotation.Angle, angle, duration, easing));
        }
    }

    // ── Pressed（对齐 pressed-compress&copied-rebound.html Demo 5）──

    private void ApplyPressedVisual()
    {
        var currentColor = (BallPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;
        var dur = TimeSpan.FromMilliseconds(100);

        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, DoubleAnim(1, 0.92, dur, EaseIn));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, DoubleAnim(1, 0.92, dur, EaseIn));
        AnimatePetalColor(currentColor, PressedColor, dur, EaseIn);
    }

    private void ApplyReleaseVisual()
    {
        if (_isCopyConfirmPlaying)
            return;

        var dur = TimeSpan.FromMilliseconds(350);

        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, DoubleAnim(0.92, 1, dur, SoftSpring));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, DoubleAnim(0.92, 1, dur, SoftSpring));
        ScheduleCompletion(dur, () =>
        {
            RestoreBallState();
        });
    }

    private bool CanStartCopyGesture()
    {
        return _currentVisualState is BallVisualState.TextSelected
            or BallVisualState.PreviewReady
            or BallVisualState.LongProcessing;
    }

    // ── Hover ──────────────────────────────────────────────

    private void ApplyHoverOverlay()
    {
        if (_isCopyConfirmPlaying)
            return;

        var c = (BallPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, DoubleAnim(BallIconScale.ScaleX, 1.08, TimeSpan.FromMilliseconds(160), GentleOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, DoubleAnim(BallIconScale.ScaleY, 1.08, TimeSpan.FromMilliseconds(160), GentleOut));
        if (_currentVisualState == BallVisualState.Idle && c != HoverColor && c != PressedColor)
            AnimatePetalColor(c, HoverColor, TimeSpan.FromMilliseconds(140), EaseOut);
    }

    private void RestoreHoverOverlay()
    {
        if (_isCopyConfirmPlaying)
            return;

        var c = (BallPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, DoubleAnim(BallIconScale.ScaleX, 1, TimeSpan.FromMilliseconds(140), GentleOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, DoubleAnim(BallIconScale.ScaleY, 1, TimeSpan.FromMilliseconds(140), GentleOut));
        if (_currentVisualState == BallVisualState.Idle && c == HoverColor)
            AnimatePetalColor(c, IdleColor, TimeSpan.FromMilliseconds(140), EaseOut);
    }

    public void PlayCopyConfirm()
    {
        if (_isFeedbackAnimationPlaying)
            return;

        _copyReturnState = _copyReturnState == BallVisualState.PreviewReady
            ? BallVisualState.PreviewReady
            : BallVisualState.TextSelected;
        _heldSwirlAngle = NormalizeAngle(SwirlRotorRotation.Angle);
        StopAnimations();
        var currentColor = (SwirlPetal1.Fill as SolidColorBrush)?.Color ?? PressedColor;
        _isFeedbackAnimationPlaying = true;
        _isCopyConfirmPlaying = true;
        var returnAt = TimeSpan.FromMilliseconds(420);
        var returnDuration = TimeSpan.FromMilliseconds(260);
        var returnColor = _copyReturnState == BallVisualState.PreviewReady
            ? SuccessColor
            : TextSelectedColor;

        StaticRotor.Opacity = 0;
        SwirlRotor.Opacity = 1;
        SwirlRotorRotation.Angle = _heldSwirlAngle;
        AnimateSwirlCopyConfirmPetals(returnAt, returnDuration);
        AnimateSwirlCopyConfirmColor(currentColor, SuccessColor, returnColor, returnAt, returnDuration);

        var scale = new DoubleAnimationUsingKeyFrames();
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(BallIconScale.ScaleX, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)), EaseIn));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(1.08, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), SoftSpring));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(BallRoot.IsMouseOver ? 1.08 : 1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300)), SmoothInOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, scale);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, scale.Clone());

        ScheduleCompletion(returnAt + returnDuration, () =>
        {
            _currentVisualState = _copyReturnState;
            _isFeedbackAnimationPlaying = false;
            _isCopyConfirmPlaying = false;
            if (BallRoot.IsMouseOver || PopupRoot.IsMouseOver)
                ApplyHoverOverlay();
        });
    }

    private void AnimateSwirlCopyConfirmPetals(TimeSpan returnAt, TimeSpan returnDuration)
    {
        foreach (var (rotation, translate) in new[]
        {
            (SwirlPetal1Rotation, SwirlPetal1Translate),
            (SwirlPetal2Rotation, SwirlPetal2Translate),
            (SwirlPetal3Rotation, SwirlPetal3Translate)
        })
        {
            var x = new DoubleAnimationUsingKeyFrames();
            x.KeyFrames.Add(new SplineDoubleKeyFrame(translate.X, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            x.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), EaseIn));
            x.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(returnAt)));
            x.KeyFrames.Add(new SplineDoubleKeyFrame(-8.96, KeyTime.FromTimeSpan(returnAt + returnDuration), SoftSpring));

            var y = new DoubleAnimationUsingKeyFrames();
            y.KeyFrames.Add(new SplineDoubleKeyFrame(translate.Y, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            y.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), EaseIn));
            y.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(returnAt)));
            y.KeyFrames.Add(new SplineDoubleKeyFrame(-49.19, KeyTime.FromTimeSpan(returnAt + returnDuration), SoftSpring));

            var r = new DoubleAnimationUsingKeyFrames();
            r.KeyFrames.Add(new SplineDoubleKeyFrame(rotation.Angle, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            r.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), EaseIn));
            r.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(returnAt)));
            r.KeyFrames.Add(new SplineDoubleKeyFrame(80, KeyTime.FromTimeSpan(returnAt + returnDuration), SoftSpring));

            TrackedBeginAnimation(translate, TranslateTransform.XProperty, x);
            TrackedBeginAnimation(translate, TranslateTransform.YProperty, y);
            TrackedBeginAnimation(rotation, RotateTransform.AngleProperty, r);
        }
    }

    private void AnimateSwirlCopyConfirmColor(Color from, Color success, Color returnColor,
        TimeSpan returnAt, TimeSpan returnDuration)
    {
        foreach (var petal in new[] { SwirlPetal1, SwirlPetal2, SwirlPetal3 })
        {
            var brush = PrepareAnimatedFill(petal, from);
            var anim = new ColorAnimationUsingKeyFrames();
            anim.KeyFrames.Add(new SplineColorKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            anim.KeyFrames.Add(new SplineColorKeyFrame(success, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80)), EaseOut));
            anim.KeyFrames.Add(new SplineColorKeyFrame(success, KeyTime.FromTimeSpan(returnAt)));
            anim.KeyFrames.Add(new SplineColorKeyFrame(returnColor, KeyTime.FromTimeSpan(returnAt + returnDuration), SmoothInOut));
            TrackedBeginAnimation(brush, SolidColorBrush.ColorProperty, anim);
        }
    }

    private void SetPathFill(Path path, Color color)
    {
        if (path.Fill is SolidColorBrush oldBrush)
            ClearTrackedAnimation(oldBrush, SolidColorBrush.ColorProperty);

        path.Fill = new SolidColorBrush(color);
    }

    private SolidColorBrush PrepareAnimatedFill(Path path, Color color)
    {
        if (path.Fill is SolidColorBrush brush && !brush.IsFrozen)
        {
            ClearTrackedAnimation(brush, SolidColorBrush.ColorProperty);
            brush.Color = color;
            return brush;
        }

        if (path.Fill is SolidColorBrush oldBrush)
            ClearTrackedAnimation(oldBrush, SolidColorBrush.ColorProperty);

        brush = new SolidColorBrush(color);
        path.Fill = brush;
        return brush;
    }

    // ── Error（对齐 error-offset.html）──────────────────────

    private void StartErrorAnimation()
    {
        var currentColor = (BallPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;
        var dur = TimeSpan.FromMilliseconds(240);

        AnimatePetalColor(currentColor, ErrorColor, dur, SmoothInOut);
        AnimateRotorOpacity(1, 0, TimeSpan.FromMilliseconds(120));

        // 第二瓣轻微错位，缩放 0.88
        TrackedBeginAnimation(Petal2Rotation, RotateTransform.AngleProperty, DoubleAnim(Petal2Rotation.Angle, -4, dur, SmoothInOut));
        TrackedBeginAnimation(Petal2Scale, ScaleTransform.ScaleXProperty, DoubleAnim(Petal2Scale.ScaleX, 0.88, dur, SmoothInOut));
        TrackedBeginAnimation(Petal2Scale, ScaleTransform.ScaleYProperty, DoubleAnim(Petal2Scale.ScaleY, 0.88, dur, SmoothInOut));

        // 第三瓣 0.05s 轻微跟随
        var delay = TimeSpan.FromMilliseconds(50);
        var anim3 = DoubleAnim(Petal3Rotation.Angle, 2, dur - delay, SmoothInOut);
        anim3.BeginTime = delay;
        TrackedBeginAnimation(Petal3Rotation, RotateTransform.AngleProperty, anim3);
    }

    // ── PreviewReady：保持漩涡态，原地暂停 + 完成脉冲 ─────

    private void StartPreviewReadyAnimation()
    {
        var currentColor = (SwirlPetal1.Fill as SolidColorBrush)?.Color ?? TextSelectedColor;
        var dur = TimeSpan.FromMilliseconds(260);

        SwirlRotorRotation.Angle = _heldSwirlAngle;
        AnimateRotorOpacity(0, 1, TimeSpan.FromMilliseconds(160));
        AnimateSwirlPetalsTo(-8.96, -49.19, 80, TimeSpan.FromMilliseconds(180), SmoothInOut);
        AnimateSwirlColor(currentColor, SuccessColor, TimeSpan.FromMilliseconds(180), EaseOut);

        var scale = new DoubleAnimationUsingKeyFrames();
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(BallIconScale.ScaleX, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(1.1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), EaseOut));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(dur), SmoothInOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, scale);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, scale.Clone());
    }

    private BallVisualState GetHintState(BallHintKind hintKind)
    {
        if (hintKind is BallHintKind.Translating or BallHintKind.Diagnosing)
        {
            return string.IsNullOrWhiteSpace(_cachedOriginalText)
                ? BallVisualState.Idle
                : BallVisualState.LongProcessing;
        }

        if (hintKind == BallHintKind.NoText)
            return BallVisualState.Idle;

        return BallVisualState.Error;
    }

    private string L(string key) => _localization.Get(key);

    private void HoverArea_MouseEnter(object sender, MouseEventArgs e)
    {
        _hideTimer.Stop();
        ApplyHoverOverlay();
        if (ReferenceEquals(sender, BallRoot))
        {
            var request = _hoverTranslationSession.Begin();
            TranslationRequested?.Invoke(this, request);
        }
    }

    private void HoverArea_MouseLeave(object sender, MouseEventArgs e)
    {
        _ = Dispatcher.BeginInvoke(CancelHoverTranslationIfPointerOutside);

        if (_isContextMenuOpen)
            return;
        _hideTimer.Stop();
        _hideTimer.Start();
        RestoreHoverOverlay();
    }

    private void CancelHoverTranslationIfPointerOutside()
    {
        if (!BallRoot.IsMouseOver && !PopupRoot.IsMouseOver)
            _hoverTranslationSession.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        _hoverTranslationSession.Dispose();
        base.OnClosed(e);
    }

    private void Ball_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_isFeedbackAnimationPlaying)
            return;

        _leftButtonDownPoint = e.GetPosition(this);
        _hasEnteredDragMode = false;
        _isLongPressActive = false;
        BallShape.CaptureMouse();
        if (CanStartCopyGesture())
        {
            _copyReturnState = _currentVisualState == BallVisualState.PreviewReady
                ? BallVisualState.PreviewReady
                : BallVisualState.TextSelected;
            _heldSwirlAngle = NormalizeAngle(SwirlRotorRotation.Angle);
            _isCopyGesturePending = true;
            StartHoldTimer();
        }
        else
        {
            _isCopyGesturePending = false;
            CancelHoldTimer();
            ApplyPressedVisual();
        }
    }

    private void Ball_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _hasEnteredDragMode)
            return;

        var currentPoint = e.GetPosition(this);
        if (Math.Abs(currentPoint.X - _leftButtonDownPoint.X) > DragThreshold ||
            Math.Abs(currentPoint.Y - _leftButtonDownPoint.Y) > DragThreshold)
        {
            _hasEnteredDragMode = true;
            _isCopyGesturePending = false;
            _isLongPressActive = false;
            CancelHoldTimer();
            BallShape.ReleaseMouseCapture();
            RestoreBallState();
            DragMove();
        }
    }

    private void Ball_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        BallShape.ReleaseMouseCapture();
        CancelHoldTimer();

        if (_isFeedbackAnimationPlaying || _hasEnteredDragMode)
            return;

        if (_isLongPressActive)
        {
            ReleaseLongPressVisual();
            return;
        }

        if (_isCopyGesturePending)
        {
            _isCopyGesturePending = false;
        }
        else
        {
            ApplyReleaseVisual();
        }
        CopyRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Ball_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ContextMenuRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OpenInGuiButton_Click(object sender, RoutedEventArgs e)
    {
        if (_translationPanelContent is not null)
            OpenInGuiRequested?.Invoke(this, _translationPanelContent);
        HidePopup();
    }

    private void ComparisonButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorLogger.Trace("BallWindow.ComparisonButton_Click");
        _toastTimer.Stop();
        HidePopup();
        ComparisonRequested?.Invoke(this, EventArgs.Empty);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private const int GWL_EXSTYLE = -20;

    private enum BallVisualState
    {
        Unset,
        Idle,
        TextSelected,
        TextUncertain,
        LongProcessing,
        PreviewReady,
        Error
    }
}
