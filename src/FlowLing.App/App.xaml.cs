using System.Net.Http;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Resources;
using FlowLing.App.Diagnostics;
using FlowLing.App.Localization;
using FlowLing.App.Windows;
using FlowLing.Core;
using FlowLing.Core.Engines;
using FlowLing.Core.Localization;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using FlowLing.Core.Services.Interop;

namespace FlowLing.App;

public partial class App
{
    // Bumped with the wire protocol so results cached under an older protocol are not reused.
    private const string TranslationProtocolVersion = TranslationProtocol.Version;
    private HotkeyService _hotkeyService = null!;
    private TextCaptureService _textCaptureService = null!;
    private TranslateService _translateService = null!;
    private ConfigManager _configManager = null!;
    private PromptManager _promptManager = null!;
    private TrayManager _trayManager = null!;
    private AppUpdateService? _updateService;
    private BallWindow _ballWindow = null!;
    private MainWindow? _mainWindow;
    private ILocalizationService _localizationService = null!;

    private System.Windows.Threading.DispatcherTimer? _fullscreenTimer;
    private string _lastSelectedText = "";
    private string _lastTranslationResult = "";
    private readonly RecentTranslationCache _translationCache = new(TranslationCacheCapacity);
    // Quick results shown with a notice (unverified or declared untranslatable), so a cache hit keeps it.
    private readonly Dictionary<string, TranslationOutcome> _notedCachedTranslations = new(StringComparer.Ordinal);
    private readonly SelectionGestureMonitor _selectionGestures = new();
    private readonly SelectionCaptureCoordinator _selectionCaptureCoordinator = new(
        TimeSpan.FromMilliseconds(50));
    private ClipboardPreferenceLearner _clipboardPreferenceLearner = null!;
    private CancellationTokenSource? _translateCts;
    private AppConfig _config = null!;
    /// <summary>Changes with every selection gesture and every clear; stale UIA checks compare against it.</summary>
    private long _gestureId;
    /// <summary>The gesture <see cref="_lastSelectedText"/> was read for, so hovering does not read it again.</summary>
    private long _capturedGestureId = -1;
    private bool _hasSelectionGesture;
    /// <summary>The ball lit up for the current selection, even if UIA has put it out since.</summary>
    private bool _selectionPromised;
    /// <summary>UIA looked twice and saw no selection, so a copy is unlikely to find any.</summary>
    private bool _uiaSawNoSelection;
    private int _runningSelectionChecks;
    private bool _lastSelectionRequiresClipboardFallback;
    private bool _isCopying;
    private int _selectionGeneration;
    private int _selectionCheckCount;
    private int _registeredHotkeyModifiers;
    private int _registeredHotkeyVk;
    private bool _diagnosticHotkeyRegistered;
    private bool _isGeometryProbeMode;
    private bool _isRunningHotkeyDiagnostics;
    private bool _isBallHiddenForFullscreen;
    private IntPtr _cachedForegroundProcessHwnd = IntPtr.Zero;
    private string _cachedForegroundProcessName = "";
    private const int ToggleHotkeyId = 1;
    private const int DiagnosticHotkeyId = 2;
    private const int FullscreenCheckIntervalMs = 250;
    // Copies normally land within about 100 ms; UIA may take its whole 500 ms before the copy even starts.
    private const int NoTextHintDelayMs = 350;
    private const int NoTextHintDelayWithUiaMs = 800;
    private const int SelectionSettleMs = 40;
    /// <summary>Lets the ball's entrance finish first.</summary>
    private const int FirstUseTipDelayMs = 1000;
    private const int SelectionRecheckMs = 160;
    private const int TranslationCacheCapacity = 50;

    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _activationEvent;
    private static EventWaitHandle? _exitEvent;
    private bool _isFirstInstance;

    private const int ASFW_ANY = -1;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private bool EnsureSingleInstance(bool isAutostart)
    {
        _singleInstanceMutex = new Mutex(true, RunningInstance.SingleInstanceMutexName, out _isFirstInstance);
        if (_isFirstInstance)
        {
            _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RunningInstance.ActivationEventName);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RunningInstance.ExitEventName);
            StartActivationListener();
            return true;
        }

        if (!isAutostart)
        {
            try
            {
                // This process was just started by the user and may take the foreground; the running one may not.
                AllowSetForegroundWindow(ASFW_ANY);
                using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, RunningInstance.ActivationEventName);
                signal.Set();
            }
            catch
            {
            }
        }

        Shutdown();
        return false;
    }

    private void StartActivationListener()
    {
        Task.Run(() =>
        {
            while (_activationEvent is not null && _exitEvent is not null)
            {
                try
                {
                    var signaled = WaitHandle.WaitAny([_activationEvent, _exitEvent], TimeSpan.FromSeconds(30));
                    if (signaled == 0)
                    {
                        Dispatcher.BeginInvoke(OpenMainPanel);
                    }
                    else if (signaled == 1)
                    {
                        // The uninstaller asked us to leave (RunningInstance.RequestExitAndWait).
                        Dispatcher.BeginInvoke(() => Shutdown());
                        return;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch
                {
                }
            }
        });
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        WireGlobalExceptionHandlers();

        var isAutostart = e.Args.Contains(StartupRegistration.AutostartArgument);
        if (!EnsureSingleInstance(isAutostart))
            return;

        if (BallGeometryProbeOptions.TryParse(e.Args, out var probeOptions))
        {
            _isGeometryProbeMode = true;
            _ = RunBallGeometryProbe(probeOptions);
            return;
        }

        _configManager = new ConfigManager();
        _config = _configManager.LoadConfig();
        _localizationService = new LocalizationService(Resources);
        _localizationService.ChangeCulture(UiCultureResolver.Resolve(
            _config.UiCulture,
            System.Globalization.CultureInfo.CurrentUICulture.Name));
        _translationCache.Enabled = _config.RecentTranslationCacheEnabled;
        _clipboardPreferenceLearner = new ClipboardPreferenceLearner(_config.ClipboardPreferredProcesses);
        _promptManager = new PromptManager(_config.Prompts)
        {
            FirstLanguage = _config.FirstLanguage,
            SecondLanguage = _config.SecondLanguage
        };

        _hotkeyService = new HotkeyService();
        _textCaptureService = new TextCaptureService(_config.ClipboardFallback, _config.TextCapture);
        _ = _textCaptureService.WarmUpUiaWorkersAsync(timeoutMs: 3000);
        _translateService = new TranslateService(CreateTranslationDiagnosticsOptions(_config));

        RegisterEngines(_config);
        _translateService.SetDefaultEngine(_config.DefaultEngine);

        _ballWindow = new BallWindow(_localizationService) { Visibility = Visibility.Collapsed };
        _ballWindow.SetExplainMode(_config.ExplainMode, animate: false);
        _ballWindow.TranslationRequested += OnTranslationRequested;
        _ballWindow.OpenInGuiRequested += OnOpenInGuiRequested;
        _ballWindow.CopyRequested += OnCopyRequested;
        _ballWindow.ReTranslationRequested += OnReTranslationRequested;
        _ballWindow.TranslationCacheClearRequested += OnTranslationCacheClearRequested;
        _ballWindow.MainPanelRequested += OnMainPanelRequested;
        _ballWindow.ComparisonRequested += (_, _) =>
        {
            ErrorLogger.Trace($"ComparisonRequested: selectedText={_lastSelectedText?.Length ?? 0}");
            if (!string.IsNullOrWhiteSpace(_lastSelectedText))
                OpenMainPanelForComparison(_lastSelectedText);
        };
        if (AppFeatureFlags.DiagnosticsEnabled)
            _ballWindow.DiagnosticsRequested += OnDiagnosticsRequested;
        _ballWindow.ContextMenuRequested += (_, _) => _ballWindow.ShowBallContextMenu(
            _config.Hotkey.ToggleTranslationMode,
            AppFeatureFlags.DiagnosticsEnabled,
            _config.ExplainMode);
        _ballWindow.ExplainModeToggled += (_, enabled) => SetExplainMode(enabled);
        _ballWindow.CloseTranslationModeRequested += (_, _) => _hotkeyService.Disable();
        _ballWindow.HideUntilEntrance();
        _ballWindow.Show();
        _ballWindow.RestorePosition(new BallPositionStore());

        var ballHwnd = new System.Windows.Interop.WindowInteropHelper(_ballWindow).Handle;
        TextCaptureService.SetOwnWindowHandle(ballHwnd);

        _trayManager = new TrayManager(LoadTrayIcon(), _localizationService.Get);
        _trayManager.MainPanelRequested += (_, _) => OpenMainPanel();
        _trayManager.TranslationModeToggled += (_, _) => _hotkeyService.Toggle();
        _trayManager.ExitRequested += (_, _) => Shutdown();
        _localizationService.CultureChanged += (_, _) => _trayManager.RefreshText();

        _updateService = new AppUpdateService(_config.Updates);
        _updateService.UpdateReadyInBackground += (_, _) => _trayManager.ShowBalloonTip(
            L("Tray.UpdateReady.Title"),
            _localizationService.Format("Tray.UpdateReady.Text", _updateService.AvailableVersion));
        _updateService.Start();

        var isStartingUp = true;
        _hotkeyService.TranslationModeChanged += (_, active) =>
        {
            _mainWindow?.SetTranslationModeIndicator(active);
            if (active && _config.Ball.HideInFullscreen && NativeMethods.TryIsForegroundFullscreen())
                _isBallHiddenForFullscreen = true;
            else if (!active)
                _isBallHiddenForFullscreen = false;

            // At startup the ball comes in last, once the main panel is drawn (below).
            if (!isStartingUp)
                ShowBall(BallEntrance.Greet);
            _trayManager.SetTranslationModeState(active);
            if (active)
            {
                _selectionGestures.Start();
                _fullscreenTimer?.Start();
            }
            else
            {
                _fullscreenTimer?.Stop();
                _selectionGestures.Stop();
                _gestureId++;
                _hasSelectionGesture = false;
                _lastSelectedText = "";
                _lastTranslationResult = "";
                _lastSelectionRequiresClipboardFallback = false;
                _selectionGeneration++;
                ClearTranslationCache();
                CancelCurrentTranslation();
                _ballWindow.ClearSelection();
            }
        };

        if (_config.Ball.StartEnabled)
            _hotkeyService.Enable();
        else
        {
            _ballWindow.SetMode(false);
            _trayManager.SetTranslationModeState(false);
        }

        StartupRegistration.Apply(_config.LaunchAtStartup);

        var hwndSource = System.Windows.Interop.HwndSource.FromHwnd(ballHwnd);
        hwndSource?.AddHook(WndProc);

        RegisterToggleHotkey(_config.Hotkey.ToggleTranslationMode);
        if (AppFeatureFlags.DiagnosticsEnabled)
            RegisterDiagnosticHotkey(_config.Hotkey.TextCaptureDiagnostics);

        _fullscreenTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(FullscreenCheckIntervalMs)
        };
        _fullscreenTimer.Tick += (_, _) => UpdateFullscreenVisibility();
        _selectionGestures.Gesture += kind => Dispatcher.BeginInvoke(() => OnSelectionGesture(kind));
        if (_hotkeyService.IsTranslationMode)
        {
            _fullscreenTimer.Start();
            _selectionGestures.Start();
        }

        isStartingUp = false;
        // The user opening FlowLing expects to see it; a start at sign-in stays out of the way.
        if (!isAutostart)
            OpenMainPanel();
        _ = Dispatcher.BeginInvoke(
            () => ShowBall(isAutostart ? BallEntrance.Fade : BallEntrance.Greet),
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Shows or hides the ball as the translation mode and full-screen apps ask for.</summary>
    private void ShowBall(BallEntrance entrance)
    {
        var visible = _hotkeyService.IsTranslationMode && !_isBallHiddenForFullscreen;
        var showTip = visible && entrance == BallEntrance.Greet && _config.Ball.FirstUseTipPending;
        if (showTip)
        {
            _config.Ball.FirstUseTipPending = false;
            _configManager.SaveConfig(_config);
        }

        PostBallUi(() => _ballWindow.SetMode(visible, entrance));
        if (showTip)
            _ = ShowFirstUseTipAsync();
    }

    private async Task ShowFirstUseTipAsync()
    {
        await Task.Delay(FirstUseTipDelayMs);
        if (_hotkeyService.IsTranslationMode && _ballWindow.IsVisible && !_ballWindow.IsSelectionShown && !_ballWindow.IsPopupOpen)
            _ballWindow.ShowTip(L("Ball.Tip.FirstUse"));
    }

    private async Task RunBallGeometryProbe(BallGeometryProbeOptions options)
    {
        try
        {
            await BallGeometryProbe.RunAsync(options);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            try
            {
                Directory.CreateDirectory(options.OutputDirectory);
                File.WriteAllText(
                    Path.Combine(options.OutputDirectory, "ball-geometry-error.txt"),
                    ex.ToString());
            }
            finally
            {
                Shutdown(1);
            }
        }
    }

    private void RegisterEngines(AppConfig config)
    {
        foreach (var engConfig in config.Engines)
        {
            _translateService.RegisterEngine(EngineFactory.Create(engConfig));
        }
    }

    private static System.Drawing.Icon? LoadTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/Icons/Tray.ico", UriKind.Absolute));
            if (resource == null)
                return null;

            // Ask for the small-icon size of the current DPI (16, 20, 24...) so Windows takes the matching
            // frame of Tray.ico; without a size the 32px frame was loaded and shrunk, blurring and shifting it.
            using var icon = new System.Drawing.Icon(resource.Stream, System.Windows.Forms.SystemInformation.SmallIconSize);
            return (System.Drawing.Icon)icon.Clone();
        }
        catch
        {
            return null;
        }
    }

    private void UpdateFullscreenVisibility()
    {
        if (!_hotkeyService.IsTranslationMode || !_config.Ball.HideInFullscreen)
            return;

        var isFullscreen = NativeMethods.TryIsForegroundFullscreen();
        if (isFullscreen == _isBallHiddenForFullscreen)
            return;
        _isBallHiddenForFullscreen = isFullscreen;
        _ballWindow.SetMode(!isFullscreen);
    }

    /// <summary>
    /// The only source of the ball's selected state. A text gesture shows it at once; UIA is asked once per
    /// gesture, to fetch the text ahead of the hover and to take back a wrong guess, instead of being polled
    /// after every pause of the mouse.
    /// </summary>
    private void OnSelectionGesture(SelectionGestureKind kind)
    {
        if (!_hotkeyService.IsTranslationMode || _isBallHiddenForFullscreen)
            return;

        _gestureId++;
        _uiaSawNoSelection = false;
        // Moving a window or a scrollbar promises nothing by itself.
        _selectionPromised = _ballWindow.IsSelectionShown;
        if (kind == SelectionGestureKind.Cleared)
        {
            _hasSelectionGesture = false;
            _selectionPromised = false;
            if (_ballWindow.IsPopupOpen)
                _ballWindow.EndSelectionWhenPopupCloses();
            else
                ClearCurrentSelection();
            return;
        }

        if (IsCurrentProcessWindow(GetForegroundWindow()))
            return;

        _hasSelectionGesture = true;
        // Only the clipboard can read these apps, and it is left alone until the user hovers the ball.
        var clipboardOnly = IsForegroundClipboardPreferred();
        if (kind == SelectionGestureKind.TextSelected ||
            (kind == SelectionGestureKind.KeyboardSelected && clipboardOnly))
        {
            BeginSelection();
        }

        if (!clipboardOnly)
            _ = CheckSelectionAsync(_gestureId);
    }

    private void BeginSelection()
    {
        _lastSelectedText = "";
        _lastTranslationResult = "";
        _lastSelectionRequiresClipboardFallback = false;
        _selectionGeneration++;
        CancelCurrentTranslation();
        _selectionPromised = true;
        _ballWindow.BeginSelection();
    }

    private async Task CheckSelectionAsync(long gestureId)
    {
        var hwnd = GetForegroundWindow();
        bool IsCurrent(long id) =>
            id == _gestureId &&
            _hasSelectionGesture &&
            _hotkeyService.IsTranslationMode &&
            GetForegroundWindow() == hwnd;

        _selectionCheckCount++;
        _runningSelectionChecks++;
        try
        {
            // "Empty" is believed only the second time: some apps publish a new selection a moment late.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await Task.Delay(attempt == 0 ? SelectionSettleMs : SelectionRecheckMs);
                var decision = await _selectionCaptureCoordinator.CaptureAsync(
                    gestureId,
                    IsCurrent,
                    () => _textCaptureService.GetSelectedTextResponseWithoutClipboardAsync(useDeepSearch: false),
                    () => _textCaptureService.GetSelectedTextResponseWithoutClipboardAsync(useDeepSearch: true));
                if (!IsCurrent(gestureId) || _ballWindow.IsPopupOpen)
                    return;

                if (decision.Outcome == SelectionCaptureOutcome.Selected &&
                    decision.Response?.Text is { } text && !string.IsNullOrWhiteSpace(text))
                {
                    _capturedGestureId = gestureId;
                    SetCurrentSelection(text);
                    return;
                }

                if (decision.Outcome != SelectionCaptureOutcome.AuthoritativeEmpty)
                    return;
            }

            // The gesture itself stays valid: a hover may still find text that UIA cannot see.
            _uiaSawNoSelection = true;
            ClearCurrentSelection();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[FlowLing] CheckSelection crashed: {ex}");
        }
        finally
        {
            _runningSelectionChecks--;
        }
    }

    private static bool IsCurrentProcessWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
            return false;

        GetWindowThreadProcessId(hwnd, out var processId);
        return processId == Environment.ProcessId;
    }

    private async void OnTranslationRequested(object? sender, HoverTranslationRequestEventArgs e)
    {
        try
        {
            await TranslateCurrentSelection(
                showNoTextHint: false,
                hoverCancellationToken: e.CancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) { Debug.WriteLine($"[FlowLing] OnTranslationRequested crashed: {ex}"); }
    }

    private async Task<string?> TranslateCurrentSelection(
        bool showNoTextHint = true,
        bool allowPreferenceLearning = true,
        CancellationToken hoverCancellationToken = default)
    {
        // Remember the gesture now: UIA may put the ball out while this capture is still running, and a user
        // who selected something is owed an answer either way. Merely passing over a resting ball stays silent.
        var gestureId = _gestureId;
        var expectsText = _selectionPromised || _ballWindow.IsSelectionShown;
        var hinted = false;
        var text = ReuseCapturedSelection();
        if (text is null)
        {
            var capture = RefreshCurrentText(allowClipboardFallback: true, allowPreferenceLearning);
            var hintDelay = IsForegroundClipboardPreferred() || _uiaSawNoSelection
                ? NoTextHintDelayMs
                : NoTextHintDelayWithUiaMs;
            // Answer before the last attempts have timed out. The capture goes on: if a slow app still
            // delivers text, the translation simply replaces the hint.
            if (expectsText &&
                await Task.WhenAny(capture, Task.Delay(hintDelay)) != capture &&
                gestureId == _gestureId &&
                !hoverCancellationToken.IsCancellationRequested)
            {
                hinted = true;
                _ballWindow.EndSelectionWhenPopupCloses();
                _ballWindow.ShowHint(L("Ball.Hint.NoText"), BallHintKind.NoText);
            }
            text = await capture;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            // Close the petals even when the pointer has already left, unless something new was selected.
            if (gestureId == _gestureId)
            {
                _hasSelectionGesture = false;
                _selectionPromised = false;
                if (hinted)
                {
                    // Clearing the ball would close the hint that is already on screen.
                    ForgetSelection();
                    return null;
                }

                ClearCurrentSelection();
                if ((showNoTextHint || expectsText) && !hoverCancellationToken.IsCancellationRequested)
                    _ballWindow.ShowHint(L("Ball.Hint.NoText"), BallHintKind.NoText);
            }
            return null;
        }
        hoverCancellationToken.ThrowIfCancellationRequested();

        if (!IsDefaultEngineReady())
        {
            _ballWindow.ShowHint(L("Ball.Hint.CheckModel"), BallHintKind.Error);
            return null;
        }

        if (_config.ExplainMode)
            return await ExplainSelection(text, hoverCancellationToken);

        var requestGeneration = _selectionGeneration;
        var translationRequest = _promptManager.CreateQuickTranslationRequest(text);
        var targetLang = translationRequest.TargetLanguage;
        var engineId = _translateService.DefaultEngineId;
        var modelId = _translateService.GetDefaultEngine()?.ModelId ?? "";
        var engineName = _config.Engines.FirstOrDefault(engine => engine.Id == engineId)?.Name ?? engineId;
        var cacheKey = BuildTranslationCacheKey(
            text,
            targetLang,
            engineId,
            modelId);
        if (TryGetCachedTranslation(cacheKey, out var cachedResult))
        {
            hoverCancellationToken.ThrowIfCancellationRequested();
            _lastTranslationResult = cachedResult;
            _notedCachedTranslations.TryGetValue(cacheKey, out var cachedOutcome);
            var presentation = TranslationPresentation.Decide(
                text, cachedResult, engineName,
                GetResultNotice(cachedOutcome ?? new TranslationOutcome(cachedResult)));
            PostBallUi(() =>
            {
                if (!hoverCancellationToken.IsCancellationRequested)
                    _ballWindow.ShowResult(presentation);
            });
            return cachedResult;
        }

        CancelCurrentTranslation();
        _translateCts = CancellationTokenSource.CreateLinkedTokenSource(hoverCancellationToken);
        var ct = _translateCts.Token;

        try
        {
            hoverCancellationToken.ThrowIfCancellationRequested();
            _ballWindow.ShowHint(
                text.Length > _config.TextLengthLimit
                    ? L("Ball.Hint.LongProcessing")
                    : L("Ball.Hint.Translating"),
                BallHintKind.Translating);
            void PostIfCurrent(Action action) => PostBallUi(() =>
            {
                if (!ct.IsCancellationRequested && requestGeneration == _selectionGeneration)
                    action();
            });
            var reveal = new StreamingReveal(
                show: partial => PostIfCurrent(() =>
                    _ballWindow.ShowStreamingResult(L("Ball.Popup.Title"), partial)),
                retrying: hasText =>
                {
                    if (hasText)
                        PostIfCurrent(_ballWindow.DimStreamingResult);
                });
            var outcome = await _translateService.TranslateWithOutcome(
                translationRequest, ct, allowUnverified: true, onProgress: reveal.Report);
            var translated = outcome.Text;
            ct.ThrowIfCancellationRequested();

            if (requestGeneration != _selectionGeneration || text != _lastSelectedText)
                return null;

            AddCachedTranslation(cacheKey, translated);
            if (GetResultNotice(outcome) is not null)
                _notedCachedTranslations[cacheKey] = outcome;
            else
                _notedCachedTranslations.Remove(cacheKey);
            _lastTranslationResult = translated;
            var presentation = TranslationPresentation.Decide(
                text, translated, engineName, GetResultNotice(outcome));

            PostBallUi(() =>
            {
                if (!hoverCancellationToken.IsCancellationRequested)
                    _ballWindow.ShowResult(presentation);
            });
            return translated;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (HttpRequestException ex)
        {
            PostBallUi(() => _ballWindow.ShowHint(
                _localizationService.Format("Ball.Hint.Failed", GetEngineLabel(), LocalizeError(ex)),
                BallHintKind.Error));
            return null;
        }
        catch (Exception ex)
        {
            PostBallUi(() => _ballWindow.ShowHint(
                _localizationService.Format("Ball.Hint.Failed", GetEngineLabel(), LocalizeError(ex)),
                BallHintKind.Error));
            return null;
        }
    }

    /// <summary>
    /// Explain mode: streams the explanation into the popup while the ball keeps spinning, then shows it as
    /// the finished result. Cached separately from translations (its own prompt type and version).
    /// </summary>
    private async Task<string?> ExplainSelection(string text, CancellationToken hoverCancellationToken)
    {
        var requestGeneration = _selectionGeneration;
        var app = ExplainAppCategory.FromProcess(GetForegroundProcessNameCached());
        var request = _promptManager.CreateExplainRequest(text, app);
        var engineId = _translateService.DefaultEngineId;
        var engineName = _config.Engines.FirstOrDefault(engine => engine.Id == engineId)?.Name ?? engineId;
        var cacheKey = BuildExplainCacheKey(text, request, app);

        if (TryGetCachedTranslation(cacheKey, out var cached) && DecodeExplanation(cached) is { } cachedExplanation)
        {
            hoverCancellationToken.ThrowIfCancellationRequested();
            _lastTranslationResult = cachedExplanation.Text;
            var cachedPresentation = CreateExplainPresentation(text, cachedExplanation, engineName);
            PostBallUi(() =>
            {
                if (!hoverCancellationToken.IsCancellationRequested)
                    _ballWindow.ShowResult(cachedPresentation);
            });
            return cachedExplanation.Text;
        }

        CancelCurrentTranslation();
        _translateCts = CancellationTokenSource.CreateLinkedTokenSource(hoverCancellationToken);
        var ct = _translateCts.Token;

        try
        {
            hoverCancellationToken.ThrowIfCancellationRequested();
            _ballWindow.ShowHint(L("Ball.Hint.Explaining"), BallHintKind.Translating);
            var result = await _translateService.ExplainAsync(request, snapshot =>
            {
                if (snapshot.Text.Length == 0)
                    return;
                PostBallUi(() =>
                {
                    if (!ct.IsCancellationRequested && requestGeneration == _selectionGeneration)
                        _ballWindow.ShowStreamingResult(ExplainTitle(snapshot.Kind), snapshot.Text);
                });
            }, ct);
            ct.ThrowIfCancellationRequested();

            if (requestGeneration != _selectionGeneration || text != _lastSelectedText)
                return null;

            AddCachedTranslation(cacheKey, EncodeExplanation(result));
            _lastTranslationResult = result.Text;
            var presentation = CreateExplainPresentation(text, result, engineName);
            PostBallUi(() =>
            {
                if (!hoverCancellationToken.IsCancellationRequested)
                    _ballWindow.ShowResult(presentation);
            });
            return result.Text;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            PostBallUi(() => _ballWindow.ShowHint(
                _localizationService.Format("Ball.Hint.Failed", GetEngineLabel(), LocalizeError(ex)),
                BallHintKind.Error));
            return null;
        }
    }

    private TranslationPresentationDecision CreateExplainPresentation(string text, ExplainSnapshot explanation, string engineName) =>
        TranslationPresentation.Decide(text, explanation.Text, engineName) with
        {
            Title = ExplainTitle(explanation.Kind),
            IsExplanation = true
        };

    private string ExplainTitle(ExplainKind? kind) => L(kind switch
    {
        ExplainKind.Term => "Ball.Popup.Explain.Term",
        ExplainKind.Sentence => "Ball.Popup.Explain.Sentence",
        ExplainKind.Code => "Ball.Popup.Explain.Code",
        ExplainKind.Error => "Ball.Popup.Explain.Error",
        _ => "Ball.Popup.Explain.Other"
    });

    private string BuildExplainCacheKey(string text, TranslationRequest request, string? app) =>
        TranslationCacheKey.Build(
            text,
            $"{request.TargetLanguageCode}|{app}",
            _translateService.DefaultEngineId,
            _translateService.GetDefaultEngine()?.ModelId ?? "",
            "explain",
            ExplainProtocol.Version);

    // The recent-results cache holds strings; an explanation keeps its kind for the popup title.
    private static string EncodeExplanation(ExplainSnapshot explanation) =>
        $"{(int)(explanation.Kind ?? ExplainKind.Other)}\u001f{explanation.Text}";

    private static ExplainSnapshot? DecodeExplanation(string value)
    {
        var separator = value.IndexOf('\u001f');
        return separator > 0 && int.TryParse(value.AsSpan(0, separator), out var kind)
            ? new ExplainSnapshot((ExplainKind)kind, value[(separator + 1)..])
            : null;
    }

    /// <summary>The ball's right-click menu toggled explain mode: save it and keep the settings page in step.</summary>
    private void SetExplainMode(bool enabled)
    {
        _config.ExplainMode = enabled;
        _configManager.SaveConfig(_config);
        _ballWindow.SetExplainMode(enabled, animate: true);
        _mainWindow?.SetExplainMode(enabled);
        _lastTranslationResult = "";
    }

    private string? GetResultNotice(TranslationOutcome outcome)
    {
        if (!outcome.IsUnverified && outcome.Kind != TranslationResultKind.Untranslatable)
            return null;

        if (outcome.IsIncomplete)
            return L("Ball.Meta.Incomplete");

        return outcome.LooksAlreadyTranslated
            ? L("Ball.Meta.AlreadyTarget")
            : L("Ball.Meta.Unverified");
    }

    private bool IsDefaultEngineReady()
    {
        var engine = _translateService.GetDefaultEngine();
        return engine is { IsConfigured: true };
    }

    private string GetEngineLabel()
    {
        var engine = _translateService.GetDefaultEngine();
        return engine == null ? _translateService.DefaultEngineId : $"{engine.Name}({_translateService.DefaultEngineId})";
    }

    private void PostBallUi(Action action)
    {
        _ballWindow.Dispatcher.BeginInvoke(action);
    }

    private async Task<string> RefreshCurrentText(
        bool allowClipboardFallback,
        bool allowPreferenceLearning = true)
    {
        var foregroundProcessName = GetForegroundProcessNameCached();
        var gestureId = _gestureId;
        var clipboardMode = ClipboardCopyPolicy.Decide(
            ExplainAppCategory.FromProcess(foregroundProcessName), _hasSelectionGesture);
        if (clipboardMode == ClipboardCopyMode.Full && _uiaSawNoSelection)
            clipboardMode = ClipboardCopyMode.Quick;

        // UIA has just answered twice for this very gesture: do not ask a third time, and do not learn from
        // the copy, which may be a whole line nobody selected.
        if (allowClipboardFallback && _uiaSawNoSelection)
        {
            var copied = await _textCaptureService.GetSelectedTextClipboardOnlyAsync(clipboardMode);
            if (!string.IsNullOrWhiteSpace(copied))
            {
                _capturedGestureId = gestureId;
                SetCurrentSelection(copied, requiresClipboardFallback: true);
            }
            return copied;
        }

        // Preferred processes go straight to the clipboard, except for periodic UIA re-probes; without
        // them a process that was learned once (e.g. after a slow UIA response) could never recover.
        if (allowClipboardFallback &&
            clipboardMode != ClipboardCopyMode.Never &&
            IsForegroundClipboardPreferred() &&
            !_clipboardPreferenceLearner.ShouldReprobeUiAutomation(foregroundProcessName))
        {
            var clipboardText = await _textCaptureService.GetSelectedTextClipboardOnlyAsync(clipboardMode);
            if (!string.IsNullOrWhiteSpace(clipboardText))
            {
                _capturedGestureId = gestureId;
                SetCurrentSelection(clipboardText, requiresClipboardFallback: true);
                if (allowPreferenceLearning)
                    RecordCaptureForPreference(foregroundProcessName, TextCaptureSource.Clipboard);
            }
            return clipboardText;
        }

        var capture = await _textCaptureService.GetSelectedTextResultAsync(
            allowClipboardFallback: allowClipboardFallback,
            useDeepSearch: true,
            clipboardMode: clipboardMode);

        // When UIA authoritatively saw no selection but the clipboard still produced text (e.g. editors
        // that copy the whole line on Ctrl+C), the clipboard text is not evidence that UIA is broken.
        if (allowClipboardFallback &&
            allowPreferenceLearning &&
            capture.Source != TextCaptureSource.None &&
            !(capture.Source == TextCaptureSource.Clipboard && capture.UiaReportedNoSelection))
        {
            RecordCaptureForPreference(foregroundProcessName, capture.Source);
        }

        if (!string.IsNullOrWhiteSpace(capture.Text))
        {
            _capturedGestureId = gestureId;
            SetCurrentSelection(capture.Text, capture.UsedClipboardFallback);
        }

        return capture.Text;
    }

    /// <summary>The text already read for the selection that is still in place, or null.</summary>
    private string? ReuseCapturedSelection()
    {
        if (!_hasSelectionGesture || _capturedGestureId != _gestureId || string.IsNullOrWhiteSpace(_lastSelectedText))
            return null;

        SetCurrentSelection(_lastSelectedText, _lastSelectionRequiresClipboardFallback);
        return _lastSelectedText;
    }

    private void SetCurrentSelection(string text, bool requiresClipboardFallback = false)
    {
        if (text != _lastSelectedText)
        {
            _lastTranslationResult = "";
            _selectionGeneration++;
            CancelCurrentTranslation();
        }

        _lastSelectedText = text;
        _lastSelectionRequiresClipboardFallback = requiresClipboardFallback;
        // Without a gesture nothing will report that the selection ended, so the ball keeps the text only
        // while its popup is open.
        _ballWindow.SetCachedText(text, transient: !_hasSelectionGesture);
    }

    private void ClearCurrentSelection()
    {
        ForgetSelection();
        _ballWindow.ClearSelection();
    }

    private void ForgetSelection()
    {
        _lastSelectedText = "";
        _lastTranslationResult = "";
        _lastSelectionRequiresClipboardFallback = false;
        _selectionGeneration++;
        CancelCurrentTranslation();
    }

    private void CancelCurrentTranslation()
    {
        var cts = _translateCts;
        if (cts == null)
            return;

        _translateCts = null;
        cts.Cancel();
        cts.Dispose();
    }

    private bool TryGetCachedTranslation(string cacheKey, out string cachedResult)
    {
        return _translationCache.TryGet(cacheKey, out cachedResult!);
    }

    private void AddCachedTranslation(string cacheKey, string translated)
    {
        _translationCache.Add(cacheKey, translated);
    }

    private void ClearTranslationCache()
    {
        _translationCache.Clear();
        _notedCachedTranslations.Clear();
    }

    private static string BuildTranslationCacheKey(
        string text,
        string targetLanguage,
        string engineId,
        string modelId)
    {
        return TranslationCacheKey.Build(
            text,
            targetLanguage,
            engineId,
            modelId,
            "flowling",
            TranslationProtocolVersion);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_HOTKEY = 0x0312;
        if (msg == WM_HOTKEY && wParam == (IntPtr)ToggleHotkeyId)
        {
            _hotkeyService.Toggle();
            handled = true;
        }
        else if (AppFeatureFlags.DiagnosticsEnabled &&
                 msg == WM_HOTKEY &&
                 wParam == (IntPtr)DiagnosticHotkeyId)
        {
            _ = RunHotkeyDiagnostics();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void OpenMainPanel()
    {
        if (_mainWindow == null || !_mainWindow.IsLoaded)
        {
            _mainWindow = new MainWindow(
                _configManager,
                _translateService,
                _promptManager,
                _localizationService,
                _updateService!);
            _mainWindow.SettingsApplying += ApplySettings;
            _mainWindow.ExplainModeToggled += (_, enabled) => SetExplainMode(enabled);
            _mainWindow.RestartToUpdateRequested += (_, _) => RestartToUpdate();
            _mainWindow.Closed += (_, _) => _mainWindow = null;
            _mainWindow.SetTranslationModeIndicator(_hotkeyService.IsTranslationMode);
        }
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
            _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }

    private void OpenMainPanelForComparison(string sourceText)
    {
        ErrorLogger.Trace($"OpenMainPanelForComparison: mainWindow is null={_mainWindow is null}, loaded={_mainWindow?.IsLoaded}");
        if (_mainWindow == null || !_mainWindow.IsLoaded)
        {
            ErrorLogger.Trace("OpenMainPanelForComparison: creating new MainWindow...");
            try
            {
                _mainWindow = new MainWindow(
                    _configManager,
                    _translateService,
                    _promptManager,
                    _localizationService,
                    _updateService!);
                ErrorLogger.Trace("OpenMainPanelForComparison: MainWindow created OK");
            }
            catch (Exception ex)
            {
                ErrorLogger.Log(ex, "Comparison.MainWindowConstructor");
                return;
            }
            _mainWindow.SettingsApplying += ApplySettings;
            _mainWindow.ExplainModeToggled += (_, enabled) => SetExplainMode(enabled);
            _mainWindow.RestartToUpdateRequested += (_, _) => RestartToUpdate();
            _mainWindow.Closed += (_, _) => _mainWindow = null;
            _mainWindow.SetTranslationModeIndicator(_hotkeyService.IsTranslationMode);
        }
        ErrorLogger.Trace("OpenMainPanelForComparison: calling Show()...");
        _mainWindow.Show();
        ErrorLogger.Trace("OpenMainPanelForComparison: Show() ok, calling OpenComparison...");
        _mainWindow.OpenComparison(sourceText);
    }

    public MainProcessSnapshot CreateMainProcessSnapshot(IReadOnlyCollection<Window> windows)
    {
        return new MainProcessSnapshot
        {
            ApplicationWindows = windows.Count,
            MainWindows = windows.Count(window => window is MainWindow),
            DiagnosticsWindows = windows.Count(window => window is TextCaptureDiagnosticsWindow),
            BallWindows = windows.Count(window => window.GetType().Name == "BallWindow"),
            SelectionPollTicks = _selectionCheckCount,
            IsSelectionPolling = _runningSelectionChecks > 0
        };
    }

    /// <summary>Velopack's updater waits for this process to exit, so shut down normally to clean up.</summary>
    private void RestartToUpdate()
    {
        if (_updateService?.PrepareRestartToApply() == true)
            Shutdown();
    }

    private bool ApplySettings(AppConfig updatedConfig)
    {
        if (!RegisterToggleHotkey(updatedConfig.Hotkey.ToggleTranslationMode))
            return false;
        if (AppFeatureFlags.DiagnosticsEnabled &&
            !RegisterDiagnosticHotkey(updatedConfig.Hotkey.TextCaptureDiagnostics))
            return false;

        updatedConfig.ClipboardPreferredProcesses = _clipboardPreferenceLearner
            .GetPreferredProcessesForPersistence()
            .ToList();
        // The settings window keeps its own copy, which may be older than the tip.
        updatedConfig.Ball.FirstUseTipPending &= _config.Ball.FirstUseTipPending;
        _config = updatedConfig;
        // A changed model configuration (a higher output limit, other request fields) must be able to show.
        ClearTranslationCache();
        _translationCache.Enabled = _config.RecentTranslationCacheEnabled;
        _translateService.UpdateDiagnosticsOptions(CreateTranslationDiagnosticsOptions(_config));
        _textCaptureService = new TextCaptureService(_config.ClipboardFallback, _config.TextCapture);
        StartupRegistration.Apply(_config.LaunchAtStartup);
        _updateService?.Configure(_config.Updates);
        _ballWindow.SetExplainMode(_config.ExplainMode, animate: true);

        if (_config.Ball.StartEnabled)
            _hotkeyService.Enable();
        else
            _hotkeyService.Disable();

        return true;
    }

    private bool IsForegroundClipboardPreferred()
    {
        var processName = GetForegroundProcessNameCached();
        return !string.IsNullOrWhiteSpace(processName) &&
               _clipboardPreferenceLearner.IsPreferred(processName);
    }

    private void RecordForegroundCaptureForPreference(TextCaptureSource source)
    {
        var processName = GetForegroundProcessNameCached();
        RecordCaptureForPreference(processName, source);
    }

    private void RecordCaptureForPreference(string processName, TextCaptureSource source)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return;

        var decision = _clipboardPreferenceLearner.RecordCapture(
            processName,
            source,
            userInitiated: true);
        if (decision == ClipboardPreferenceDecision.NoChange)
            return;

        PersistClipboardPreferences();
    }

    private void PersistClipboardPreferences()
    {
        _config.ClipboardPreferredProcesses = _clipboardPreferenceLearner
            .GetPreferredProcessesForPersistence()
            .ToList();
        _configManager.SaveConfig(_config);
    }

    private static string NormalizeProcessName(string processName)
    {
        return processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName
            : processName + ".exe";
    }

    private string GetForegroundProcessNameCached()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return "";

        if (hwnd == _cachedForegroundProcessHwnd)
            return _cachedForegroundProcessName;

        _cachedForegroundProcessHwnd = hwnd;
        _cachedForegroundProcessName = GetForegroundProcessName(hwnd);
        return _cachedForegroundProcessName;
    }

    private static string GetForegroundProcessName(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0)
            return "";

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return NormalizeProcessName(process.ProcessName);
        }
        catch
        {
            return "";
        }
    }

    private static TranslationDiagnosticsOptions CreateTranslationDiagnosticsOptions(AppConfig config)
    {
        return new TranslationDiagnosticsOptions
        {
            // dev-run.bat sets FLOWLING_LLM_OUTPUT so local builds record raw model output without a config change.
            LlmOutputEnabled = config.Diagnostics.LlmOutputEnabled ||
                string.Equals(Environment.GetEnvironmentVariable("FLOWLING_LLM_OUTPUT"), "true", StringComparison.OrdinalIgnoreCase)
        };
    }

    private bool RegisterToggleHotkey(string hotkey)
    {
        if (!HotkeyService.TryParseHotkey(hotkey, out var modifiers, out var vk))
            return false;

        var hwnd = new System.Windows.Interop.WindowInteropHelper(_ballWindow).Handle;
        var hadRegisteredHotkey = _registeredHotkeyVk != 0;
        var previousModifiers = _registeredHotkeyModifiers;
        var previousVk = _registeredHotkeyVk;

        if (hadRegisteredHotkey)
            NativeMethods.UnregisterHotKey(hwnd, ToggleHotkeyId);

        if (NativeMethods.RegisterHotKey(hwnd, ToggleHotkeyId, modifiers, vk))
        {
            _registeredHotkeyModifiers = modifiers;
            _registeredHotkeyVk = vk;
            return true;
        }

        if (hadRegisteredHotkey)
            NativeMethods.RegisterHotKey(hwnd, ToggleHotkeyId, previousModifiers, previousVk);

        _registeredHotkeyModifiers = previousModifiers;
        _registeredHotkeyVk = previousVk;
        return false;
    }

    private bool RegisterDiagnosticHotkey(string hotkey)
    {
        if (!HotkeyService.TryParseHotkey(hotkey, out var modifiers, out var vk))
            return false;

        var hwnd = new System.Windows.Interop.WindowInteropHelper(_ballWindow).Handle;
        if (_diagnosticHotkeyRegistered)
            NativeMethods.UnregisterHotKey(hwnd, DiagnosticHotkeyId);

        _diagnosticHotkeyRegistered = NativeMethods.RegisterHotKey(hwnd, DiagnosticHotkeyId, modifiers, vk);
        return _diagnosticHotkeyRegistered;
    }

    private async Task RunHotkeyDiagnostics()
    {
        if (_isRunningHotkeyDiagnostics)
            return;

        _isRunningHotkeyDiagnostics = true;
        try
        {
            _ballWindow.ShowHint(L("Ball.Hint.Diagnosing"), BallHintKind.Diagnosing);
            var diagnostics = await Task.Run(() => _textCaptureService.RunDiagnostics());
            var window = new TextCaptureDiagnosticsWindow(_textCaptureService, diagnostics);
            window.Show();
            _ballWindow.HidePopup();
        }
        finally
        {
            _isRunningHotkeyDiagnostics = false;
        }
    }

    private void OnCopyRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_isCopying || _ballWindow.IsFeedbackAnimationPlaying)
                return;

            _isCopying = true;
            try
            {
                var translated = _lastTranslationResult;
                if (string.IsNullOrWhiteSpace(translated))
                {
                    _ballWindow.ShowHint(L("Ball.Hint.NoText"), BallHintKind.NoText);
                    return;
                }

                if (ClipboardWriter.TrySetText(translated))
                    _ballWindow.PlayCopyConfirm();
                else
                    _ballWindow.ShowHint(L("Ball.Hint.CopyFailed"), BallHintKind.Error);
            }
            finally
            {
                _isCopying = false;
            }
        }
        catch (Exception ex) { Debug.WriteLine($"[FlowLing] OnCopyRequested crashed: {ex}"); }
    }

    private async void OnReTranslationRequested(object? sender, EventArgs e)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_lastSelectedText) && _config.ExplainMode)
            {
                var app = ExplainAppCategory.FromProcess(GetForegroundProcessNameCached());
                _translationCache.Remove(BuildExplainCacheKey(
                    _lastSelectedText, _promptManager.CreateExplainRequest(_lastSelectedText, app), app));
            }
            else if (!string.IsNullOrWhiteSpace(_lastSelectedText))
            {
                var request = _promptManager.CreateQuickTranslationRequest(_lastSelectedText);
                var engine = _translateService.GetDefaultEngine();
                var cacheKey = BuildTranslationCacheKey(
                    _lastSelectedText,
                    request.TargetLanguage,
                    _translateService.DefaultEngineId,
                    engine?.ModelId ?? "");
                _translationCache.Remove(cacheKey);
            }
            _lastTranslationResult = "";
            await TranslateCurrentSelection();
        }
        catch (Exception ex) { Debug.WriteLine($"[FlowLing] OnReTranslationRequested crashed: {ex}"); }
    }

    private void OnTranslationCacheClearRequested(object? sender, EventArgs e)
    {
        ClearTranslationCache();
        _ballWindow.ShowHint(L("Ball.Hint.CacheCleared"));
    }

    private void OnOpenInGuiRequested(object? sender, TranslationPanelContent content)
    {
        OpenMainPanel();
        _mainWindow?.ShowTranslation(content);
    }

    private async void OnMainPanelRequested(object? sender, EventArgs e)
    {
        try
        {
            var text = await RefreshCurrentText(allowClipboardFallback: true);
            if (string.IsNullOrWhiteSpace(text))
            {
                ClearCurrentSelection();
                _ballWindow.ShowHint(L("Ball.Hint.NoText"), BallHintKind.NoText);
                return;
            }

            OpenMainPanel();
            _mainWindow?.PrefillInput(text);
        }
        catch (Exception ex) { Debug.WriteLine($"[FlowLing] OnMainPanelRequested crashed: {ex}"); }
    }

    private async void OnDiagnosticsRequested(object? sender, EventArgs e)
    {
        try
        {
            _ballWindow.ShowHint(L("Ball.Hint.Diagnosing"), BallHintKind.Diagnosing);
            var diagnostics = await Task.Run(() => _textCaptureService.RunDiagnostics());
            var window = new TextCaptureDiagnosticsWindow(_textCaptureService, diagnostics);
            window.Show();
            _ballWindow.HidePopup();
        }
        catch (Exception ex) { Debug.WriteLine($"[FlowLing] OnDiagnosticsRequested crashed: {ex}"); }
    }

    private string L(string key) => _localizationService.Get(key);

    private string LocalizeError(Exception exception) => exception switch
    {
        TranslationValidationException validation => L(validation.MessageCode),
        _ => exception.Message
    };

    private void WireGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            ErrorLogger.Log(args.Exception, "DispatcherUnhandledException");
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                ErrorLogger.Log(ex, "AppDomain.UnhandledException");
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLogger.Log(args.Exception, "TaskScheduler.UnobservedTaskException");
            args.SetObserved();
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // A second instance leaves before anything was created.
        if (_isGeometryProbeMode || !_isFirstInstance)
        {
            base.OnExit(e);
            return;
        }

        _fullscreenTimer?.Stop();
        _selectionGestures.Dispose();
        CancelCurrentTranslation();
        _updateService?.Dispose();
        _trayManager.Dispose();

        var hwnd = new System.Windows.Interop.WindowInteropHelper(_ballWindow).Handle;
        if (_registeredHotkeyVk != 0)
            NativeMethods.UnregisterHotKey(hwnd, ToggleHotkeyId);
        if (_diagnosticHotkeyRegistered)
            NativeMethods.UnregisterHotKey(hwnd, DiagnosticHotkeyId);
        TextCaptureService.ShutdownUiaWorker();
        _ballWindow.Close();
        _translateService.Dispose();
        _activationEvent?.Dispose();
        _exitEvent?.Dispose();
        _singleInstanceMutex?.Dispose();

        base.OnExit(e);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
}
