using FlowLing.Core.Models;
using Xunit;

namespace FlowLing.Tests.Services;

public class ComparisonPresentationTests
{
    [Fact]
    public void ComparisonSession_InitializesWithEmptySlots()
    {
        var session = new ComparisonSession();
        Assert.Empty(session.Slots);
        Assert.Equal("", session.SourceText);
        Assert.Null(session.LastRunAt);
    }

    [Fact]
    public void ComparisonSlot_HasCorrectDefaults()
    {
        var slot = new ComparisonSlot();
        Assert.Equal(ComparisonSlotState.Idle, slot.State);
        Assert.Null(slot.TranslatedText);
        Assert.Null(slot.ErrorMessage);
        Assert.Equal(0, slot.ElapsedMs);
    }

    [Fact]
    public void SlotCount_Supports2ToConfiguredEngineCount()
    {
        var session = new ComparisonSession
        {
            Slots = new List<ComparisonSlot>
            {
                new() { EngineId = "a" },
                new() { EngineId = "b" }
            }
        };
        Assert.Equal(2, session.Slots.Count);

        session.Slots.Add(new ComparisonSlot { EngineId = "c" });
        Assert.Equal(3, session.Slots.Count);
    }

    [Fact]
    public void ComparisonEngineItem_HasIdAndDisplayName()
    {
        var item = new ComparisonEngineItem
        {
            Id = "deepseek",
            DisplayName = "DeepSeek (deepseek-chat)"
        };
        Assert.Equal("deepseek", item.Id);
        Assert.Equal("DeepSeek (deepseek-chat)", item.DisplayName);
    }
}
