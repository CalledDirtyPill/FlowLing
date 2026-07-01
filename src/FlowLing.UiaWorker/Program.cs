using System.IO;
using System.Diagnostics;
using FlowLing.Core.Services;

const long MaxPrivateMemoryBytes = 192L * 1024 * 1024;
const int MaxDeepRequests = 500;

using var input = new StreamReader(Console.OpenStandardInput(), System.Text.Encoding.UTF8);
using var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false))
{
    AutoFlush = true
};
using var currentProcess = Process.GetCurrentProcess();
var retirementPolicy = new UiaWorkerRetirementPolicy(MaxPrivateMemoryBytes, MaxDeepRequests);

while (input.ReadLine() is { } line)
{
    UiaWorkerResponse response;
    var useDeepSearch = false;
    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        var request = UiaWorkerProtocol.DeserializeRequest(line);
        useDeepSearch = request.UseDeepSearch;
        response = request.WarmUp
            ? TextCaptureService.WarmUpUiAutomationForWorker()
            : TextCaptureService.CaptureSelectedTextResponseFromWindowForWorker(
                new IntPtr(request.Hwnd),
                request.UseDeepSearch,
                request.RouteHints);
        response.Id = request.Id;
        response.ElapsedMs = stopwatch.ElapsedMilliseconds;
    }
    catch (Exception ex)
    {
        response = new UiaWorkerResponse
        {
            Success = false,
            Error = ex.Message,
            ElapsedMs = stopwatch.ElapsedMilliseconds
        };
    }

    currentProcess.Refresh();
    response.RetireAfterResponse = retirementPolicy.ShouldRetire(
        useDeepSearch,
        currentProcess.PrivateMemorySize64);
    output.WriteLine(UiaWorkerProtocol.SerializeResponse(response));
}
