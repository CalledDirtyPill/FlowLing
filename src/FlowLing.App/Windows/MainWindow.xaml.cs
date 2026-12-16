using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using FlowLing.App;
using FlowLing.App.Localization;
using FlowLing.Core;
using FlowLing.Core.Engines;
using FlowLing.Core.Localization;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.App.Windows;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly ConfigManager _configManager;
    private readonly TranslateService _translateService;
    private readonly PromptManager _promptManager;
    private readonly ILocalizationService _localization;
    private readonly AppUpdateService _updateService;

    /// <summary>The user chose "Restart and update"; the app owns shutting down.</summary>
    public event EventHandler? RestartToUpdateRequested;
    private AppConfig _config;
    /// <summary>The translation as the model returned it (or as last synced); the baseline for edits.</summary>
    private string _lastTranslationText = "";
    /// <summary>The source that <see cref="_lastTranslationText"/> is the translation of.</summary>
    private string _pairSourceText = "";
    /// <summary>The language <see cref="_lastTranslationText"/> is in.</summary>
    private string _pairTargetLanguage = "";
    private bool _isUpdatingOutputText;
    private bool _isSyncingToSource;
    private bool _isReplacingInputText;
    /// <summary>The pair before the last sync, for the footer's undo; dropped once either box is edited.</summary>
    private (string Source, string Translation)? _syncUndo;
    private TextRangeHighlightAdorner? _changeHighlight;
    private string _pendingHotkey = "";
    private readonly Dictionary<string, string> _appliedEngineSignatures = new();
    private bool _isLoadingUiCulture;
    private string _translationStatusKey = "MainPanel.Status.Ready";
    private object?[] _translationStatusArguments = [];
    private ComparisonSession _comparisonSession = new();
    private CancellationTokenSource? _comparisonCts;
    private readonly ObservableCollection<ComparisonEngineItem> _comparisonEngineItems = new();
    private readonly ObservableCollection<ComparisonSlot> _comparisonSlots = new();
    private bool _isCompareEngineSelectorChanging;
    private bool _isComparing;

    public ObservableCollection<ComparisonEngineItem> ComparisonEngineItems => _comparisonEngineItems;

    private const string StatusDone = "#FF5F7567";
    private const string StatusBusy = "#FF5E6573";
    private const string StatusFailed = "#FFA0645C";

    private bool _isTranslationModeOn;

    // Header pill (bound from the WorkbenchTabControl template).
    public bool IsTranslationModeOn
    {
        get => _isTranslationModeOn;
        private set
        {
            if (_isTranslationModeOn == value) return;
            _isTranslationModeOn = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTranslationModeOn)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranslationModeLabel)));
        }
    }

    public string TranslationModeLabel => L(IsTranslationModeOn ? "Header.Mode.On" : "Header.Mode.Off");

    public string TranslationModeHotkey => _config.Hotkey.ToggleTranslationMode;

    public void SetTranslationModeIndicator(bool isActive) => IsTranslationModeOn = isActive;

    public event Func<AppConfig, bool>? SettingsApplying;
    public event EventHandler<bool>? ExplainModeToggled;

    public MainWindow(
        ConfigManager configManager,
        TranslateService translateService,
        PromptManager promptManager,
        ILocalizationService localization,
        AppUpdateService updateService)
    {
        ErrorLogger.Trace("MainWindow ctor: InitializeComponent start");
        InitializeComponent();
        ErrorLogger.Trace("MainWindow ctor: InitializeComponent done");
        TabIndicator.Attach(RootTabs, vertical: false);
        TabIndicator.Attach(SettingsCategoryTabs, vertical: true);
        _configManager = configManager;
        _translateService = translateService;
        _promptManager = promptManager;
        _localization = localization;
        _updateService = updateService;
        _updateService.StateChanged += OnUpdateStateChanged;
        _localization.CultureChanged += OnCultureChanged;
        ErrorLogger.Trace("MainWindow ctor: loading config");
        _config = configManager.LoadConfig();
        RefreshAppliedEngineSignatures();
        ErrorLogger.Trace("MainWindow ctor: calling LoadSettings");
        LoadSettings();
        ErrorLogger.Trace("MainWindow ctor: LoadSettings done");
        if (!string.IsNullOrWhiteSpace(_configManager.LastLoadWarningCode))
            SettingsStatusText.Text = L(_configManager.LastLoadWarningCode);
        ErrorLogger.Trace("MainWindow ctor: calling PopulateSlotCountSelector");
        PopulateSlotCountSelector();
        PopulateComparisonEngineItems();
        CompareCardsList.ItemsSource = _comparisonSlots;
        RestoreComparisonSlots();
        ErrorLogger.Trace("MainWindow ctor: done");
    }

    public void PrefillInput(string text)
    {
        RootTabs.SelectedIndex = 0;
        ShowDirection(null);
        InputTextBox.Text = text;
        ResetTranslationPair();
        SetTranslationStatus("MainPanel.Status.Ready", StatusDone, "");
        InputTextBox.Focus();
    }

    public void OpenComparison(string sourceText)
    {
        ErrorLogger.Trace("MainWindow.OpenComparison enter");
        try
        {
            RootTabs.SelectedIndex = 1;
            ErrorLogger.Trace("MainWindow.OpenComparison tab switched to index 1");
        }
        catch (Exception ex)
        {
            ErrorLogger.Log(ex, "Comparison.OpenComparison.SetTabIndex");
            return;
        }

        Dispatcher.BeginInvoke(new Action(async () =>
        {
            ErrorLogger.Trace($"MainWindow.OpenComparison callback: SourceBox={CompareSourceBox is not null}, SlotSelector={SlotCountSelector is not null}, CardsList={CompareCardsList is not null}");
            try
            {
                if (CompareSourceBox is null)
                {
                    ErrorLogger.Log(new InvalidOperationException(
                        $"CompareSourceBox is null. SlotCountSelector: {SlotCountSelector is null}, CompareCardsList: {CompareCardsList is null}"),
                        "Comparison.OpenComparison.NullControls");
                    return;
                }
                CompareSourceBox.Text = sourceText;
                await RunComparison();
            }
            catch (Exception ex)
            {
                ErrorLogger.Log(ex, "Comparison.RunComparison");
            }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void ShowTranslation(TranslationPanelContent content)
    {
        _translation?.Cancel();
        RootTabs.SelectedIndex = 0;
        ShowDirection(null);
        ClearSyncFeedback();
        InputTextBox.Text = content.OriginalText;
        SetOutputText(content.TranslatedText);
        _lastTranslationText = content.TranslatedText;
        _pairSourceText = content.OriginalText.Trim();
        _pairTargetLanguage = _promptManager.BuildLanguageDirection(content.OriginalText).target;
        UpdateOutputEditState();
        SetTranslationStatus("MainPanel.Status.QuickResult", StatusDone, LocalizeBuiltInModelText(content.EngineName));
    }

    /// <summary>In a narrow window the translate button needs the room; its tooltip names the shortcut too.</summary>
    private void InputTextBox_SizeChanged(object sender, SizeChangedEventArgs e) =>
        TranslateShortcutBadge.Visibility = e.NewSize.Width < 380 ? Visibility.Collapsed : Visibility.Visible;

    private async void TranslateButton_Click(object sender, RoutedEventArgs e)
    {
        var text = InputTextBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;
        if (IsOutputModified && !ConfirmDiscardOutputEdits())
            return;

        var engineItem = EngineSelector.SelectedItem as ComboBoxItem;
        var engineId = engineItem?.Tag as string;

        using var cancellation = new CancellationTokenSource();
        _translation = cancellation;
        TranslateButton.IsEnabled = false;
        TranslateButtonText.Text = L("MainPanel.Status.Translating");
        UpdateOutputEditState();
        SetTranslationStatus("MainPanel.Status.Translating", StatusBusy, GetEngineDisplayName(engineId));

        try
        {
            var startedAt = DateTimeOffset.UtcNow;
            var request = _promptManager.CreateMainPanelTranslationRequest(text);
            ShowDirection(request.TargetLanguage);
            var isStreaming = false;
            var reveal = new StreamingReveal(
                show: partial =>
                {
                    if (cancellation.IsCancellationRequested)
                        return;
                    if (!isStreaming)
                        BeginStreamingOutput();
                    isStreaming = true;
                    SetOutputText(partial);
                },
                retrying: hasText =>
                {
                    if (cancellation.IsCancellationRequested)
                        return;
                    OutputTextBox.Opacity = hasText ? 0.45 : 1;
                    SetTranslationStatus("MainPanel.Status.Retrying", StatusBusy, GetEngineDisplayName(engineId));
                });
            var result = (await _translateService.TranslateWithOutcome(
                request, cancellation.Token, engineId, onProgress: reveal.Report)).Text;
            cancellation.Token.ThrowIfCancellationRequested();
            ClearSyncFeedback();
            SetOutputText(result);
            if (!reveal.HasShown)
                Motion.FadeIn(OutputTextBox);
            _lastTranslationText = result;
            _pairSourceText = text;
            _pairTargetLanguage = request.TargetLanguage;
            UpdateOutputEditState();
            var elapsedMs = (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds;
            SetTranslationStatus("MainPanel.Status.Completed", StatusDone, $"{GetEngineDisplayName(engineId)} · {elapsedMs:0} ms");
        }
        catch (Exception) when (cancellation.IsCancellationRequested)
        {
            // The panel was cleared or given another text meanwhile; it already shows that.
        }
        catch (Exception ex)
        {
            // Text that was already streamed stays, to be read or copied.
            SetTranslationStatus("MainPanel.Status.Failed", StatusFailed, GetEngineDisplayName(engineId), LocalizeError(ex));
        }
        finally
        {
            _translation = null;
            OutputTextBox.Opacity = 1;
            TranslateButton.IsEnabled = true;
            TranslateButtonText.SetResourceReference(TextBlock.TextProperty, LocalizationKeys.MainPanelTranslate);
            UpdateOutputEditState();
        }
    }

    /// <summary>The running translation; cancelled when the panel is cleared or shows another text.</summary>
    private CancellationTokenSource? _translation;

    /// <summary>Unfinished text belongs to no source yet, so it can be neither edited nor synced back.</summary>
    private void BeginStreamingOutput()
    {
        ForgetTranslationPair();
        UpdateOutputEditState();
    }

    // ── 编辑译文并同步回原文 ─────────────────────────────────

    private bool HasTranslationPair => !string.IsNullOrEmpty(_lastTranslationText);

    /// <summary>The translation box differs from what the current source was translated to.</summary>
    private bool IsOutputModified => HasTranslationPair && OutputTextBox.Text != _lastTranslationText;

    private void SetOutputText(string text)
    {
        _isUpdatingOutputText = true;
        try
        {
            // Appending keeps the scroll position and selection while a translation streams in.
            var shown = OutputTextBox.Text;
            if (shown.Length > 0 && text.StartsWith(shown, StringComparison.Ordinal))
                OutputTextBox.AppendText(text[shown.Length..]);
            else
                OutputTextBox.Text = text;
        }
        finally
        {
            _isUpdatingOutputText = false;
        }
    }

    private void ResetTranslationPair()
    {
        _translation?.Cancel();
        ForgetTranslationPair();
        UpdateOutputEditState();
    }

    private void ForgetTranslationPair()
    {
        ClearSyncFeedback();
        SetOutputText("");
        _lastTranslationText = "";
        _pairSourceText = "";
        _pairTargetLanguage = "";
        EditOutputToggle.IsChecked = false;
    }

    private void UpdateOutputEditState()
    {
        var modified = IsOutputModified;
        // A running translation replaces the text, and an edit made meanwhile with it.
        var isTranslating = _translation is not null;
        EditOutputToggle.IsEnabled = HasTranslationPair && !_isSyncingToSource && !isTranslating;
        OutputTextBox.IsReadOnly = EditOutputToggle.IsChecked != true || _isSyncingToSource || isTranslating;
        OutputModifiedChip.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
        SyncToSourceButton.Visibility = modified ? Visibility.Visible : Visibility.Collapsed;
        SyncToSourceButton.IsEnabled = modified && !_isSyncingToSource && !isTranslating;
        UndoSyncButton.Visibility = !modified && _syncUndo is not null ? Visibility.Visible : Visibility.Collapsed;
        CopyOutputButton.IsEnabled = !isTranslating && !string.IsNullOrWhiteSpace(OutputTextBox.Text);
    }

    private void EditOutputToggle_Changed(object sender, RoutedEventArgs e)
    {
        UpdateOutputEditState();
        if (EditOutputToggle.IsChecked == true)
        {
            OutputTextBox.Focus();
            OutputTextBox.CaretIndex = OutputTextBox.Text.Length;
        }
    }

    private void OutputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingOutputText)
            return;
        ClearSyncFeedback();
        UpdateOutputEditState();
    }

    private void OutputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && SyncToSourceButton.IsEnabled)
        {
            e.Handled = true;
            SyncToSourceButton_Click(SyncToSourceButton, new RoutedEventArgs());
        }
    }

    private bool ConfirmDiscardOutputEdits()
    {
        return MessageBox.Show(
            L("MainPanel.DiscardOutputEdits.Prompt"),
            L("MainPanel.DiscardOutputEdits.Title"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) == MessageBoxResult.Yes;
    }

    /// <summary>
    /// Updates the source so it matches the edited translation. Only the changed sentences or paragraphs
    /// are sent to the model (<see cref="SourceSyncPlan"/>); the rest of the source is kept as it is.
    /// </summary>
    private async void SyncToSourceButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsOutputModified || _isSyncingToSource)
            return;

        // The edit is synced against the pair it was made on; a source changed since then would be lost.
        if (InputTextBox.Text.Trim() != _pairSourceText)
        {
            SetTranslationStatus("MainPanel.Status.SyncSourceChanged", StatusFailed, "");
            return;
        }

        var engineId = (EngineSelector.SelectedItem as ComboBoxItem)?.Tag as string;
        var editedTranslation = OutputTextBox.Text;
        _isSyncingToSource = true;
        TranslateButton.IsEnabled = false;
        UpdateOutputEditState();
        SetTranslationStatus("MainPanel.Status.Syncing", StatusBusy, GetEngineDisplayName(engineId));

        try
        {
            var startedAt = DateTimeOffset.UtcNow;
            var result = await SourceSyncService.SyncAsync(
                _translateService, _promptManager,
                _pairSourceText, _lastTranslationText, editedTranslation,
                _pairTargetLanguage, engineId, CancellationToken.None);

            var previousPair = (_pairSourceText, _lastTranslationText);
            ReplaceInputKeepingUndo(result.Text);
            _pairSourceText = result.Text.Trim();
            _lastTranslationText = editedTranslation;
            _syncUndo = previousPair;
            ShowChangeHighlights(result.ChangedRanges);

            var elapsedMs = (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds;
            var meta = $"{GetEngineDisplayName(engineId)} · {elapsedMs:0} ms";
            if (result.ChangeCount == 0)
                SetTranslationStatus("MainPanel.Status.SyncedNoChange", StatusDone, meta);
            else
                SetTranslationStatus("MainPanel.Status.Synced", StatusDone, meta, result.ChangeCount);
        }
        catch (Exception ex)
        {
            SetTranslationStatus("MainPanel.Status.SyncFailed", StatusFailed, GetEngineDisplayName(engineId), LocalizeError(ex));
        }
        finally
        {
            _isSyncingToSource = false;
            TranslateButton.IsEnabled = true;
            UpdateOutputEditState();
        }
    }

    /// <summary>Assigning Text clears the undo stack; replacing the selection keeps Ctrl+Z back to the old source.</summary>
    private void ReplaceInputKeepingUndo(string text)
    {
        _isReplacingInputText = true;
        InputTextBox.BeginChange();
        try
        {
            InputTextBox.SelectAll();
            InputTextBox.SelectedText = text;
        }
        finally
        {
            InputTextBox.EndChange();
            _isReplacingInputText = false;
        }
        InputTextBox.Select(0, 0);
    }

    private void UndoSyncButton_Click(object sender, RoutedEventArgs e)
    {
        if (_syncUndo is not { } previous)
            return;

        ClearSyncFeedback();
        ReplaceInputKeepingUndo(previous.Source);
        _pairSourceText = previous.Source;
        _lastTranslationText = previous.Translation;
        // The edited translation stays, so the pair is "modified" again and can be synced once more.
        UpdateOutputEditState();
        SetTranslationStatus("MainPanel.Status.SyncUndone", StatusDone, "");
    }

    /// <summary>Shades what the sync changed in the source and scrolls the first change into view.</summary>
    private void ShowChangeHighlights(IReadOnlyList<SourceSyncRange> ranges)
    {
        if (ranges.Count == 0)
            return;

        if (_changeHighlight is null && AdornerLayer.GetAdornerLayer(InputTextBox) is { } layer)
        {
            _changeHighlight = new TextRangeHighlightAdorner(InputTextBox);
            layer.Add(_changeHighlight);
        }

        // Character geometry is only valid once the new text has been laid out.
        Dispatcher.BeginInvoke(() =>
        {
            var first = ranges[0].Start;
            InputTextBox.CaretIndex = first;
            InputTextBox.ScrollToLine(Math.Max(0, InputTextBox.GetLineIndexFromCharacterIndex(first)));
            _changeHighlight?.SetRanges(ranges);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ClearSyncFeedback()
    {
        _syncUndo = null;
        _changeHighlight?.Clear();
    }

    private void CopyInputButton_Click(object sender, RoutedEventArgs e)
    {
        var source = InputTextBox.Text;
        if (string.IsNullOrWhiteSpace(source))
            return;

        if (ClipboardWriter.TrySetText(source))
            SetTranslationStatus("MainPanel.Status.Copied", StatusDone, "");
        else
            SetTranslationStatus("MainPanel.Status.CopyFailed", StatusFailed, "");
    }

    private void ShowDirection(string? targetLanguage)
    {
        DirectionText.Text = string.IsNullOrWhiteSpace(targetLanguage) ? "" : $"→ {targetLanguage}";
        DirectionChip.Visibility = string.IsNullOrWhiteSpace(targetLanguage) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateInputCharCount();
        CopyInputButton.IsEnabled = !string.IsNullOrWhiteSpace(InputTextBox.Text);
        // Shading marks what the last sync changed; any edit by the user makes it stale.
        if (!_isReplacingInputText && (_syncUndo is not null || _changeHighlight?.HasRanges == true))
        {
            ClearSyncFeedback();
            UpdateOutputEditState();
        }
    }

    private void UpdateInputCharCount()
    {
        var length = InputTextBox.Text.Length;
        InputCharCountText.Text = length == 0 ? "" : _localization.Format("MainPanel.CharCount", length);
    }

    private void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && TranslateButton.IsEnabled)
        {
            e.Handled = true;
            TranslateButton_Click(TranslateButton, new RoutedEventArgs());
        }
    }

    private void CopyOutputButton_Click(object sender, RoutedEventArgs e)
    {
        var output = OutputTextBox.Text;
        if (string.IsNullOrWhiteSpace(output))
            return;

        if (ClipboardWriter.TrySetText(output))
            SetTranslationStatus("MainPanel.Status.Copied", StatusDone, "");
        else
            SetTranslationStatus("MainPanel.Status.CopyFailed", StatusFailed, "");
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        ShowDirection(null);
        InputTextBox.Clear();
        ResetTranslationPair();
        SetTranslationStatus("MainPanel.Status.Ready", StatusDone, "");
    }

    private void LoadSettings()
    {
        _isLoadingUiCulture = true;
        UiCultureComboBox.ItemsSource = UiCultureCatalog.All;
        UiCultureComboBox.SelectedValue = _localization.CurrentCulture.Name;
        _isLoadingUiCulture = false;

        PopulatePresetSelector();
        EngineListBox.ItemsSource = null;
        EngineListBox.ItemsSource = _config.Engines;

        HotkeyBox.Text = _config.Hotkey.ToggleTranslationMode;
        _pendingHotkey = _config.Hotkey.ToggleTranslationMode;
        BallStartEnabledBox.IsChecked = _config.Ball.StartEnabled;
        BallHideInFullscreenBox.IsChecked = _config.Ball.HideInFullscreen;
        LaunchAtStartupBox.IsChecked = _config.LaunchAtStartup;
        AutoCheckUpdatesBox.IsChecked = _config.Updates.AutoCheck;
        IncludePrereleaseBox.IsChecked = _config.Updates.IncludePrerelease ?? AppVersion.IsPrerelease;
        RefreshUpdateSection();

        ClipboardFallbackBox.IsChecked = _config.ClipboardFallback;
        RecentTranslationCacheBox.IsChecked = _config.RecentTranslationCacheEnabled;
        ExplainModeBox.IsChecked = _config.ExplainMode;

        FirstLanguageBox.Text = _config.FirstLanguage ?? "";
        SecondLanguageBox.Text = _config.SecondLanguage ?? "English";

        PopulateEngineSelectors();

        if (EngineListBox.Items.Count > 0)
            EngineListBox.SelectedIndex = 0;

        ResetTranslationPair();
        SetTranslationStatus("MainPanel.Status.Ready", StatusDone, "");
    }

    private void UiCultureComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUiCulture || UiCultureComboBox.SelectedValue is not string cultureName)
            return;

        var previousCulture = _localization.CurrentCulture.Name;
        try
        {
            _localization.ChangeCulture(cultureName);
            _config.UiCulture = cultureName;
            _configManager.SaveConfig(_config);
            SettingsStatusText.Text = L("Settings.UiLanguage.Applied");
        }
        catch
        {
            _isLoadingUiCulture = true;
            UiCultureComboBox.SelectedValue = previousCulture;
            _isLoadingUiCulture = false;
            SettingsStatusText.Text = L("Settings.UiLanguage.Failed");
        }
    }

    private void EngineListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EngineListBox.SelectedItem is EngineConfig eng)
        {
            EngineNameBox.Text = eng.Name;
            EngineIdBox.Text = eng.Id;
            EngineEndpointBox.Text = eng.Endpoint ?? "";
            EngineApiKeyBox.Text = eng.ApiKey ?? "";
            SetModelChoices(Array.Empty<string>(), eng.Model);
            EngineExtraBodyBox.Text = eng.ExtraBody ?? "";
            SelectMaxOutput(eng.MaxOutputTokens);
            SelectPresetWithoutApplying(GetPresetSelection(eng));
            SetEngineProbeStatus("", isError: false);
        }

        UpdateDeleteEngineButtonState();
    }

    private bool _isPresetSelectorChanging;
    private CancellationTokenSource? _engineProbeCts;

    private void PopulatePresetSelector()
    {
        _isPresetSelectorChanging = true;
        EnginePresetSelector.Items.Clear();
        var custom = new ComboBoxItem { Tag = ProviderPresets.CustomId };
        custom.SetResourceReference(ContentControl.ContentProperty, "Settings.Models.Preset.Custom");
        EnginePresetSelector.Items.Add(custom);
        foreach (var preset in ProviderPresets.All)
            EnginePresetSelector.Items.Add(new ComboBoxItem { Content = preset.DisplayName, Tag = preset.Id });
        _isPresetSelectorChanging = false;
    }

    private static string GetPresetSelection(EngineConfig engine) =>
        ProviderPresets.Resolve(engine)?.Id ?? ProviderPresets.CustomId;

    private void SelectPresetWithoutApplying(string presetId)
    {
        _isPresetSelectorChanging = true;
        EnginePresetSelector.SelectedItem = EnginePresetSelector.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is string tag && tag == presetId);
        _isPresetSelectorChanging = false;
    }

    private string SelectedPresetId =>
        EnginePresetSelector.SelectedItem is ComboBoxItem { Tag: string id } ? id : ProviderPresets.CustomId;

    private void EnginePresetSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isPresetSelectorChanging || ProviderPresets.Find(SelectedPresetId) is not { } preset)
            return;

        // Presets only fill the connection fields; their vendor-specific body defaults are applied at
        // request time, so the extra-body box stays reserved for the user's own overrides.
        EngineEndpointBox.Text = preset.Endpoint;
        SetModelChoices(Array.Empty<string>(), preset.DefaultModel);
        if (string.IsNullOrWhiteSpace(EngineNameBox.Text) || EngineNameBox.Text == "New Engine")
            EngineNameBox.Text = preset.DisplayName;
        SetEngineProbeStatus(
            string.IsNullOrWhiteSpace(preset.DefaultModel) ? L("Settings.Models.PickModelHint") : "",
            isError: false);
    }

    private void SetModelChoices(IReadOnlyList<string> models, string currentModel)
    {
        EngineModelBox.Items.Clear();
        foreach (var model in models)
            EngineModelBox.Items.Add(model);
        EngineModelBox.Text = currentModel;
    }

    private static readonly int[] MaxOutputChoices = [1024, 2048, 4096, 8192, 16384, 32768];

    /// <summary>A value written into the configuration file by hand is offered as well.</summary>
    private void SelectMaxOutput(int? configured)
    {
        var current = configured is > 0 ? configured.Value : TranslationTokenBudget.DefaultLimit;
        EngineMaxOutputSelector.ItemsSource = MaxOutputChoices.Append(current).Distinct().Order().ToList();
        EngineMaxOutputSelector.SelectedItem = current;
    }

    /// <summary>Null for the default, so that a later version can raise it.</summary>
    private int? SelectedMaxOutput =>
        EngineMaxOutputSelector.SelectedItem is int value && value != TranslationTokenBudget.DefaultLimit ? value : null;

    private EngineConfig BuildDraftEngineConfig()
    {
        var selected = EngineListBox.SelectedItem as EngineConfig;
        return new EngineConfig
        {
            Id = EngineIdBox.Text,
            Name = EngineNameBox.Text,
            Endpoint = string.IsNullOrWhiteSpace(EngineEndpointBox.Text) ? null : EngineEndpointBox.Text.Trim(),
            ApiKey = string.IsNullOrWhiteSpace(EngineApiKeyBox.Text) ? null : EngineApiKeyBox.Text.Trim(),
            Model = EngineModelBox.Text.Trim(),
            UseStructuredOutput = selected?.UseStructuredOutput ?? true,
            ProviderPreset = SelectedPresetId,
            ExtraBody = string.IsNullOrWhiteSpace(EngineExtraBodyBox.Text) ? null : EngineExtraBodyBox.Text.Trim(),
            MaxOutputTokens = SelectedMaxOutput
        };
    }

    private void SetEngineProbeStatus(string text, bool isError)
    {
        EngineProbeStatusText.Text = text;
        EngineProbeStatusText.Foreground = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter()
            .ConvertFromString(isError ? StatusFailed : StatusDone)!;
    }

    private CancellationToken RestartEngineProbe()
    {
        _engineProbeCts?.Cancel();
        _engineProbeCts?.Dispose();
        _engineProbeCts = new CancellationTokenSource();
        return _engineProbeCts.Token;
    }

    private async void FetchModels_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildDraftEngineConfig();
        var ct = RestartEngineProbe();
        FetchModelsButton.IsEnabled = false;
        SetEngineProbeStatus(L("Settings.Models.FetchingModels"), isError: false);
        try
        {
            var result = await EngineProbe.ListModelsAsync(draft, ct);
            var models = result.Models;
            SetModelChoices(models, EngineModelBox.Text);
            var status = _localization.Format("Settings.Models.FetchModelsDone", models.Count);
            SetEngineProbeStatus(ApplyCorrectedEndpoint(result.CorrectedEndpoint, status), isError: false);
            if (models.Count > 0)
                EngineModelBox.IsDropDownOpen = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            var message = ex is TaskCanceledException ? "Timeout" : ex.Message;
            SetEngineProbeStatus(_localization.Format("Settings.Models.FetchModelsFailed", message), isError: true);
        }
        finally
        {
            FetchModelsButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// The probe found the API only under "/v1" (a bare Ollama or llama.cpp host): put the working endpoint
    /// in the box, so "Apply" saves it, and say so next to the result.
    /// </summary>
    private string ApplyCorrectedEndpoint(string? correctedEndpoint, string status)
    {
        if (string.IsNullOrWhiteSpace(correctedEndpoint))
            return status;
        EngineEndpointBox.Text = correctedEndpoint;
        return status + " " + _localization.Format("Settings.Models.EndpointCorrected", correctedEndpoint);
    }

    private async void TestConnection_Click(object sender, RoutedEventArgs e)
    {
        var draft = BuildDraftEngineConfig();
        if (!OpenAIEngine.TryValidateExtraBody(draft.ExtraBody, out _))
        {
            SetEngineProbeStatus(L("Settings.Models.ExtraBody.Invalid"), isError: true);
            return;
        }

        var ct = RestartEngineProbe();
        TestConnectionButton.IsEnabled = false;
        SetEngineProbeStatus(L("Settings.Models.Testing"), isError: false);
        try
        {
            var result = await EngineProbe.TestConnectionAsync(draft, EngineFactory.CompatibilityStore, ct);
            if (result.Success)
                SetEngineProbeStatus(ApplyCorrectedEndpoint(
                    result.CorrectedEndpoint,
                    _localization.Format("Settings.Models.TestSucceeded", result.ElapsedMs)), isError: false);
            else
                SetEngineProbeStatus(_localization.Format("Settings.Models.TestFailed", result.Error), isError: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void AddEngine_Click(object sender, RoutedEventArgs e)
    {
        ApplySelectedEngineDraft();
        var eng = new EngineConfig
        {
            Id = "new-engine",
            Name = "New Engine",
            Model = "",
            IsLocal = false
        };
        _config.Engines.Add(eng);
        RefreshEngineList();
        PopulateEngineSelectors();
        EngineListBox.SelectedItem = eng;
    }

    private void DeleteEngine_Click(object sender, RoutedEventArgs e)
    {
        if (EngineListBox.SelectedItem is not EngineConfig selectedEngine || _config.Engines.Count <= 1)
            return;

        var confirmation = MessageBox.Show(
            _localization.Format("Settings.Models.DeletePrompt", selectedEngine.Name),
            L("Settings.Models.Delete"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes)
            return;

        if (DefaultEngineSelector.SelectedItem is ComboBoxItem defaultItem && defaultItem.Tag is string defaultEngineId)
            _config.DefaultEngine = defaultEngineId;

        var selectedIndex = EngineListBox.SelectedIndex;
        if (!ModelConfigurationEditor.TryDeleteEngine(_config, selectedEngine))
            return;

        RefreshEngineList();
        PopulateEngineSelectors();
        EngineListBox.SelectedIndex = Math.Min(selectedIndex, _config.Engines.Count - 1);
        UpdateDeleteEngineButtonState();
    }

    private void UpdateDeleteEngineButtonState()
    {
        DeleteEngineButton.IsEnabled = EngineListBox.SelectedItem is EngineConfig && _config.Engines.Count > 1;
    }

    private void ApplySelectedEngineDraft()
    {
        if (EngineListBox.SelectedItem is EngineConfig eng)
        {
            eng.Name = EngineNameBox.Text;
            eng.Id = EngineIdBox.Text;
            eng.Endpoint = string.IsNullOrWhiteSpace(EngineEndpointBox.Text) ? null : EngineEndpointBox.Text;
            eng.ApiKey = string.IsNullOrWhiteSpace(EngineApiKeyBox.Text) ? null : EngineApiKeyBox.Text;
            eng.Model = EngineModelBox.Text;
            eng.ProviderPreset = SelectedPresetId;
            eng.ExtraBody = string.IsNullOrWhiteSpace(EngineExtraBodyBox.Text) ? null : EngineExtraBodyBox.Text.Trim();
            eng.MaxOutputTokens = SelectedMaxOutput;
        }
    }

    private void HotkeyBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HotkeyBox.Focus();
        e.Handled = true;
    }

    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        HotkeyStatusText.Text = L("Settings.Hotkey.Recording");
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        CaptureHotkey(e, HotkeyBox, HotkeyStatusText, value => _pendingHotkey = value);
    }

    private void CaptureHotkey(KeyEventArgs e, TextBox targetBox, TextBlock statusText, Action<string> setPendingHotkey)
    {
        var mainKey = e.Key == Key.System ? e.SystemKey : e.Key;
        if (mainKey is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
            or Key.ImeProcessed or Key.DeadCharProcessed)
        {
            statusText.Text = L("Settings.Hotkey.MainKeyRequired");
            return;
        }

        var modifiers = Keyboard.Modifiers;
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) == 0)
        {
            statusText.Text = L("Settings.Hotkey.ModifierRequired");
            return;
        }

        var hotkey = FormatHotkey(modifiers, mainKey);
        if (!HotkeyService.TryParseHotkey(hotkey, out _, out _))
        {
            statusText.Text = L("Settings.Hotkey.Unrecognized");
            return;
        }

        setPendingHotkey(hotkey);
        targetBox.Text = hotkey;
        statusText.Text = L("Settings.Hotkey.Recorded");
    }

    private static string FormatHotkey(ModifierKeys modifiers, Key key)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control))
            parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Shift))
            parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Alt))
            parts.Add("Alt");

        parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    private void SaveAllSettings_Click(object sender, RoutedEventArgs e)
    {
        ApplySelectedEngineDraft();

        var invalidExtraBody = _config.Engines.FirstOrDefault(engine =>
            !OpenAIEngine.TryValidateExtraBody(engine.ExtraBody, out _));
        if (invalidExtraBody is not null)
        {
            EngineListBox.SelectedItem = invalidExtraBody;
            SetEngineProbeStatus(L("Settings.Models.ExtraBody.Invalid"), isError: true);
            SettingsStatusText.Text = L("Settings.Models.ExtraBody.Invalid");
            return;
        }

        _config.Ball.StartEnabled = BallStartEnabledBox.IsChecked == true;
        _config.Ball.HideInFullscreen = BallHideInFullscreenBox.IsChecked == true;
        _config.LaunchAtStartup = LaunchAtStartupBox.IsChecked == true;
        _config.Updates.AutoCheck = AutoCheckUpdatesBox.IsChecked == true;
        // Stored only when it differs from the build's own default, so a stable build installed over a
        // release candidate does not keep receiving release candidates by accident.
        var includePrerelease = IncludePrereleaseBox.IsChecked == true;
        _config.Updates.IncludePrerelease = includePrerelease == AppVersion.IsPrerelease ? null : includePrerelease;

        if (DefaultEngineSelector.SelectedItem is ComboBoxItem engineItem && engineItem.Tag is string engineId)
            _config.DefaultEngine = engineId;
        EnsureDefaultEngineExists();

        if (!HotkeyService.TryParseHotkey(_pendingHotkey, out _, out _))
        {
            HotkeyStatusText.Text = L("Settings.Hotkey.Invalid");
            SettingsStatusText.Text = L("Settings.Hotkey.Invalid");
            return;
        }

        _config.Hotkey.ToggleTranslationMode = _pendingHotkey;
        _config.ClipboardFallback = ClipboardFallbackBox.IsChecked == true;
        _config.RecentTranslationCacheEnabled = RecentTranslationCacheBox.IsChecked == true;
        _config.ExplainMode = ExplainModeBox.IsChecked == true;
        _config.FirstLanguage = FirstLanguageBox.Text.Trim();
        _config.SecondLanguage = SecondLanguageBox.Text.Trim();
        _promptManager.FirstLanguage = _config.FirstLanguage;
        _promptManager.SecondLanguage = _config.SecondLanguage;

        if (SettingsApplying != null && !SettingsApplying.Invoke(_config))
        {
            HotkeyStatusText.Text = L("Settings.Hotkey.Conflict");
            SettingsStatusText.Text = L("Settings.Hotkey.Conflict");
            return;
        }

        _configManager.SaveConfig(_config);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranslationModeHotkey)));

        RegisterChangedEngines();
        _translateService.SetDefaultEngine(_config.DefaultEngine);

        RefreshEngineList();
        PopulateEngineSelectors();
        PopulateComparisonEngineItems();
        PopulateSlotCountSelector();
        SettingsStatusText.Text = L("Settings.Applied");
    }

    private string L(string key) => _localization.Get(key);

    private string LocalizeError(Exception exception) => exception switch
    {
        TranslationValidationException validation => L(validation.MessageCode),
        _ => exception.Message
    };

    private void RegisterChangedEngines()
    {
        var configuredEngineIds = _config.Engines.Select(e => e.Id).ToList();
        _translateService.RetainOnlyEngines(configuredEngineIds);
        foreach (var id in _appliedEngineSignatures.Keys.Except(configuredEngineIds).ToList())
            _appliedEngineSignatures.Remove(id);

        foreach (var engConfig in _config.Engines)
        {
            var signature = BuildEngineSignature(engConfig);
            if (_appliedEngineSignatures.TryGetValue(engConfig.Id, out var appliedSignature) &&
                appliedSignature == signature)
            {
                continue;
            }

            _translateService.RegisterEngine(EngineFactory.Create(engConfig));
            _appliedEngineSignatures[engConfig.Id] = signature;
        }
    }

    private void RefreshAppliedEngineSignatures()
    {
        _appliedEngineSignatures.Clear();
        foreach (var engConfig in _config.Engines)
            _appliedEngineSignatures[engConfig.Id] = BuildEngineSignature(engConfig);
    }

    private static string BuildEngineSignature(EngineConfig config)
    {
        return string.Join('\u001f',
            config.Id,
            config.Name,
            config.Endpoint ?? "",
            config.ApiKey ?? "",
            config.Model,
            config.UseStructuredOutput ? "structured" : "plain",
            config.ProviderPreset ?? "",
            config.ExtraBody ?? "",
            config.MaxOutputTokens?.ToString() ?? "");
    }

    private void RefreshEngineList()
    {
        var selected = EngineListBox.SelectedItem;
        EngineListBox.ItemsSource = null;
        EngineListBox.ItemsSource = _config.Engines;
        if (selected is EngineConfig selectedEngine && _config.Engines.Contains(selectedEngine))
            EngineListBox.SelectedItem = selectedEngine;
    }

    private void PopulateEngineSelectors()
    {
        EnsureDefaultEngineExists();
        PopulateEngineSelector(EngineSelector, _config.DefaultEngine);
        PopulateEngineSelector(DefaultEngineSelector, _config.DefaultEngine);
    }

    private void EnsureDefaultEngineExists()
    {
        if (_config.Engines.Any(e => e.Id == _config.DefaultEngine))
            return;

        _config.DefaultEngine = _config.Engines.FirstOrDefault()?.Id ?? "";
    }

    private void PopulateEngineSelector(ComboBox selector, string selectedEngineId)
    {
        selector.Items.Clear();
        foreach (var eng in _config.Engines)
            selector.Items.Add(new ComboBoxItem { Content = GetConfiguredEngineDisplayName(eng), Tag = eng.Id });

        for (var i = 0; i < selector.Items.Count; i++)
        {
            if (selector.Items[i] is ComboBoxItem item && item.Tag is string tag && tag == selectedEngineId)
            {
                selector.SelectedIndex = i;
                return;
            }
        }

        if (selector.Items.Count > 0)
            selector.SelectedIndex = 0;
    }

    private string GetEngineDisplayName(string? engineId)
    {
        var id = string.IsNullOrWhiteSpace(engineId) ? _translateService.DefaultEngineId : engineId;
        var configured = _config.Engines.FirstOrDefault(engine => engine.Id == id);
        return configured is null ? id : $"{GetConfiguredEngineDisplayName(configured)} ({id})";
    }

    private string GetConfiguredEngineDisplayName(EngineConfig engine) =>
        EngineDisplayName.Get(engine, L);

    private string LocalizeBuiltInModelText(string text)
    {
        var ollama = _config.Engines.FirstOrDefault(engine =>
            engine.Id.Equals("ollama", StringComparison.OrdinalIgnoreCase));
        return ollama is null
            ? text
            : EngineDisplayName.ReplaceBuiltInNames(text, GetConfiguredEngineDisplayName(ollama));
    }

    #region Comparison

    private async Task RunComparison()
    {
        ErrorLogger.Trace("MainWindow.RunComparison enter");
        if (_isComparing) return;
        if (CompareSourceBox is null || _comparisonSlots.Count < 2)
        {
            ErrorLogger.Trace($"RunComparison: SourceBox null={CompareSourceBox is null}, slots={_comparisonSlots.Count}");
            return;
        }
        _isComparing = true;
        CompareStartButton.IsEnabled = false;
        _comparisonCts?.Cancel();
        _comparisonCts = new CancellationTokenSource();

        _comparisonSession.SourceText = CompareSourceBox.Text;

        // Simply reset state on existing slots — don't touch EngineId
        foreach (var slot in _comparisonSlots)
        {
            if (string.IsNullOrEmpty(slot.EngineId)) continue;
            slot.State = ComparisonSlotState.Translating;
            slot.TranslatedText = null;
            slot.ErrorMessage = null;
        }
        _comparisonSession.Slots = _comparisonSlots.ToList();

        RefreshComparisonUi();
        ErrorLogger.Trace($"RunComparison: before CompareAsync, {_comparisonSession.Slots.Count} slots");
        var request = _promptManager.CreateQuickTranslationRequest(_comparisonSession.SourceText);
        try
        {
            await _translateService.CompareAsync(_comparisonSession, request, _comparisonCts.Token);
        }
        finally
        {
            _isComparing = false;
            CompareStartButton.IsEnabled = true;
        }
        ErrorLogger.Trace($"RunComparison: CompareAsync done");
        RefreshComparisonUi();
        SaveComparisonConfig();
    }

    private void RefreshComparisonUi()
    {
        PopulateSlotCountSelector();
        ShowLastRun();
    }

    private void PopulateSlotCountSelector()
    {
        if (SlotCountSelector is null) return;
        SlotCountSelector.SelectionChanged -= SlotCountSelector_SelectionChanged;
        var engineCount = _translateService.GetRegisteredEngines().Count;
        var current = SlotCountSelector.SelectedIndex;
        SlotCountSelector.Items.Clear();
        for (var i = 2; i <= engineCount; i++)
            SlotCountSelector.Items.Add(i.ToString());
        if (current >= 0 && current < SlotCountSelector.Items.Count)
            SlotCountSelector.SelectedIndex = current;
        else if (SlotCountSelector.Items.Count > 0)
            SlotCountSelector.SelectedIndex = 0;
        SlotCountSelector.SelectionChanged += SlotCountSelector_SelectionChanged;
    }

    private void PopulateComparisonEngineItems()
    {
        _comparisonEngineItems.Clear();
        foreach (var eng in _translateService.GetRegisteredEngines())
            _comparisonEngineItems.Add(new ComparisonEngineItem
            {
                Id = eng.ProviderId,
                DisplayName = $"{eng.Name} ({EngineStatusTextConverter.ShortModelName(eng.ModelId)})"
            });
    }

    private void ShowLastRun() => LastRunLabel.Text = _comparisonSession.LastRunAt is { } at
        ? string.Format(L("Compare.LastRun"), at.ToLocalTime().ToString("t", CultureInfo.CurrentUICulture))
        : "";

    private void SlotCountSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_comparisonSlots.Count == 0) return;
        if (e.AddedItems.Count == 0) return;
        var newCount = SlotCountSelector.SelectedIndex + 2;
        _isCompareEngineSelectorChanging = true;
        var rememberedEngineIds = _config.Comparison.EngineIds;
        while (_comparisonSlots.Count < newCount)
        {
            var i = _comparisonSlots.Count;
            var engine = i < rememberedEngineIds.Count
                ? _comparisonEngineItems.FirstOrDefault(item => item.Id == rememberedEngineIds[i])
                : null;
            engine ??= _comparisonEngineItems[i % _comparisonEngineItems.Count];
            _comparisonSlots.Add(new ComparisonSlot
            {
                EngineId = engine.Id,
                EngineName = engine.DisplayName
            });
        }
        while (_comparisonSlots.Count > newCount)
            _comparisonSlots.RemoveAt(_comparisonSlots.Count - 1);
        _comparisonSession.Slots = _comparisonSlots.ToList();
        _isCompareEngineSelectorChanging = false;
        RefreshComparisonUi();
    }

    private async void CompareStartButton_Click(object sender, RoutedEventArgs e)
    {
        await RunComparison();
    }

    private void CompareCopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ComparisonSlot slot } && !string.IsNullOrWhiteSpace(slot.TranslatedText))
        {
            ClipboardWriter.TrySetText(slot.TranslatedText);
        }
    }

    private async void CompareRetryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ComparisonSlot slot })
        {
            var retryRequest = _promptManager.CreateQuickTranslationRequest(_comparisonSession.SourceText);
            await _translateService.RetrySlotAsync(slot, retryRequest);
            RefreshComparisonUi();
        }
    }

    private async void CompareEngineSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isCompareEngineSelectorChanging) return;
        if (e.AddedItems.Count == 0) return;
        if (sender is ComboBox { DataContext: ComparisonSlot slot, SelectedValue: string engineId }
            && !string.IsNullOrEmpty(engineId))
        {
            var oldEngineId = slot.EngineId;
            slot.EngineId = engineId;
            ErrorLogger.Trace($"CompareEngineSelector: slot switched from {oldEngineId} to {engineId}");
            if (_comparisonSession.SourceText.Length == 0) return;
            var retryRequest = _promptManager.CreateQuickTranslationRequest(_comparisonSession.SourceText);
            await _translateService.RetrySlotAsync(slot, retryRequest);
            ShowLastRun();
        }
    }

    private const double CompareSideBySideWidth = 900;

    private void CompareContent_SizeChanged(object sender, SizeChangedEventArgs e) =>
        ArrangeCompareContent(e.NewSize.Width, e.NewSize.Height);

    /// <summary>
    /// Wide window: source on the left. Narrow window: source on top with the start button in its heading, so the
    /// cards get the whole width and can still be read side by side.
    /// </summary>
    private void ArrangeCompareContent(double width, double height)
    {
        var onTop = width < CompareSideBySideWidth;

        CompareSourceColumn.Width = new GridLength(onTop ? 0 : Math.Clamp(width * 0.24, 240, 360));
        CompareSourceRow.Height = new GridLength(onTop ? Math.Clamp(height * 0.26, 112, 220) : 0);

        Grid.SetColumnSpan(CompareSourcePanel, onTop ? 2 : 1);
        Grid.SetRowSpan(CompareSourcePanel, onTop ? 1 : 2);
        CompareSourcePanel.Margin = onTop ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 12, 0);
        CompareSourcePanel.Padding = onTop ? new Thickness(14, 8, 8, 8) : new Thickness(14);

        Grid.SetColumn(CompareCardsScroller, onTop ? 0 : 1);
        Grid.SetColumnSpan(CompareCardsScroller, onTop ? 2 : 1);
        Grid.SetRow(CompareCardsScroller, onTop ? 1 : 0);
        Grid.SetRowSpan(CompareCardsScroller, onTop ? 1 : 2);

        Grid.SetRow(CompareStartButton, onTop ? 0 : 2);
        CompareStartButton.HorizontalAlignment = onTop ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        CompareStartButton.Margin = new Thickness(0, onTop ? 0 : 12, 0, 0);
    }

    private void RestoreComparisonSlots()
    {
        if (_comparisonEngineItems.Count < 2) return;
        var config = _config.Comparison;
        // Always open with two cards: they fit the default window. Engines chosen for further cards are still
        // remembered in config.EngineIds and come back when the user adds cards.
        const int count = 2;
        _isCompareEngineSelectorChanging = true;
        _comparisonSlots.Clear();
        for (var i = 0; i < count; i++)
        {
            string engineId;
            if (i < config.EngineIds.Count && _comparisonEngineItems.Any(e => e.Id == config.EngineIds[i]))
                engineId = config.EngineIds[i];
            else
                engineId = _comparisonEngineItems[i % _comparisonEngineItems.Count].Id;

            _comparisonSlots.Add(new ComparisonSlot
            {
                EngineId = engineId,
                EngineName = _comparisonEngineItems.First(e => e.Id == engineId).DisplayName
            });
        }
        _isCompareEngineSelectorChanging = false;
        SlotCountSelector.SelectedIndex = count - 2;
    }

    private void SaveComparisonConfig()
    {
        _config.Comparison.SlotCount = _comparisonSlots.Count;
        // Keep engines remembered for cards beyond the current count, so adding cards back restores them.
        var engineIds = _comparisonSlots.Select(s => s.EngineId).ToList();
        engineIds.AddRange(_config.Comparison.EngineIds.Skip(engineIds.Count));
        _config.Comparison.EngineIds = engineIds;
        _configManager.SaveConfig(_config);
    }

    #endregion

    private void OnCultureChanged(object? sender, EventArgs e) => RefreshLocalizedRuntimeText();

    private void RefreshLocalizedRuntimeText()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TranslationModeLabel)));
        UpdateInputCharCount();
        StatusText.Text = _localization.Format(_translationStatusKey, _translationStatusArguments);
        TranslationMetaText.Text = LocalizeBuiltInModelText(TranslationMetaText.Text);
        HotkeyStatusText.Text = L("Settings.Hotkey.Hint");
        // The idle label follows its DynamicResource. Replacing the button's Content here dropped the
        // "Ctrl Enter" badge and left later label changes invisible.
        if (!TranslateButton.IsEnabled && _translationStatusKey is "MainPanel.Status.Translating" or "MainPanel.Status.Retrying")
            TranslateButtonText.Text = L("MainPanel.Status.Translating");
        RefreshEngineList();
        PopulateEngineSelectors();
        ShowLastRun();
        CompareCardsList.Items.Refresh();
    }

    private void SetTranslationStatus(string key, string color, string meta, params object?[] arguments)
    {
        _translationStatusKey = key;
        _translationStatusArguments = arguments;
        StatusText.Text = _localization.Format(key, arguments);
        TranslationMetaText.Text = meta;
        Motion.SetFill(StatusDot, (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color)!);
        Motion.SetPulse(StatusDot, color == StatusBusy);
    }

    /// <summary>A mode rather than a preference: it switches at once, like the same item in the ball's menu.</summary>
    private void ExplainModeBox_Changed(object sender, RoutedEventArgs e)
    {
        // Equal when the settings were just loaded or the ball's menu made the change.
        var enabled = ExplainModeBox.IsChecked == true;
        if (enabled != _config.ExplainMode)
            ExplainModeToggled?.Invoke(this, enabled);
    }

    /// <summary>Explain mode was switched, here or in the ball's menu; keep the settings page in step.</summary>
    public void SetExplainMode(bool enabled)
    {
        _config.ExplainMode = enabled;
        ExplainModeBox.IsChecked = enabled;
    }

    // ── 关于与更新 ───────────────────────────────────────────

    private void OnUpdateStateChanged(object? sender, EventArgs e) => RefreshUpdateSection();

    private void RefreshUpdateSection()
    {
        AppVersionText.Text = _localization.Format("Settings.About.Version", AppVersion.Display);
        var service = _updateService;
        UpdateStatusText.Text = service.State switch
        {
            AppUpdateState.Unsupported => L("Settings.Update.Unsupported"),
            AppUpdateState.Checking => L("Settings.Update.Checking"),
            AppUpdateState.UpToDate => L("Settings.Update.UpToDate"),
            AppUpdateState.Downloading => _localization.Format("Settings.Update.Downloading", service.AvailableVersion, service.DownloadProgress),
            AppUpdateState.Ready => _localization.Format("Settings.Update.Ready", service.AvailableVersion),
            AppUpdateState.Failed => _localization.Format("Settings.Update.Failed", service.Error),
            _ => L("Settings.Update.Idle")
        };
        CheckUpdateButton.IsEnabled = service.IsSupported &&
            service.State is not (AppUpdateState.Checking or AppUpdateState.Downloading or AppUpdateState.Ready);
        RestartToUpdateButton.Visibility = service.State == AppUpdateState.Ready ? Visibility.Visible : Visibility.Collapsed;
        AutoCheckUpdatesBox.IsEnabled = service.IsSupported;
        IncludePrereleaseBox.IsEnabled = service.IsSupported;
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e) =>
        await _updateService.CheckAsync(userInitiated: true);

    private void RestartToUpdateButton_Click(object sender, RoutedEventArgs e) =>
        RestartToUpdateRequested?.Invoke(this, EventArgs.Empty);

    protected override void OnClosed(EventArgs e)
    {
        _updateService.StateChanged -= OnUpdateStateChanged;
        _localization.CultureChanged -= OnCultureChanged;
        base.OnClosed(e);
    }
}
