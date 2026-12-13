using System.Windows.Threading;
using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Velopack;
using Velopack.Sources;

namespace FlowLing.App;

public enum AppUpdateState
{
    /// <summary>Not an installed copy (development build or portable folder): no automatic updates.</summary>
    Unsupported,
    Idle,
    Checking,
    UpToDate,
    Downloading,
    /// <summary>Downloaded; applied on restart (Velopack also applies it on the next normal start).</summary>
    Ready,
    Failed
}

/// <summary>
/// Checks GitHub Releases for a newer FlowLing through Velopack, downloads it in the background and
/// restarts into it on request. All members are used on the UI thread.
/// </summary>
public sealed class AppUpdateService : IDisposable
{
    public const string RepositoryUrl = "https://github.com/CalledDirtyPill/FlowLing";
    public const string ReleasesUrl = RepositoryUrl + "/releases";
    private static readonly TimeSpan FirstCheckDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly DispatcherTimer _timer = new();
    private UpdateConfig _config;
    private UpdateManager _manager;
    private bool _includePrerelease;
    private UpdateInfo? _update;
    private bool _busy;

    public AppUpdateService(UpdateConfig config)
    {
        _config = config;
        _includePrerelease = IncludePrerelease(config);
        _manager = CreateManager(_includePrerelease);
        State = _manager.IsInstalled ? AppUpdateState.Idle : AppUpdateState.Unsupported;
        if (_manager.IsInstalled && _manager.UpdatePendingRestart is { } pending)
        {
            AvailableVersion = pending.Version.ToString();
            State = AppUpdateState.Ready;
        }

        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckInterval;
            await CheckAsync(userInitiated: false);
        };
    }

    /// <summary>Raised on the UI thread whenever <see cref="State"/> or its details change.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised when a background check has downloaded a new version, for the tray notification.</summary>
    public event EventHandler? UpdateReadyInBackground;

    public AppUpdateState State { get; private set; }
    public string? AvailableVersion { get; private set; }
    public int DownloadProgress { get; private set; }
    public string? Error { get; private set; }
    public bool IsSupported => _manager.IsInstalled;

    public void Start() => RestartTimer();

    public void Configure(UpdateConfig config)
    {
        _config = config;
        var includePrerelease = IncludePrerelease(config);
        if (includePrerelease != _includePrerelease && !_busy)
        {
            _includePrerelease = includePrerelease;
            _manager = CreateManager(includePrerelease);
        }

        RestartTimer();
    }

    /// <summary>Checks and, when a newer version exists, downloads it. Never throws.</summary>
    public async Task CheckAsync(bool userInitiated)
    {
        if (!IsSupported || _busy || State == AppUpdateState.Ready)
            return;

        _busy = true;
        Error = null;
        SetState(AppUpdateState.Checking);
        try
        {
            _update = await _manager.CheckForUpdatesAsync();
            if (_update is null)
            {
                ErrorLogger.Trace($"AppUpdateService: {AppVersion.Display} is up to date (pre-releases: {_includePrerelease}).");
                SetState(AppUpdateState.UpToDate);
                return;
            }

            AvailableVersion = _update.TargetFullRelease.Version.ToString();
            ErrorLogger.Trace($"AppUpdateService: downloading {AvailableVersion} (from {AppVersion.Display}).");
            DownloadProgress = 0;
            SetState(AppUpdateState.Downloading);
            await _manager.DownloadUpdatesAsync(_update, progress =>
            {
                // Velopack reports from a worker thread.
                _timer.Dispatcher.BeginInvoke(() =>
                {
                    DownloadProgress = progress;
                    StateChanged?.Invoke(this, EventArgs.Empty);
                });
            });
            SetState(AppUpdateState.Ready);
            if (!userInitiated)
                UpdateReadyInBackground?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            ErrorLogger.Trace($"AppUpdateService: update check failed: {ex.Message}");
            Error = ex.Message;
            SetState(AppUpdateState.Failed);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// Hands the downloaded update to Velopack's updater, which waits for this process to exit, applies it
    /// and starts the new version. The caller shuts the app down normally afterwards, so UIA workers,
    /// hotkeys and the tray icon are cleaned up as on any exit.
    /// </summary>
    public bool PrepareRestartToApply()
    {
        var asset = _update?.TargetFullRelease ?? _manager.UpdatePendingRestart;
        if (asset is null)
            return false;

        _manager.WaitExitThenApplyUpdates(asset, silent: false, restart: true, restartArgs: []);
        return true;
    }

    public void Dispose() => _timer.Stop();

    private void RestartTimer()
    {
        _timer.Stop();
        if (!IsSupported || !_config.AutoCheck)
            return;

        _timer.Interval = FirstCheckDelay;
        _timer.Start();
    }

    private void SetState(AppUpdateState state)
    {
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IncludePrerelease(UpdateConfig config) => config.IncludePrerelease ?? AppVersion.IsPrerelease;

    private static UpdateManager CreateManager(bool includePrerelease) =>
        new(new GithubSource(RepositoryUrl, accessToken: null, prerelease: includePrerelease));
}
