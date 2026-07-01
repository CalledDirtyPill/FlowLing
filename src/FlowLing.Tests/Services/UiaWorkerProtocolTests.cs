using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class UiaWorkerProtocolTests
{
    [Fact]
    public void Request_round_trips_as_json_line()
    {
        var request = new UiaWorkerRequest
        {
            Id = "request-1",
            Hwnd = 1234,
            UseDeepSearch = true,
            WarmUp = true
        };

        var line = UiaWorkerProtocol.SerializeRequest(request);
        var parsed = UiaWorkerProtocol.DeserializeRequest(line);

        Assert.Equal("request-1", parsed.Id);
        Assert.Equal(1234, parsed.Hwnd);
        Assert.True(parsed.UseDeepSearch);
        Assert.True(parsed.WarmUp);
    }

    [Fact]
    public void Request_ignores_utf8_bom()
    {
        var parsed = UiaWorkerProtocol.DeserializeRequest(
            "\uFEFF{\"Id\":\"request-1\",\"Hwnd\":1234,\"UseDeepSearch\":false}");

        Assert.Equal("request-1", parsed.Id);
        Assert.Equal(1234, parsed.Hwnd);
    }

    [Fact]
    public void Response_round_trips_as_json_line()
    {
        var response = new UiaWorkerResponse
        {
            Id = "request-1",
            Success = true,
            SelectionState = UiaSelectionState.Selected,
            Text = "selected text",
            Source = "RouteCache",
            ElapsedMs = 12,
            VisitedNodeCount = 7,
            RouteKey = "chrome.exe|Chrome_WidgetWin_1|Pane",
            RouteStatus = "DirectHit",
            RouteMode = "FocusedTextPattern",
            RetireAfterResponse = true
        };

        var line = UiaWorkerProtocol.SerializeResponse(response);
        var parsed = UiaWorkerProtocol.DeserializeResponse(line);

        Assert.Equal("request-1", parsed.Id);
        Assert.True(parsed.Success);
        Assert.Equal(UiaSelectionState.Selected, parsed.SelectionState);
        Assert.Equal("selected text", parsed.Text);
        Assert.Equal("", parsed.Error);
        Assert.Equal("RouteCache", parsed.Source);
        Assert.Equal(12, parsed.ElapsedMs);
        Assert.Equal(7, parsed.VisitedNodeCount);
        Assert.Equal("chrome.exe|Chrome_WidgetWin_1|Pane", parsed.RouteKey);
        Assert.Equal("DirectHit", parsed.RouteStatus);
        Assert.Equal("FocusedTextPattern", parsed.RouteMode);
        Assert.True(parsed.RetireAfterResponse);
    }

    [Fact]
    public void Response_round_trips_authoritative_empty_state()
    {
        var response = new UiaWorkerResponse
        {
            Id = "request-empty",
            SelectionState = UiaSelectionState.AuthoritativeEmpty,
            RouteKey = "app.exe|Window|Edit",
            RouteStatus = "DirectEmpty"
        };

        var parsed = UiaWorkerProtocol.DeserializeResponse(
            UiaWorkerProtocol.SerializeResponse(response));

        Assert.False(parsed.Success);
        Assert.Equal(UiaSelectionState.AuthoritativeEmpty, parsed.SelectionState);
        Assert.Equal("DirectEmpty", parsed.RouteStatus);
    }

    [Fact]
    public void RouteHintsAndUpdate_RoundTripAsJson()
    {
        var request = new UiaWorkerRequest
        {
            Id = "request-hints",
            Hwnd = 42,
            UseDeepSearch = true,
            RouteHints =
            [
                new UiaRouteHintData
                {
                    Identity = "chrome.exe|Window|Document",
                    Kind = UiaRouteHintKind.StableContainer,
                    Anchor = UiaRouteAnchorData.WindowRoot,
                    ChildPath = [2, 4]
                }
            ]
        };
        var response = new UiaWorkerResponse
        {
            Id = "request-hints",
            RouteUpdate = new UiaRouteHintData
            {
                Identity = "chrome.exe|Window|Document",
                Kind = UiaRouteHintKind.BoundedLeafSample,
                Anchor = UiaRouteAnchorData.WindowRoot,
                ChildPath = [2, 4, 1]
            },
            FailedHintIdentity = "stale-hint"
        };

        var parsedRequest = UiaWorkerProtocol.DeserializeRequest(
            UiaWorkerProtocol.SerializeRequest(request));
        var parsedResponse = UiaWorkerProtocol.DeserializeResponse(
            UiaWorkerProtocol.SerializeResponse(response));

        var hint = Assert.Single(parsedRequest.RouteHints);
        Assert.Equal(UiaRouteHintKind.StableContainer, hint.Kind);
        Assert.Equal(new[] { 2, 4 }, hint.ChildPath);
        Assert.Equal(UiaRouteHintKind.BoundedLeafSample, parsedResponse.RouteUpdate?.Kind);
        Assert.Equal("stale-hint", parsedResponse.FailedHintIdentity);
    }

    [Fact]
    public void OldJson_DefaultsNewRouteFields()
    {
        var request = UiaWorkerProtocol.DeserializeRequest(
            "{\"Id\":\"old\",\"Hwnd\":1,\"UseDeepSearch\":false}");
        var response = UiaWorkerProtocol.DeserializeResponse(
            "{\"Id\":\"old\",\"Success\":false}");

        Assert.Empty(request.RouteHints);
        Assert.Null(response.RouteUpdate);
        Assert.Null(response.FailedHintIdentity);
    }
}
