using FlowLing.Core.Services;

namespace FlowLing.App;

/// <summary>
/// Decides when a translation that is still being written is worth showing. An answer complete within a
/// moment of its first words appears in one piece, as a short sentence always does; a longer wait shows the
/// text as it grows. Going by time instead of length suits fast and slow models alike.
/// </summary>
/// <param name="show">Shows everything received so far.</param>
/// <param name="retrying">The first answer failed the checks; true when it is already on screen.</param>
internal sealed class StreamingReveal(Action<string> show, Action<bool> retrying, TimeProvider? time = null)
{
    internal static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(300);
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long? _firstTextAt;
    private long _shownAt;
    private bool _isRetry;
    private bool _keepFirstAnswer;

    public bool HasShown { get; private set; }

    public void Report(TranslationProgress progress)
    {
        if (progress.IsRetry && !_isRetry)
        {
            _isRetry = true;
            // Text on screen stays until the second answer is complete, instead of starting over.
            _keepFirstAnswer = HasShown;
            retrying(HasShown);
        }

        if (progress.Text.Length == 0 || _keepFirstAnswer)
            return;

        _firstTextAt ??= _time.GetTimestamp();
        if (_time.GetElapsedTime(_firstTextAt.Value) < Delay ||
            (HasShown && _time.GetElapsedTime(_shownAt) < Interval))
            return;

        HasShown = true;
        _shownAt = _time.GetTimestamp();
        show(progress.Text);
    }
}
