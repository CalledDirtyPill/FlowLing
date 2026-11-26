using System.Runtime.CompilerServices;
using FlowLing.Core.Services;

namespace FlowLing.Tests;

internal static class TestEnvironment
{
    /// <summary>Keeps test runs out of %APPDATA%\FlowLing\errors.log.</summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        ErrorLogger.DirectoryOverride = Path.Combine(Path.GetTempPath(), "FlowLing.Tests", "logs");
    }
}
