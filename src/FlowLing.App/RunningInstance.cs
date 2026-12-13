using System.Diagnostics;
using System.IO;

namespace FlowLing.App;

/// <summary>Cross-process handles shared by the running FlowLing and helper invocations of the same exe.</summary>
internal static class RunningInstance
{
    public const string SingleInstanceMutexName = @"Global\FlowLing_SingleInstance_C7E8A9B1";
    public const string ActivationEventName = @"Global\FlowLing_Activation_D3F4E5A6";
    /// <summary>Set by the uninstall hook: the running instance shuts down so its files can be deleted.</summary>
    public const string ExitEventName = @"Global\FlowLing_Exit_8B2C1D7E";

    /// <summary>
    /// Asks a running FlowLing to exit normally (so it stops its UIA workers and removes its tray icon) and
    /// waits until it has. Velopack's uninstaller only closes processes it can see in the install folder and
    /// then deletes the folder, which fails while FlowLing still holds its files; a tray app is usually
    /// running. Anything from this install folder that is still alive after the wait is killed.
    /// </summary>
    public static void RequestExitAndWait(TimeSpan timeout)
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ExitEventName, out var exitEvent))
            {
                using (exitEvent)
                    exitEvent.Set();

                if (Mutex.TryOpenExisting(SingleInstanceMutexName, out var mutex))
                {
                    using (mutex)
                    {
                        try
                        {
                            if (mutex.WaitOne(timeout))
                                mutex.ReleaseMutex();
                        }
                        catch (AbandonedMutexException)
                        {
                            // The owner exited without releasing: that is the exit we waited for.
                        }
                    }
                }
            }
        }
        catch
        {
        }

        KillLeftoversInInstallFolder();
    }

    private static void KillLeftoversInInstallFolder()
    {
        var folder = Path.GetDirectoryName(Environment.ProcessPath);
        if (string.IsNullOrEmpty(folder))
            return;

        var self = Environment.ProcessId;
        foreach (var name in new[] { "FlowLing.App", "FlowLing.UiaWorker", "FlowLing.UiaWorker.Fast", "FlowLing.UiaWorker.Deep" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.Id != self &&
                            string.Equals(Path.GetDirectoryName(process.MainModule?.FileName), folder, StringComparison.OrdinalIgnoreCase))
                        {
                            process.Kill(entireProcessTree: true);
                            process.WaitForExit(2000);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
