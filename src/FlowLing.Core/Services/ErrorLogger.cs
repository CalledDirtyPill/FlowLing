using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace FlowLing.Core.Services;

/// <summary>
/// Writes crash-level exceptions to a local log file. Designed to never throw
/// so a logging failure cannot cause a secondary crash.
/// </summary>
public static class ErrorLogger
{
    private static readonly string DefaultLogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "FlowLing");

    /// <summary>Redirects the log, so test runs do not write mock-engine failures into the user's real log.</summary>
    internal static string? DirectoryOverride { get; set; }

    private static string LogDirectory => DirectoryOverride ?? DefaultLogDirectory;

    private const string LogFileName = "errors.log";
    private const int MaxLogSizeBytes = 512 * 1024;

    private static readonly object Lock = new();

    public static void Log(Exception exception, string? context = null)
    {
        if (exception is null)
            return;

        var entry = FormatEntry(exception, context);
        WriteEntry(entry);
    }

    /// <summary>
    /// Write a diagnostic trace line without requiring an exception.
    /// Use for tracing execution paths during debugging.
    /// </summary>
    public static void Trace(string message)
    {
        var now = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
        WriteEntry($"[TRACE {now}] {message}\n");
    }

    public static string? LogFilePath
    {
        get
        {
            try { return Path.Combine(LogDirectory, LogFileName); }
            catch { return null; }
        }
    }

    private static string FormatEntry(Exception exception, string? context)
    {
        var now = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
        var os = $"{RuntimeInformation.OSDescription} {RuntimeInformation.OSArchitecture}";
        var framework = RuntimeInformation.FrameworkDescription;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"--- {now} ---");
        sb.AppendLine($"OS:      {os}");
        sb.AppendLine($"Runtime: {framework}");
        if (!string.IsNullOrWhiteSpace(context))
            sb.AppendLine($"Context: {context}");
        sb.AppendLine($"Type:    {exception.GetType().FullName}");
        sb.AppendLine($"Message: {exception.Message}");
        sb.AppendLine($"Stack:");
        sb.AppendLine(exception.StackTrace ?? "(null)");

        var inner = exception.InnerException;
        var depth = 0;
        while (inner is not null && depth < 5)
        {
            depth++;
            sb.AppendLine($"Inner[{depth}]: {inner.GetType().FullName}: {inner.Message}");
            sb.AppendLine(inner.StackTrace ?? "(null)");
            inner = inner.InnerException;
        }

        if (exception is AggregateException agg)
        {
            var innerIndex = 0;
            foreach (var innerEx in agg.InnerExceptions)
            {
                if (innerIndex >= 5) break;
                innerIndex++;
                sb.AppendLine($"AggregateInner[{innerIndex}]: {innerEx.GetType().FullName}: {innerEx.Message}");
                sb.AppendLine(innerEx.StackTrace ?? "(null)");
            }
        }

        return sb.ToString();
    }

    private static void WriteEntry(string entry)
    {
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);

                var path = Path.Combine(LogDirectory, LogFileName);

                var existingLength = GetFileLength(path);
                if (existingLength > MaxLogSizeBytes)
                {
                    var truncatedEnd = Math.Max(0, existingLength - MaxLogSizeBytes / 2);
                    TruncateEnd(path, truncatedEnd);
                }

                File.AppendAllText(path, entry, System.Text.Encoding.UTF8);
            }
            catch
            {
                // A logging failure must never propagate.
            }
        }
    }

    private static long GetFileLength(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch
        {
            return 0;
        }
    }

    private static void TruncateEnd(string path, long bytesToDrop)
    {
        if (bytesToDrop <= 0) return;
        try
        {
            var full = File.ReadAllText(path, System.Text.Encoding.UTF8);
            if (full.Length <= bytesToDrop)
            {
                File.WriteAllText(path, "", System.Text.Encoding.UTF8);
                return;
            }

            var start = (int)bytesToDrop;
            // Walk forward to the next "---" header boundary so we don't split an entry.
            var header = full.IndexOf("\n--- ", start, StringComparison.Ordinal);
            start = header >= 0 ? header + 1 : start;

            File.WriteAllText(path, full[start..], System.Text.Encoding.UTF8);
        }
        catch
        {
        }
    }
}
