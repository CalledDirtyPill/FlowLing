using Newtonsoft.Json;

namespace FlowLing.Core.Services;

public enum UiaSelectionState
{
    Indeterminate,
    Selected,
    AuthoritativeEmpty
}

public enum UiaRouteHintKind
{
    FocusedTextPattern,
    ParentTextPattern,
    BoundedAnchor,
    BoundedLeafSample,
    StableContainer
}

public enum UiaRouteAnchorData
{
    FocusedElement,
    WindowRoot
}

public sealed class UiaRouteHintData
{
    public string Identity { get; set; } = "";
    public UiaRouteHintKind Kind { get; set; }
    public UiaRouteAnchorData Anchor { get; set; }
    public int ParentDepth { get; set; }
    public int[] ChildPath { get; set; } = [];
}

public sealed class UiaWorkerRequest
{
    public string Id { get; set; } = "";
    public long Hwnd { get; set; }
    public bool UseDeepSearch { get; set; }
    public bool WarmUp { get; set; }
    public UiaRouteHintData[] RouteHints { get; set; } = [];
}

public sealed class UiaWorkerResponse
{
    public string Id { get; set; } = "";
    public bool Success { get; set; }
    public UiaSelectionState SelectionState { get; set; }
    public string Text { get; set; } = "";
    public string Error { get; set; } = "";
    public string Source { get; set; } = "";
    public long ElapsedMs { get; set; }
    public int VisitedNodeCount { get; set; }
    public string RouteKey { get; set; } = "";
    public string RouteStatus { get; set; } = "";
    public string RouteMode { get; set; } = "";
    public bool RetireAfterResponse { get; set; }
    public UiaRouteHintData? RouteUpdate { get; set; }
    public string? FailedHintIdentity { get; set; }
}

public static class UiaWorkerProtocol
{
    public static string SerializeRequest(UiaWorkerRequest request)
    {
        return JsonConvert.SerializeObject(request, Formatting.None);
    }

    public static UiaWorkerRequest DeserializeRequest(string line)
    {
        return JsonConvert.DeserializeObject<UiaWorkerRequest>(NormalizeLine(line))
            ?? throw new InvalidOperationException("Invalid UIA worker request.");
    }

    public static string SerializeResponse(UiaWorkerResponse response)
    {
        return JsonConvert.SerializeObject(response, Formatting.None);
    }

    public static UiaWorkerResponse DeserializeResponse(string line)
    {
        return JsonConvert.DeserializeObject<UiaWorkerResponse>(NormalizeLine(line))
            ?? throw new InvalidOperationException("Invalid UIA worker response.");
    }

    private static string NormalizeLine(string line)
    {
        return line.TrimStart('\uFEFF').Trim();
    }
}
