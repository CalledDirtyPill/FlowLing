using System.Diagnostics;
using System.IO;
using System.Text;

namespace FlowLing.Core.Services;

public sealed class UiaWorkerClient : IDisposable
{
    private readonly string _executablePath;
    private readonly string _arguments;
    private readonly string _role;
    private readonly bool _requiresDedicatedWorkerFile;
    private readonly TimeSpan _idleLifetime;
    private readonly TimeSpan _timeoutCooldown;
    private readonly TimeSpan _maxTimeoutCooldown;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _process;
    private System.Threading.Timer? _idleTimer;
    private DateTimeOffset _lastUsed = DateTimeOffset.MinValue;
    private DateTimeOffset _timeoutCooldownUntil = DateTimeOffset.MinValue;
    private long _lastTimedOutHwnd;
    private int _consecutiveTimeouts;
    private int _processStartCount;
    private int _timeoutCount;
    private int _cooldownSkipCount;
    private long _requestCount;
    private long _retiredProcessCpuMs;
    private bool _disposed;

    public UiaWorkerClient(
        string? executablePath = null,
        string arguments = "",
        TimeSpan? idleLifetime = null,
        TimeSpan? timeoutCooldown = null,
        TimeSpan? maxTimeoutCooldown = null,
        string role = "")
    {
        _role = role;
        _requiresDedicatedWorkerFile = string.IsNullOrWhiteSpace(executablePath);
        _executablePath = _requiresDedicatedWorkerFile ? ResolveWorkerPath(role) : executablePath!;
        _arguments = arguments;
        _idleLifetime = idleLifetime ?? TimeSpan.FromHours(8);
        _timeoutCooldown = timeoutCooldown ?? TimeSpan.FromSeconds(3);
        _maxTimeoutCooldown = maxTimeoutCooldown ?? TimeSpan.FromMinutes(1);
    }

    public int ProcessStartCount => Volatile.Read(ref _processStartCount);
    public int TimeoutCount => Volatile.Read(ref _timeoutCount);
    public int CooldownSkipCount => Volatile.Read(ref _cooldownSkipCount);
    public long RequestCount => Volatile.Read(ref _requestCount);
    public long TotalProcessorTimeMs => Volatile.Read(ref _retiredProcessCpuMs) + ReadCurrentProcessCpuMs();
    public bool IsRunning
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch { return false; }
        }
    }

    public void Start()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(UiaWorkerClient));

        _gate.Wait();
        try
        {
            EnsureProcess();
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string ResolveWorkerPath(string role)
    {
        var fileName = role switch
        {
            "Fast" => "FlowLing.UiaWorker.Fast.exe",
            "Deep" => "FlowLing.UiaWorker.Deep.exe",
            _ => "FlowLing.UiaWorker.exe"
        };
        var dedicatedWorkerPath = Path.Combine(AppContext.BaseDirectory, fileName);
        return dedicatedWorkerPath;
    }

    public async Task<UiaWorkerResponse> CaptureAsync(
        IntPtr hwnd,
        bool useDeepSearch,
        int timeoutMs,
        IReadOnlyList<UiaRouteHintData>? routeHints = null)
    {
        return await SendRequestAsync(hwnd, useDeepSearch, warmUp: false, timeoutMs, routeHints)
            .ConfigureAwait(false);
    }

    public async Task<UiaWorkerResponse> WarmUpAsync(int timeoutMs)
    {
        return await SendRequestAsync(IntPtr.Zero, useDeepSearch: false, warmUp: true, timeoutMs, null)
            .ConfigureAwait(false);
    }

    private async Task<UiaWorkerResponse> SendRequestAsync(
        IntPtr hwnd,
        bool useDeepSearch,
        bool warmUp,
        int timeoutMs,
        IReadOnlyList<UiaRouteHintData>? routeHints)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(UiaWorkerClient));

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsInTimeoutCooldown(hwnd))
            {
                Interlocked.Increment(ref _cooldownSkipCount);
                return new UiaWorkerResponse
                {
                    Success = false,
                    Error = RoleError($"cooldown active after a previous timeout for hwnd 0x{hwnd.ToInt64():X}.")
                };
            }

            var process = EnsureProcess();
            var request = new UiaWorkerRequest
            {
                Id = Guid.NewGuid().ToString("N"),
                Hwnd = hwnd.ToInt64(),
                UseDeepSearch = useDeepSearch,
                WarmUp = warmUp,
                RouteHints = routeHints?.Select(UiaRouteHintCache.Clone).ToArray() ?? []
            };

            Interlocked.Increment(ref _requestCount);
            await process.StandardInput.WriteLineAsync(UiaWorkerProtocol.SerializeRequest(request)).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);

            var readTask = process.StandardOutput.ReadLineAsync();
            var completed = await Task.WhenAny(readTask, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (completed != readTask)
            {
                Interlocked.Increment(ref _timeoutCount);
                if (!warmUp)
                    StartTimeoutCooldown(hwnd);
                StopProcess();
                return new UiaWorkerResponse
                {
                    Id = request.Id,
                    Success = false,
                    Error = RoleError($"timed out after {timeoutMs}ms.")
                };
            }

            var line = await readTask.ConfigureAwait(false);
            _lastUsed = DateTimeOffset.Now;
            if (string.IsNullOrWhiteSpace(line))
            {
                StopProcess();
                return new UiaWorkerResponse
                {
                    Id = request.Id,
                    Success = false,
                    Error = RoleError("exited without a response.")
                };
            }

            var response = UiaWorkerProtocol.DeserializeResponse(line);
            if (response.Id != request.Id)
            {
                StopProcess();
                return new UiaWorkerResponse
                {
                    Id = request.Id,
                    Success = false,
                    Error = RoleError($"returned a mismatched response. Expected {request.Id}, got {response.Id}.")
                };
            }

            ClearTimeoutCooldown(hwnd);
            if (response.RetireAfterResponse)
                StopProcess();
            else
                ScheduleIdleStop();
            return response;
        }
        catch (Exception ex)
        {
            StopProcess();
            return new UiaWorkerResponse
            {
                Success = false,
                Error = RoleError(ex.Message)
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool IsInTimeoutCooldown(IntPtr hwnd)
    {
        return DateTimeOffset.Now < _timeoutCooldownUntil;
    }

    private void StartTimeoutCooldown(IntPtr hwnd)
    {
        _lastTimedOutHwnd = hwnd.ToInt64();
        _consecutiveTimeouts = Math.Min(_consecutiveTimeouts + 1, 16);
        _timeoutCooldownUntil = DateTimeOffset.Now + GetCurrentTimeoutCooldown();
    }

    private void ClearTimeoutCooldown(IntPtr hwnd)
    {
        _lastTimedOutHwnd = 0;
        _consecutiveTimeouts = 0;
        _timeoutCooldownUntil = DateTimeOffset.MinValue;
    }

    private TimeSpan GetCurrentTimeoutCooldown()
    {
        var multiplier = 1 << Math.Min(_consecutiveTimeouts - 1, 4);
        var cooldownTicks = _timeoutCooldown.Ticks * multiplier;
        return TimeSpan.FromTicks(Math.Min(cooldownTicks, _maxTimeoutCooldown.Ticks));
    }

    private Process EnsureProcess()
    {
        if (_process is { HasExited: false } &&
            DateTimeOffset.Now - _lastUsed <= _idleLifetime)
        {
            return _process;
        }

        StopProcess();

        if (_requiresDedicatedWorkerFile && !File.Exists(_executablePath))
            throw new FileNotFoundException("Cannot locate FlowLing.UiaWorker.exe.", _executablePath);

        Debug.WriteLine($"[FlowLing] Starting {WorkerLabel}: {_executablePath} {_arguments}");
        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            Arguments = _arguments,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true
        };
        _process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start UIA worker.");
        Interlocked.Increment(ref _processStartCount);
        _lastUsed = DateTimeOffset.Now;
        return _process;
    }

    private void ScheduleIdleStop()
    {
        _idleTimer?.Dispose();
        _idleTimer = new System.Threading.Timer(_ =>
        {
            if (_disposed)
                return;

            if (!_gate.Wait(0))
                return;

            try
            {
                if (_process is { HasExited: false } &&
                    DateTimeOffset.Now - _lastUsed >= _idleLifetime)
                {
                    StopProcess();
                }
                else if (_process is { HasExited: false })
                {
                    ScheduleIdleStop();
                }
            }
            finally
            {
                _gate.Release();
            }
        }, null, _idleLifetime, Timeout.InfiniteTimeSpan);
    }

    private void StopProcess()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;
        var process = _process;
        _process = null;
        if (process == null)
            return;

        try
        {
            AddRetiredProcessCpu(process);
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private long ReadCurrentProcessCpuMs()
    {
        var process = _process;
        if (process == null)
            return 0;

        return ReadProcessCpuMs(process);
    }

    private string WorkerLabel => string.IsNullOrWhiteSpace(_role) ? "UIA worker" : $"{_role} UIA worker";

    private string RoleError(string message) => $"{WorkerLabel}: {message}";

    private void AddRetiredProcessCpu(Process process)
    {
        var cpuMs = ReadProcessCpuMs(process);
        if (cpuMs > 0)
            Interlocked.Add(ref _retiredProcessCpuMs, cpuMs);
    }

    private static long ReadProcessCpuMs(Process process)
    {
        try
        {
            process.Refresh();
            return (long)process.TotalProcessorTime.TotalMilliseconds;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopProcess();
        _gate.Dispose();
    }
}
