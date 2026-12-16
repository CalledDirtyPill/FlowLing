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

public enum BallEntrance
{
    /// <summary>Fades in: after sign-in, or when a full-screen app is left.</summary>
    Fade,
    /// <summary>Shows where the ball is: the user opened FlowLing or turned translation mode on.</summary>
    Greet
}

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
    private readonly List<TrackedAnimation> _activeAnimations = new();
    private int _animationGeneration;
    private int _pendingAnimationCount;
    private Action? _onAnimationsSettled;
    private System.Windows.Threading.DispatcherTimer? _holdTimer;
    private BallVisualState _copyReturnState = BallVisualState.TextSelected;
    private BallVisualState _contextMenuReturnState = BallVisualState.Idle;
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
    // The palette follows the mode (translate / explain); see BallPalette.
    private BallPalette _palette = BallPalette.Translate;
    private Color IdleColor => _palette.Idle;
    private Color HoverColor => _palette.Hover;
    private Color PressedColor => _palette.Pressed;
    private Color TextSelectedColor => _palette.TextSelected;
    private Color LongProcessingColor => _palette.LongProcessing;
    private Color SuccessColor => _palette.Success;
    private Color ErrorColor => _palette.Error;

    // ── 缓动曲线 §6.1 ─────────────────────────────────────
    private static readonly KeySpline EaseOut = new(0.22, 1, 0.36, 1);
    private static readonly KeySpline EaseIn = new(0.4, 0, 1, 1);
    private static readonly KeySpline SoftSpring = new(0.2, 1.25, 0.32, 1);
    private static readonly KeySpline SmoothInOut = new(0.65, 0, 0.35, 1);
    // Like EaseOut but with a finite starting slope, so a late first frame cannot pop the hover scale.
    private static readonly KeySpline GentleOut = new(0.3, 0.3, 0.2, 1);

    public event EventHandler<HoverTranslationRequestEventArgs>? TranslationRequested;
    public event EventHandler<TranslationPanelContent>? OpenInGuiRequested;
    public event EventHandler? CopyRequested;
    public event EventHandler? ReTranslationRequested;
    /// <summary>The right-click menu's explain switch changed; the argument is the new state.</summary>
    public event EventHandler<bool>? ExplainModeToggled;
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
        _popupMinWidth = PopupRoot.MinWidth;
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

        _toastTimer = new System.Windows.Threading.DispatcherTimer();
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            if (_isTipOpen || _currentHintKind == BallHintKind.NoText)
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
    /// <summary>The open panel is only a tip: clicks elsewhere leave it, selecting text closes it.</summary>
    private bool _isTipOpen;

    private void EnsurePanelHost()
    {
        if (IsVisible && !TranslationPopup.IsOpen)
            TranslationPopup.IsOpen = true;
    }

    /// <summary>The panel shows text that is, or was, streamed in: it keeps its width and scroll position.</summary>
    private bool _isStreamingPanel;
    private readonly double _popupMinWidth;

    private void ShowPanel(bool keepStreamLayout = false)
    {
        PopupResultText.Opacity = 1;
        if (!keepStreamLayout)
        {
            PopupRoot.MinWidth = _popupMinWidth;
            PopupScroll.ScrollToTop();
        }
        _isStreamingPanel = false;
        _isPanelVisible = true;
        _isTipOpen = false;
        EnsurePanelHost();
        RepositionPanel();
        BringToTopmostFront();
        PopupRoot.IsHitTestVisible = true;
        PopupRoot.BeginAnimation(OpacityProperty,
            DoubleAnim(PopupRoot.Opacity, 1, TimeSpan.FromMilliseconds(120), EaseOut));
    }

    private void HidePanel()
    {
        _isPanelVisible = false;
        _isTipOpen = false;
        PopupRoot.IsHitTestVisible = false;
        PopupRoot.BeginAnimation(OpacityProperty,
            DoubleAnim(PopupRoot.Opacity, 0, TimeSpan.FromMilliseconds(100), EaseIn));
    }

    /// <summary>
    /// A popup is placed at the top of the topmost band only when it opens. Since the popup is kept open,
    /// any topmost window activated later (another always-on-top tool, the taskbar, a full-screen player)
    /// stayed above it and the translation appeared behind other windows. Re-assert the z-order on every
    /// show: ball first, then the popup above it. SetWindowPos with NOMOVE|NOSIZE|NOACTIVATE only touches
    /// the z-order, so it costs none of the window recreation the kept-open popup avoids.
    /// </summary>
    private void BringToTopmostFront()
    {
        RaiseTopmost(new WindowInteropHelper(this).Handle);
        if (PresentationSource.FromVisual(PopupRoot) is HwndSource popupSource)
            RaiseTopmost(popupSource.Handle);
    }

    private static void RaiseTopmost(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return;
        var HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010, SWP_NOOWNERZORDER = 0x0200;
        SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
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
    /// True when the text was captured without a selection gesture: nothing will report the end of that
    /// selection, so the text is dropped by <see cref="RestoreBallState"/> once the popup closes.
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

    /// <summary>The user selected text; its content is not known yet. Stays until the selection is cleared.</summary>
    public void BeginSelection()
    {
        _hasSelection = true;
        _cachedOriginalText = "";
        _cachedTextIsTransient = false;
        _translationPanelContent = null;
        _hasTranslationResult = false;
        if (_isTipOpen)
            HidePopup();
        if (!_isPanelVisible)
            SetBallState(BallVisualState.TextSelected);
    }

    /// <summary>The selection is gone while its popup is open: keep the popup, rest as idle once it closes.</summary>
    public void EndSelectionWhenPopupCloses()
    {
        _hasSelection = false;
        _cachedTextIsTransient = true;
    }

    /// <summary>The ball shows that text is selected.</summary>
    public bool IsSelectionShown => _hasSelection || !string.IsNullOrWhiteSpace(_cachedOriginalText);

    public bool IsPopupOpen => _isPanelVisible && !_isTipOpen;

    public void ClearSelection()
    {
        _hasSelection = false;
        _cachedOriginalText = "";
        _hasTranslationResult = false;
        _translationPanelContent = null;
        if (!_isTipOpen)
        {
            _toastTimer.Stop();
            HidePanel();
        }
        UpdateOutsideClickMonitor();
        SetBallState(BallVisualState.Idle);
    }

    public void ShowResult(TranslationPresentationDecision presentation)
    {
        _toastTimer.Stop();
        SetBallState(BallVisualState.PreviewReady);
        _hasTranslationResult = true;
        _translationPanelContent = presentation.Content;
        PopupTitleText.Text = presentation.Title ?? L("Ball.Popup.Title");
        // Notice: the quick result was shown although it failed the translation checks (see TranslationOutcome).
        SetPopupMeta(string.Join(" · ", new[]
        {
            presentation.Notice
        }.Where(part => !string.IsNullOrWhiteSpace(part))));
        PopupResultText.Text = presentation.PopupText;
        SetPopupActionsVisible(true);
        if (presentation.IsExplanation)
        {
            // Comparison and the main panel are translation tools; an explanation is only copied.
            ComparisonButton.Visibility = Visibility.Collapsed;
            OpenInGuiButton.Visibility = Visibility.Collapsed;
        }
        ShowPanel(keepStreamLayout: _isStreamingPanel);
        UpdateOutsideClickMonitor();
    }

    /// <summary>
    /// Shows a translation or explanation while it streams in. The ball keeps its processing spin until
    /// <see cref="ShowResult"/> marks the answer complete.
    /// </summary>
    public void ShowStreamingResult(string title, string text)
    {
        _toastTimer.Stop();
        PopupTitleText.Text = title;
        SetPopupMeta("");
        PopupResultText.Text = text;
        SetPopupActionsVisible(false);
        ShowPanel(keepStreamLayout: _isStreamingPanel);
        _isStreamingPanel = true;
        // Full width from the first words, so that the popup only grows downwards.
        PopupRoot.MinWidth = PopupRoot.MaxWidth;
        UpdateOutsideClickMonitor();
    }

    /// <summary>The streamed text failed the checks and is being translated again; it stays readable meanwhile.</summary>
    public void DimStreamingResult()
    {
        if (_isStreamingPanel)
            PopupResultText.Opacity = 0.45;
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
        PopupTitleText.Text = L("Ball.Popup.Title");
        SetPopupMeta("");
        PopupResultText.Text = message;
        SetPopupActionsVisible(false);
        ShowPanel();
        UpdateOutsideClickMonitor();
    }

    /// <summary>A sentence about the ball itself; goes away after a while, or when the user tries it.</summary>
    public void ShowTip(string message)
    {
        PopupTitleText.Text = "FlowLing";
        SetPopupMeta("");
        PopupResultText.Text = message;
        SetPopupActionsVisible(false);
        ShowPanel();
        _isTipOpen = true;
        StartToastTimer(TimeSpan.FromSeconds(12));
        UpdateOutsideClickMonitor();
    }

    private void StartToastTimer(TimeSpan duration)
    {
        _toastTimer.Stop();
        _toastTimer.Interval = duration;
        _toastTimer.Start();
    }

    private void ShowNoTextToast(string message)
    {
        SetBallState(BallVisualState.Idle);
        _hasTranslationResult = false;
        PopupTitleText.Text = L("Ball.Popup.Title");
        SetPopupMeta("");
        PopupResultText.Text = message;
        SetPopupActionsVisible(false);
        ShowPanel();
        StartToastTimer(TimeSpan.FromMilliseconds(1500));
        UpdateOutsideClickMonitor();
    }

    public void ShowBallContextMenu(string toggleHotkey, bool diagnosticsEnabled = false, bool explainMode = false)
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
            Header = L(explainMode ? "Ball.Menu.CopyExplanation" : "Ball.Menu.CopyQuickTranslation"),
            IsEnabled = _hasTranslationResult
        };
        copyItem.Click += (_, _) => CopyRequested?.Invoke(this, EventArgs.Empty);

        var retryItem = new MenuItem
        {
            Header = L(explainMode ? "Ball.Menu.RetryExplanation" : "Ball.Menu.RetryQuickTranslation")
        };
        retryItem.Click += (_, _) => ReTranslationRequested?.Invoke(this, EventArgs.Empty);

        var clearCacheItem = new MenuItem
        {
            Header = L("Ball.Menu.ClearCache")
        };
        clearCacheItem.Click += (_, _) => TranslationCacheClearRequested?.Invoke(this, EventArgs.Empty);

        var explainItem = new MenuItem
        {
            Header = L("Ball.Menu.ExplainMode"),
            IsCheckable = true,
            IsChecked = explainMode
        };
        explainItem.Click += (_, _) => ExplainModeToggled?.Invoke(this, explainItem.IsChecked);

        var closeItem = new MenuItem
        {
            Header = L("Ball.Menu.CloseBall"),
            InputGestureText = toggleHotkey
        };
        closeItem.Click += (_, _) => CloseTranslationModeRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(openPanelItem);
        menu.Items.Add(copyItem);
        menu.Items.Add(retryItem);
        menu.Items.Add(CreateMenuSeparator());
        menu.Items.Add(explainItem);
        menu.Items.Add(clearCacheItem);
        menu.Items.Add(CreateMenuSeparator());
        if (diagnosticsEnabled)
        {
            var diagnosticsItem = new MenuItem
            {
                Header = L("Ball.Menu.Diagnostics")
            };
            diagnosticsItem.Click += (_, _) => DiagnosticsRequested?.Invoke(this, EventArgs.Empty);
            menu.Items.Add(diagnosticsItem);
            menu.Items.Add(CreateMenuSeparator());
        }
        menu.Items.Add(closeItem);
        menu.PlacementTarget = BallShape;
        menu.StaysOpen = false;
        ContextMenu = menu;
        menu.IsOpen = true;
        UpdateOutsideClickMonitor();
    }

    private ContextMenu CreateContextMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("BallContextMenu") };
        menu.Resources[typeof(MenuItem)] = FindResource("BallMenuItem");
        return menu;
    }

    private Separator CreateMenuSeparator() => new() { Style = (Style)FindResource("BallMenuSeparator") };

    public void HidePopup()
    {
        _toastTimer.Stop();
        HidePanel();
        UpdateOutsideClickMonitor();
        RestoreBallState();
    }

    public void SetMode(bool isActive, BallEntrance entrance = BallEntrance.Fade)
    {
        var isAppearing = isActive && (!IsVisible || _isAwaitingEntrance);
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
        SetBallState(isActive && IsSelectionShown ? BallVisualState.TextSelected : BallVisualState.Idle);
        if (isAppearing)
            PlayEntrance(entrance);
        else if (!isActive)
            _ripple?.Close();
    }

    // ── 位置 ─────────────────────────────────────────────────

    private BallPositionStore? _positionStore;

    /// <summary>
    /// Puts the ball where the user left it, now and whenever the screens change. Only dragging saves a
    /// position, so a ball that had to move off a disconnected screen returns when that screen does.
    /// </summary>
    public void RestorePosition(BallPositionStore store)
    {
        if (_positionStore is null)
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _positionStore = store;
        PlaceBall();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(PlaceBall);

    private void PlaceBall()
    {
        var saved = _positionStore?.Load();
        var screens = System.Windows.Forms.Screen.AllScreens
            .Select(screen => new BallScreen(ToRect(screen.Bounds), ToRect(screen.WorkingArea), screen.Primary))
            .ToList();
        if (screens.Count == 0)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        // Twice: moving to a screen with another scale changes the window's size in pixels.
        for (var pass = 0; pass < 2; pass++)
        {
            if (!GetWindowRect(hwnd, out var rect))
                return;
            var position = BallPlacement.Resolve(saved, screens, new Size(rect.Right - rect.Left, rect.Bottom - rect.Top));
            const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
            SetWindowPos(hwnd, IntPtr.Zero, (int)Math.Round(position.X), (int)Math.Round(position.Y), 0, 0,
                SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
    }

    private void SavePosition()
    {
        if (GetWindowRect(new WindowInteropHelper(this).Handle, out var rect))
            _positionStore?.Save(new Point((rect.Left + rect.Right) / 2.0, (rect.Top + rect.Bottom) / 2.0));
    }

    private static Rect ToRect(System.Drawing.Rectangle r) => new(r.X, r.Y, r.Width, r.Height);

    // ── 出场 ─────────────────────────────────────────────────

    private bool _isAwaitingEntrance;
    private BallRipple? _ripple;

    /// <summary>Keeps the icon transparent while the app starts, so the entrance is the first thing seen.</summary>
    public void HideUntilEntrance()
    {
        _isAwaitingEntrance = true;
        BallIcon.Opacity = 0;
    }

    /// <summary>
    /// Greet shows once where the ball is: it grows in with a third of a turn (the logo looks the same after
    /// it) while two faint rings spread. Nothing keeps moving afterwards, so it cannot be mistaken for the
    /// selected state. Without Windows' animation effects the ball is simply there.
    /// </summary>
    private void PlayEntrance(BallEntrance entrance)
    {
        _isAwaitingEntrance = false;
        BallIcon.Opacity = 1;
        if (!Motion.IsEnabled)
            return;

        // Not tracked: a state change in the middle must not freeze the icon half transparent.
        BallIcon.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
        {
            FillBehavior = FillBehavior.Stop
        });
        if (entrance != BallEntrance.Greet)
            return;

        // Creating windows blocks the UI thread; do it before the first frame.
        EnsurePanelHost();
        _ripple?.Close();
        var ripple = BallRipple.Play(new Point(Left + ActualWidth / 2, Top + ActualHeight / 2), CurrentColor());
        ripple.Closed += (_, _) =>
        {
            if (ReferenceEquals(_ripple, ripple))
                _ripple = null;
        };
        _ripple = ripple;
        BringToTopmostFront();

        var scale = new DoubleAnimationUsingKeyFrames();
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(0.3, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(1.16, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360)), EaseOut));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(680)), SmoothInOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, scale);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, scale.Clone());
        var angle = SwirlRotorRotation.Angle;
        TrackedBeginAnimation(SwirlRotorRotation, RotateTransform.AngleProperty,
            DoubleAnim(angle, angle + 120, TimeSpan.FromMilliseconds(680), SmoothInOut));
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
        ApplyBallState(state, previousState);
        if (state == BallVisualState.LongProcessing || IsPointerOverBall)
            ApplyHoverOverlay();
    }

    private static bool IsSwirlContext(BallVisualState state)
    {
        return state is BallVisualState.TextSelected
            or BallVisualState.LongProcessing
            or BallVisualState.PreviewReady;
    }

    private bool IsPointerOverBall => BallRoot.IsMouseOver || PopupRoot.IsMouseOver;

    private bool _cachedTextIsTransient;
    private bool _hasSelection;

    private void RestoreBallState()
    {
        if (_cachedTextIsTransient && !_isPanelVisible)
        {
            _cachedOriginalText = "";
            _cachedTextIsTransient = false;
        }

        SetBallState(IsSelectionShown ? BallVisualState.TextSelected : BallVisualState.Idle);
    }

    private void ApplyBallState(BallVisualState state, BallVisualState previousState)
    {
        switch (state)
        {
            case BallVisualState.Idle:
                AnimateColor(CurrentColor(), IdleColor, ColorDuration, SmoothInOut);
                break;
            case BallVisualState.TextSelected:
                StartTextSelectedAnimation();
                break;
            case BallVisualState.LongProcessing:
                StartLongProcessingAnimation();
                break;
            case BallVisualState.PreviewReady:
                StartPreviewReadyAnimation(wasSpinning: previousState == BallVisualState.LongProcessing);
                break;
            case BallVisualState.Error:
                StartErrorAnimation();
                break;
        }
    }

    // ── 时长、姿态与缓动 ─────────────────────────────────────

    private static readonly TimeSpan NeutralDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ColorDuration = TimeSpan.FromMilliseconds(180);
    private static readonly TimeSpan LongProcessingSpinPeriod = TimeSpan.FromSeconds(2.8);
    private const double HoverScale = 1.08;

    /// <summary>TextSelectedSwirl pose of every petal (from the HTML preview morph).</summary>
    private const double SwirlPoseX = -8.96;
    private const double SwirlPoseY = -49.19;
    private const double SwirlPoseAngle = 80;

    private (RotateTransform rotation, TranslateTransform translate, ScaleTransform scale)[] SwirlPetalTransforms =>
    [
        (SwirlPetal1Rotation, SwirlPetal1Translate, SwirlPetal1Scale),
        (SwirlPetal2Rotation, SwirlPetal2Translate, SwirlPetal2Scale),
        (SwirlPetal3Rotation, SwirlPetal3Translate, SwirlPetal3Scale)
    ];

    /// <summary>
    /// Moves every transform from wherever the previous state left it back to the neutral pose, starting
    /// from the current on-screen values so a state change never produces a single-frame jump. The next
    /// state's animations override what they own.
    /// </summary>
    private void TransitionToNeutral(BallVisualState previousState)
    {
        var d = NeutralDuration;
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, 1, d, EaseOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, 1, d, EaseOut);
        SettleRotation(SwirlRotorRotation, forward: true, inMotion: previousState == BallVisualState.LongProcessing);

        foreach (var (rotation, translate, scale) in SwirlPetalTransforms)
        {
            AnimateDoubleTo(rotation, RotateTransform.AngleProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(translate, TranslateTransform.XProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(translate, TranslateTransform.YProperty, 0, d, SmoothInOut);
            AnimateDoubleTo(scale, ScaleTransform.ScaleXProperty, 1, d, SmoothInOut);
            AnimateDoubleTo(scale, ScaleTransform.ScaleYProperty, 1, d, SmoothInOut);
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

    /// <summary>
    /// Stops a spin where it is, without snapping to a symmetric pose: GentleOut starts with slope 1, so a
    /// glide of speed × duration continues at the current speed and eases to rest. Used where the design
    /// pauses the swirl in place (preview ready, copy confirm) instead of letting it settle.
    /// </summary>
    private void DecelerateRotation(RotateTransform rotation, double degreesPerSecond)
    {
        var duration = TimeSpan.FromMilliseconds(320);
        var current = rotation.Angle;
        TrackedBeginAnimation(rotation, RotateTransform.AngleProperty,
            DoubleAnim(current, current + degreesPerSecond * duration.TotalSeconds, duration, GentleOut));
    }

    private static double LongProcessingSpinSpeed => 360 / LongProcessingSpinPeriod.TotalSeconds;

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

    private Color CurrentColor() => (SwirlPetal1.Fill as SolidColorBrush)?.Color ?? IdleColor;

    // ── 动画生命周期 ─────────────────────────────────────────

    private void StartSwirlToIdleAnimation(bool swirlSpinning)
    {
        var dur = TimeSpan.FromMilliseconds(220);
        var hovered = IsPointerOverBall;

        // Everything starts from the current on-screen values: this exit can interrupt a fade-in that is
        // still running. It ends directly in the hover pose when the pointer is on the ball, so nothing has
        // to be corrected after it finishes.
        AnimateColor(CurrentColor(), hovered ? HoverColor : IdleColor, ColorDuration, SmoothInOut);
        AnimateSwirlPetalsTo(0, 0, 0, dur, SmoothInOut);
        SettleRotation(SwirlRotorRotation, forward: true, inMotion: swirlSpinning);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, hovered ? HoverScale : 1, ColorDuration, EaseOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, hovered ? HoverScale : 1, ColorDuration, EaseOut);
    }

    private void StopAnimations()
    {
        // Invalidates completion callbacks of the animations being stopped.
        _animationGeneration++;
        _onAnimationsSettled = null;
        _pendingAnimationCount = 0;

        foreach (var tracked in _activeAnimations)
        {
            var currentValue = tracked.Target.GetValue(tracked.Property);
            BeginAnimation(tracked.Target, tracked.Property, null);
            tracked.Target.SetValue(tracked.Property, currentValue);
        }
        _activeAnimations.Clear();
    }

    private void UpdateOutsideClickMonitor()
    {
        if (IsPopupOpen || _isContextMenuOpen)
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

    // ── 模式配色 ─────────────────────────────────────────────

    /// <summary>
    /// Switches the petal palette between translate and explain mode. With <paramref name="animate"/> the
    /// ball confirms the switch once: a third of a turn (the three-petal logo looks the same after it), a
    /// small squeeze and a colour fade, about 0.4 s. Nothing keeps moving afterwards; the mode is shown by
    /// colour alone, so state animations keep their meaning.
    /// </summary>
    public void SetExplainMode(bool enabled, bool animate)
    {
        var palette = enabled ? BallPalette.Explain : BallPalette.Translate;
        if (ReferenceEquals(palette, _palette))
            return;

        _palette = palette;
        // Copy confirm owns the petals until it ends; its return colour was picked from the old palette,
        // and the next state change brings the new one.
        if (_isCopyConfirmPlaying)
            return;

        var target = ColorForCurrentState();
        if (!animate)
        {
            foreach (var petal in new[] { SwirlPetal1, SwirlPetal2, SwirlPetal3 })
                PrepareAnimatedFill(petal, target);
            return;
        }

        var duration = TimeSpan.FromMilliseconds(420);
        AnimateColor(CurrentColor(), target, TimeSpan.FromMilliseconds(380), SmoothInOut);
        if (_currentVisualState != BallVisualState.LongProcessing)
        {
            var angle = SwirlRotorRotation.Angle;
            TrackedBeginAnimation(SwirlRotorRotation, RotateTransform.AngleProperty,
                DoubleAnim(angle, angle + 120, duration, SmoothInOut));
        }

        var rest = IsPointerOverBall ? HoverScale : 1;
        var squeeze = new DoubleAnimationUsingKeyFrames();
        squeeze.KeyFrames.Add(new SplineDoubleKeyFrame(BallIconScale.ScaleX, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        squeeze.KeyFrames.Add(new SplineDoubleKeyFrame(0.86, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)), EaseIn));
        squeeze.KeyFrames.Add(new SplineDoubleKeyFrame(rest, KeyTime.FromTimeSpan(duration), SoftSpring));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, squeeze);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, squeeze.Clone());
    }

    private Color ColorForCurrentState() => _currentVisualState switch
    {
        BallVisualState.TextSelected => TextSelectedColor,
        BallVisualState.LongProcessing => LongProcessingColor,
        BallVisualState.PreviewReady => SuccessColor,
        BallVisualState.Error => ErrorColor,
        _ => IsPointerOverBall ? HoverColor : IdleColor
    };

    // ── 动画追踪 ─────────────────────────────────────────────

    private sealed class TrackedAnimation(DependencyObject target, DependencyProperty property)
    {
        public DependencyObject Target { get; } = target;
        public DependencyProperty Property { get; } = property;
        public bool Pending { get; set; }
    }

    private void TrackedBeginAnimation(DependencyObject target,
        DependencyProperty property, AnimationTimeline animation)
    {
        ReleaseTracked(target, property);

        var tracked = new TrackedAnimation(target, property);
        if (animation.RepeatBehavior != RepeatBehavior.Forever)
        {
            tracked.Pending = true;
            _pendingAnimationCount++;
            var generation = _animationGeneration;
            animation.Completed += (_, _) =>
            {
                if (generation != _animationGeneration || !tracked.Pending)
                    return;
                tracked.Pending = false;
                _pendingAnimationCount--;
                NotifyIfAnimationsSettled();
            };
        }

        BeginAnimation(target, property, animation);
        _activeAnimations.Add(tracked);
    }

    private void ClearTrackedAnimation(DependencyObject target, DependencyProperty property)
    {
        if (ReleaseTracked(target, property))
        {
            BeginAnimation(target, property, null);
            NotifyIfAnimationsSettled();
        }
    }

    /// <summary>Forgets the tracked animation of a property; a replaced animation never raises Completed.</summary>
    private bool ReleaseTracked(DependencyObject target, DependencyProperty property)
    {
        var released = false;
        for (var i = _activeAnimations.Count - 1; i >= 0; i--)
        {
            var tracked = _activeAnimations[i];
            if (tracked.Target != target || tracked.Property != property)
                continue;
            if (tracked.Pending)
            {
                tracked.Pending = false;
                _pendingAnimationCount--;
            }
            _activeAnimations.RemoveAt(i);
            released = true;
        }
        return released;
    }

    /// <summary>
    /// Runs <paramref name="callback"/> once every finite animation started since the last state change has
    /// finished. Driven by the animation clocks themselves, unlike the DispatcherTimers this replaced, which
    /// guessed the end time and could fire a frame early or late. A state change cancels the callback.
    /// </summary>
    private void OnAnimationsSettled(Action callback)
    {
        _onAnimationsSettled = callback;
        if (_pendingAnimationCount == 0)
        {
            var generation = _animationGeneration;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (generation == _animationGeneration)
                    NotifyIfAnimationsSettled();
            });
        }
    }

    private void NotifyIfAnimationsSettled()
    {
        if (_pendingAnimationCount > 0 || _onAnimationsSettled is not { } callback)
            return;
        _onAnimationsSettled = null;
        callback();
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
        var pressDuration = TimeSpan.FromMilliseconds(120);
        AnimateColor(CurrentColor(), PressedColor, pressDuration, EaseIn);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, 0.94, pressDuration, EaseIn);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, 0.94, pressDuration, EaseIn);
    }

    private void ReleaseLongPressVisual()
    {
        _isLongPressActive = false;
        var targetColor = _copyReturnState == BallVisualState.PreviewReady ? SuccessColor : TextSelectedColor;
        var restScale = BallRoot.IsMouseOver ? HoverScale : 1;
        AnimateColor(CurrentColor(), targetColor, TimeSpan.FromMilliseconds(160), EaseOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, restScale, TimeSpan.FromMilliseconds(180), SoftSpring);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, restScale, TimeSpan.FromMilliseconds(180), SoftSpring);
    }

    // ── 颜色 ─────────────────────────────────────────────────

    private void AnimateColor(Color from, Color to, TimeSpan duration, KeySpline easing)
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

    private void AnimateSwirlPetalsTo(double translateX, double translateY, double angle,
        TimeSpan duration, KeySpline easing)
    {
        foreach (var (rotation, translate, _) in SwirlPetalTransforms)
        {
            AnimateDoubleTo(translate, TranslateTransform.XProperty, translateX, duration, easing);
            AnimateDoubleTo(translate, TranslateTransform.YProperty, translateY, duration, easing);
            AnimateDoubleTo(rotation, RotateTransform.AngleProperty, angle, duration, easing);
        }
    }

    private void AnimateSwirlPetalsToSwirlPose(TimeSpan duration, KeySpline easing) =>
        AnimateSwirlPetalsTo(SwirlPoseX, SwirlPoseY, SwirlPoseAngle, duration, easing);

    // ── TextSelected / TextSelectedSwirl ──

    private void StartTextSelectedAnimation()
    {
        AnimateColor(CurrentColor(), TextSelectedColor, ColorDuration, SmoothInOut);
        AnimateSwirlPetalsToSwirlPose(TimeSpan.FromMilliseconds(260), SmoothInOut);
    }

    // ── LongProcessing：TextSelectedSwirl + HoverOverlay + 2x spin ─────

    private void StartLongProcessingAnimation()
    {
        AnimateColor(CurrentColor(), LongProcessingColor, ColorDuration, SmoothInOut);
        AnimateSwirlPetalsToSwirlPose(TimeSpan.FromMilliseconds(220), SmoothInOut);
        ApplyHoverOverlay();
        var currentAngle = NormalizeAngle(SwirlRotorRotation.Angle);
        var spin = new DoubleAnimation(currentAngle, currentAngle + 360, LongProcessingSpinPeriod)
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        TrackedBeginAnimation(SwirlRotorRotation, RotateTransform.AngleProperty, spin);
    }

    // ── Pressed（对齐 pressed-compress&copied-rebound.html Demo 5）──

    private void ApplyPressedVisual()
    {
        var dur = TimeSpan.FromMilliseconds(100);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, 0.92, dur, EaseIn);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, 0.92, dur, EaseIn);
        AnimateColor(CurrentColor(), PressedColor, dur, EaseIn);
    }

    private void ApplyReleaseVisual()
    {
        if (_isCopyConfirmPlaying)
            return;

        var dur = TimeSpan.FromMilliseconds(350);
        var restScale = BallRoot.IsMouseOver ? HoverScale : 1;
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, restScale, dur, SoftSpring);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, restScale, dur, SoftSpring);
        // The press darkened the petals; when the state does not change, RestoreBallState below leaves the
        // colour alone, so release it here (it used to stay at the pressed colour after a click on Idle).
        if (_currentVisualState == BallVisualState.Idle)
            AnimateColor(CurrentColor(), IsPointerOverBall ? HoverColor : IdleColor, TimeSpan.FromMilliseconds(160), EaseOut);
        OnAnimationsSettled(RestoreBallState);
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

        var c = CurrentColor();
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, HoverScale, TimeSpan.FromMilliseconds(160), GentleOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, HoverScale, TimeSpan.FromMilliseconds(160), GentleOut);
        if (_currentVisualState == BallVisualState.Idle && c != HoverColor && c != PressedColor)
            AnimateColor(c, HoverColor, TimeSpan.FromMilliseconds(140), EaseOut);
    }

    private void RestoreHoverOverlay()
    {
        if (_isCopyConfirmPlaying)
            return;

        var c = CurrentColor();
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleXProperty, 1, TimeSpan.FromMilliseconds(140), GentleOut);
        AnimateDoubleTo(BallIconScale, ScaleTransform.ScaleYProperty, 1, TimeSpan.FromMilliseconds(140), GentleOut);
        if (_currentVisualState == BallVisualState.Idle && c == HoverColor)
            AnimateColor(c, IdleColor, TimeSpan.FromMilliseconds(140), EaseOut);
    }

    public void PlayCopyConfirm()
    {
        if (_isFeedbackAnimationPlaying)
            return;

        var wasSpinning = _currentVisualState == BallVisualState.LongProcessing;
        _copyReturnState = _copyReturnState == BallVisualState.PreviewReady
            ? BallVisualState.PreviewReady
            : BallVisualState.TextSelected;
        StopAnimations();
        var currentColor = CurrentColor();
        _isFeedbackAnimationPlaying = true;
        _isCopyConfirmPlaying = true;
        var returnAt = TimeSpan.FromMilliseconds(420);
        var returnDuration = TimeSpan.FromMilliseconds(260);
        var returnColor = _copyReturnState == BallVisualState.PreviewReady
            ? SuccessColor
            : TextSelectedColor;

        if (wasSpinning)
            DecelerateRotation(SwirlRotorRotation, LongProcessingSpinSpeed);
        AnimateSwirlCopyConfirmPetals(returnAt, returnDuration);
        AnimateSwirlCopyConfirmColor(currentColor, SuccessColor, returnColor, returnAt, returnDuration);

        var scale = new DoubleAnimationUsingKeyFrames();
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(BallIconScale.ScaleX, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)), EaseIn));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(HoverScale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), SoftSpring));
        scale.KeyFrames.Add(new SplineDoubleKeyFrame(BallRoot.IsMouseOver ? HoverScale : 1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300)), SmoothInOut));
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleXProperty, scale);
        TrackedBeginAnimation(BallIconScale, ScaleTransform.ScaleYProperty, scale.Clone());

        OnAnimationsSettled(() =>
        {
            _currentVisualState = _copyReturnState;
            _isFeedbackAnimationPlaying = false;
            _isCopyConfirmPlaying = false;
            if (IsPointerOverBall)
                ApplyHoverOverlay();
        });
    }

    private void AnimateSwirlCopyConfirmPetals(TimeSpan returnAt, TimeSpan returnDuration)
    {
        foreach (var (rotation, translate, _) in SwirlPetalTransforms)
        {
            TrackedBeginAnimation(translate, TranslateTransform.XProperty,
                CompressAndRebound(translate.X, SwirlPoseX, returnAt, returnDuration));
            TrackedBeginAnimation(translate, TranslateTransform.YProperty,
                CompressAndRebound(translate.Y, SwirlPoseY, returnAt, returnDuration));
            TrackedBeginAnimation(rotation, RotateTransform.AngleProperty,
                CompressAndRebound(rotation.Angle, SwirlPoseAngle, returnAt, returnDuration));
        }
    }

    /// <summary>Copy confirm: snap to the resting logo, hold, then spring back into the swirl pose.</summary>
    private static DoubleAnimationUsingKeyFrames CompressAndRebound(double from, double swirlValue,
        TimeSpan returnAt, TimeSpan returnDuration)
    {
        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)), EaseIn));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromTimeSpan(returnAt)));
        anim.KeyFrames.Add(new SplineDoubleKeyFrame(swirlValue, KeyTime.FromTimeSpan(returnAt + returnDuration), SoftSpring));
        return anim;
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

    // ── Error（对齐 error-offset.html）──────────────────────

    private void StartErrorAnimation()
    {
        var dur = TimeSpan.FromMilliseconds(240);
        AnimateColor(CurrentColor(), ErrorColor, dur, SmoothInOut);

        // 第二瓣轻微错位，缩放 0.88
        AnimateDoubleTo(SwirlPetal2Rotation, RotateTransform.AngleProperty, -4, dur, SmoothInOut);
        AnimateDoubleTo(SwirlPetal2Scale, ScaleTransform.ScaleXProperty, 0.88, dur, SmoothInOut);
        AnimateDoubleTo(SwirlPetal2Scale, ScaleTransform.ScaleYProperty, 0.88, dur, SmoothInOut);

        // 第三瓣 0.05s 轻微跟随
        var delay = TimeSpan.FromMilliseconds(50);
        var anim3 = DoubleAnim(SwirlPetal3Rotation.Angle, 2, dur - delay, SmoothInOut);
        anim3.BeginTime = delay;
        TrackedBeginAnimation(SwirlPetal3Rotation, RotateTransform.AngleProperty, anim3);
    }

    // ── PreviewReady：保持漩涡态，原地减速暂停 + 完成脉冲 ─────

    private void StartPreviewReadyAnimation(bool wasSpinning)
    {
        var dur = TimeSpan.FromMilliseconds(260);

        // Coming from LongProcessing the swirl was spinning; it used to stop dead on the spot.
        if (wasSpinning)
            DecelerateRotation(SwirlRotorRotation, LongProcessingSpinSpeed);
        AnimateSwirlPetalsToSwirlPose(TimeSpan.FromMilliseconds(180), SmoothInOut);
        AnimateColor(CurrentColor(), SuccessColor, ColorDuration, EaseOut);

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
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _ripple?.Close();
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
            SavePosition();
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
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    private const int GWL_EXSTYLE = -20;

    private enum BallVisualState
    {
        Unset,
        Idle,
        TextSelected,
        LongProcessing,
        PreviewReady,
        Error
    }
}
