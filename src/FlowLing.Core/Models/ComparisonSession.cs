using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FlowLing.Core.Models;

public class ComparisonSession
{
    public string SourceText { get; set; } = "";
    public List<ComparisonSlot> Slots { get; set; } = new();
    public DateTimeOffset? LastRunAt { get; set; }
}

public class ComparisonSlot : INotifyPropertyChanged
{
    private ComparisonSlotState _state;
    private string? _translatedText;
    private string? _errorMessage;
    private long _elapsedMs;
    private string? _engineName;
    private string? _modelId;
    private string _engineId = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string EngineId
    {
        get => _engineId;
        set => SetField(ref _engineId, value);
    }

    public ComparisonSlotState State
    {
        get => _state;
        set
        {
            if (SetField(ref _state, value))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(DisplayText));
            }
        }
    }

    public string? TranslatedText
    {
        get => _translatedText;
        set
        {
            if (SetField(ref _translatedText, value))
                OnPropertyChanged(nameof(DisplayText));
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetField(ref _errorMessage, value))
                OnPropertyChanged(nameof(DisplayText));
        }
    }

    public long ElapsedMs
    {
        get => _elapsedMs;
        set
        {
            if (SetField(ref _elapsedMs, value))
                OnPropertyChanged(nameof(StatusText));
        }
    }

    public string? EngineName
    {
        get => _engineName;
        set => SetField(ref _engineName, value);
    }

    public string? ModelId
    {
        get => _modelId;
        set => SetField(ref _modelId, value);
    }

    public string StatusText => State switch
    {
        ComparisonSlotState.Translating => "翻译中...",
        ComparisonSlotState.Completed => ElapsedMs > 0 ? $"完成 · {ElapsedMs / 1000.0:F1}s" : "完成",
        ComparisonSlotState.Error => "错误",
        _ => ""
    };

    public string DisplayText =>
        TranslatedText
        ?? (State == ComparisonSlotState.Error ? ErrorMessage ?? "未知错误" : "");

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum ComparisonSlotState
{
    Idle,
    Translating,
    Completed,
    Error
}

/// <summary>
/// Lightweight view-model for the engine selector combo in comparison cards.
/// </summary>
public class ComparisonEngineItem
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";

    public override string ToString() => DisplayName;
}
