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

    private System.Windows.Threading.DispatcherTimer? _selectionPollTimer;
    private string _lastSelectedText = "";
    private string _lastTranslationResult = "";
    private readonly RecentTranslationCache _translationCache = new(TranslationCacheCapacity);
    // Quick results shown with a notice (unverified or declared untranslatable), so a cache hit keeps it.
    private readonly Dictionary<string, TranslationOutcome> _notedCachedTranslations = new(StringComparer.Ordinal);
    private readonly SelectionPollingActivityGate _selectionActivityGate = new(
        TimeSpan.FromSeconds(1),
        TimeSpan.FromMilliseconds(80),
        TimeSpan.FromMilliseconds(300));
    private readonly SelectionCaptureCoordinator _selectionCaptureCoordinator = new(
        TimeSpan.FromMilliseconds(50));
    private ClipboardPreferenceLearner _clipboardPreferenceLearner = null!;
    private CancellationTokenSource? _translateCts;
    private AppConfig _config = null!;
    private bool _isPollingSelection;
    private bool _lastSelectionRequiresClipboardFallback;
    private bool _isCopying;
    private int _selectionGeneration;
    private int _selectionPollTick;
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
    private const int InputObservationIntervalMs = 40;
    private const int TranslationCacheCapacity = 50;

    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _activationEvent;
    private static EventWaitHandle? _exitEvent;
    private bool _isFirstInstance;

    private bool EnsureSingleInstance()
    {
        _singleInstanceMutex = new Mutex(true, RunningInstance.SingleInstanceMutexName, out _isFirstInstance);
        if (_isFirstInstance)
        {
            _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RunningInstance.ActivationEventName);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RunningInstance.ExitEventName);
            StartActivationListener();
            return true;
        }

        try
        {
            using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, RunningInstance.ActivationEventName);
            signal.Set();
        }
        catch
        {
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
                        Dispatcher.BeginInvoke(() => ActivateExistingWindow());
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

    private void ActivateExistingWindow()
    {
        if (_mainWindow is { IsLoaded: true })
        {
            _mainWindow.Show();
            _mainWindow.Activate();
        }
        else if (_ballWindow is not null)
        {
            _ballWindow.Show();
            _ballWindow.Activate();
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        WireGlobalExceptionHandlers();

        if (!EnsureSingleInstance())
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
        _ballWindow.Show();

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

        _hotkeyService.TranslationModeChanged += (_, active) =>
        {
            _mainWindow?.SetTranslationModeIndicator(active);
            if (active && _config.Ball.HideInFullscreen && NativeMethods.TryIsForegroundFullscreen())
                _isBallHiddenForFullscreen = true;
            else if (!active)
                _isBallHiddenForFullscreen = false;

            PostBallUi(() => _ballWindow.SetMode(active && !_isBallHiddenForFullscreen));
            _trayManager.SetTranslationModeState(active);
            if (active)
            {
                _selectionActivityGate.Activate(Environment.TickCount64);
                _selectionPollTimer?.Start();
            }
            else
            {
                _selectionPollTimer?.Stop();
                _selectionActivityGate.Invalidate();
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

        _selectionPollTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(InputObservationIntervalMs)
        };
        _selectionPollTimer.Tick += async (_, _) =>
        {
            try
            {
                await PollSelection();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[FlowLing] PollSelection crashed: {ex}");
            }
        };
        if (_hotkeyService.IsTranslationMode)
            _selectionPollTimer.Start();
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

    private async Task PollSelection()
    {
        if (!_hotkeyService.IsTranslationMode) return;

        if (_config.Ball.HideInFullscreen)
        {
            var isFullscreen = NativeMethods.TryIsForegroundFullscreen();
            if (isFullscreen && !_isBallHiddenForFullscreen)
            {
                _isBallHiddenForFullscreen = true;
                _ballWindow.SetMode(false);
                return;
            }
            if (!isFullscreen && _isBallHiddenForFullscreen)
            {
                _isBallHiddenForFullscreen = false;
                _ballWindow.SetMode(true);
            }
            if (isFullscreen)
                return;
        }

        var foregroundHwnd = GetForegroundWindow();
        if (!NativeMethods.TryGetLastInputTick(out var inputTick)) return;
        var nowMs = Environment.TickCount64;
        var pollDecision = _selectionActivityGate.Observe(inputTick, foregroundHwnd, nowMs);
        if (!pollDecision.ShouldRunFast) return;
        if (IsCurrentProcessWindow(foregroundHwnd)) return;
        if (_isPollingSelection) return;

        _isPollingSelection = true;
        try
        {
            _selectionPollTick++;
            var foregroundClipboardPreferred = IsForegroundClipboardPreferred();
            if (foregroundClipboardPreferred)
            {
                if (string.IsNullOrEmpty(_lastSelectedText))
                    _ballWindow.ShowUncertain();
                else if (_lastSelectionRequiresClipboardFallback && !_ballWindow.IsPopupOpen)
                {
                    ClearCurrentSelection();
                    _ballWindow.ShowUncertain();
                }
                return;
            }

            var generation = _selectionActivityGate.CurrentGeneration;
            var decision = await _selectionCaptureCoordinator.CaptureAsync(
                generation,
                currentGeneration => IsCurrentSelectionObservation(
                    currentGeneration,
                    inputTick,
                    foregroundHwnd),
                () => _textCaptureService.GetSelectedTextResponseWithoutClipboardAsync(
                    useDeepSearch: false),
                () => _textCaptureService.GetSelectedTextResponseWithoutClipboardAsync(
                    useDeepSearch: true),
                allowDeep: pollDecision.ShouldScheduleDeep);

            switch (decision.Outcome)
            {
                case SelectionCaptureOutcome.Selected:
                {
                    var text = decision.Response?.Text ?? "";
                    if (string.IsNullOrWhiteSpace(text))
                        return;

                    if (text == _lastSelectedText)
                    {
                        if (!_ballWindow.IsPopupOpen)
                            _ballWindow.ShowActive();
                    }
                    else
                        SetCurrentSelection(text);

                    return;
                }
                case SelectionCaptureOutcome.AuthoritativeEmpty:
                    if (string.IsNullOrEmpty(_lastSelectedText))
                        _ballWindow.ShowIdle();
                    else if (!_ballWindow.IsPopupOpen)
                        ClearCurrentSelection();
                    return;
                case SelectionCaptureOutcome.Indeterminate:
                case SelectionCaptureOutcome.Stale:
                default:
                    return;
            }
        }
        finally
        {
            _isPollingSelection = false;
        }
    }

    private bool IsCurrentSelectionObservation(
        long generation,
        uint expectedInputTick,
        IntPtr expectedForegroundHwnd)
    {
        if (!_hotkeyService.IsTranslationMode ||
            generation != _selectionActivityGate.CurrentGeneration)
        {
            return false;
        }

        var foregroundHwnd = GetForegroundWindow();
        return foregroundHwnd == expectedForegroundHwnd &&
            !IsCurrentProcessWindow(foregroundHwnd) &&
            NativeMethods.TryGetLastInputTick(out var inputTick) &&
            inputTick == expectedInputTick;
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
        var text = await RefreshCurrentText(
            allowClipboardFallback: true,
            allowPreferenceLearning);
        hoverCancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(text))
        {
            ClearCurrentSelection();
            if (showNoTextHint)
                _ballWindow.ShowHint(L("Ball.Hint.NoText"), BallHintKind.NoText);
            return null;
        }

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
                text, cachedResult, _config.TextLengthLimit, engineName,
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
            var outcome = await _translateService.TranslateWithOutcome(translationRequest, ct, allowUnverified: true);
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
                text, translated, _config.TextLengthLimit, engineName, GetResultNotice(outcome));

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
        TranslationPresentation.Decide(text, explanation.Text, textLengthLimit: 0, engineName) with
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

        // Preferred processes go straight to the clipboard, except for periodic UIA re-probes; without
        // them a process that was learned once (e.g. after a slow UIA response) could never recover.
        if (allowClipboardFallback &&
            IsForegroundClipboardPreferred() &&
            !_clipboardPreferenceLearner.ShouldReprobeUiAutomation(foregroundProcessName))
        {
            var clipboardText = await _textCaptureService.GetSelectedTextClipboardOnlyAsync();
            if (!string.IsNullOrWhiteSpace(clipboardText))
            {
                SetCurrentSelection(clipboardText, requiresClipboardFallback: true);
                if (allowPreferenceLearning)
                    RecordCaptureForPreference(foregroundProcessName, TextCaptureSource.Clipboard);
            }
            return clipboardText;
        }

        var capture = await _textCaptureService.GetSelectedTextResultAsync(
            allowClipboardFallback: allowClipboardFallback,
            useDeepSearch: true);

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
            SetCurrentSelection(capture.Text, capture.UsedClipboardFallback);

        return capture.Text;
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
        // Clipboard-captured text must reach the ball too; otherwise the Translating hint maps to Idle
        // and the ball snaps out of the uncertain spin instead of entering LongProcessing. Such text cannot
        // be re-verified by polling, so the ball drops it as soon as its popup closes.
        _ballWindow.SetCachedText(text, transient: requiresClipboardFallback);
    }

    private void ClearCurrentSelection()
    {
        _lastSelectedText = "";
        _lastTranslationResult = "";
        _lastSelectionRequiresClipboardFallback = false;
        _selectionGeneration++;
        CancelCurrentTranslation();
        _ballWindow.ClearSelection();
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
            _mainWindow.RestartToUpdateRequested += (_, _) => RestartToUpdate();
            _mainWindow.Closed += (_, _) => _mainWindow = null;
            _mainWindow.SetTranslationModeIndicator(_hotkeyService.IsTranslationMode);
        }
        _mainWindow.Show();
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
            _mainWindow.RestartToUpdateRequested += (_, _) => RestartToUpdate();
            _mainWindow.Closed += (_, _) => _mainWindow = null;
            _mainWindow.SetTranslationModeIndicator(_hotkeyService.IsTranslationMode);
        }
        ErrorLogger.Trace("OpenMainPanelForComparison: calling Show()...");
        _mainWindow.Show();
        ErrorLogger.Trace("OpenMainPanelForComparison: Show() ok, calling OpenComparison...");
        _mainWindow.OpenComparison(sourceText);
    }

    private async Task RunWithSelectionPollingPaused(Func<Task> action)
    {
        var shouldResumePolling = _selectionPollTimer?.IsEnabled == true;
        _selectionPollTimer?.Stop();
        _selectionActivityGate.Invalidate();
        try
        {
            await action();
        }
        finally
        {
            if (shouldResumePolling && _hotkeyService.IsTranslationMode)
            {
                _selectionActivityGate.Activate(Environment.TickCount64);
                _selectionPollTimer?.Start();
            }
        }
    }

    public MainProcessSnapshot CreateMainProcessSnapshot(IReadOnlyCollection<Window> windows)
    {
        return new MainProcessSnapshot
        {
            ApplicationWindows = windows.Count,
            MainWindows = windows.Count(window => window is MainWindow),
            DiagnosticsWindows = windows.Count(window => window is TextCaptureDiagnosticsWindow),
            BallWindows = windows.Count(window => window.GetType().Name == "BallWindow"),
            SelectionPollTicks = _selectionPollTick,
            IsSelectionPolling = _isPollingSelection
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
        _config = updatedConfig;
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
        if (_isGeometryProbeMode)
        {
            base.OnExit(e);
            return;
        }

        _selectionPollTimer?.Stop();
        _selectionActivityGate.Invalidate();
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
