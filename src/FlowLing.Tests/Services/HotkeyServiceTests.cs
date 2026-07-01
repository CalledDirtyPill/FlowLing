using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class HotkeyServiceTests
{
    [Fact]
    public void Toggle_FlipsState()
    {
        var service = new HotkeyService();
        Assert.False(service.IsTranslationMode);

        var state = service.Toggle();
        Assert.True(state);
        Assert.True(service.IsTranslationMode);

        state = service.Toggle();
        Assert.False(state);
    }

    [Fact]
    public void Toggle_FiresEvent()
    {
        var service = new HotkeyService();
        var fired = false;
        var lastState = false;
        service.TranslationModeChanged += (_, state) =>
        {
            fired = true;
            lastState = state;
        };

        service.Toggle();

        Assert.True(fired);
        Assert.True(lastState);
    }

    [Fact]
    public void EnableAndDisable_SetStateCorrectly()
    {
        var service = new HotkeyService();
        service.Enable();
        Assert.True(service.IsTranslationMode);

        service.Disable();
        Assert.False(service.IsTranslationMode);
    }

    [Theory]
    [InlineData("Ctrl+Q", 2, 0x51)]
    [InlineData("Ctrl+Shift+T", 6, 0x54)]
    [InlineData("Ctrl+T", 2, 0x54)]
    [InlineData("Alt+T", 1, 0x54)]
    public void ParseHotkey_ParsesCorrectly(string hotkey, int expectedModifiers, int expectedVk)
    {
        var (modifiers, vk) = HotkeyService.ParseHotkey(hotkey);
        Assert.Equal(expectedModifiers, modifiers);
        Assert.Equal(expectedVk, vk);
    }

    [Theory]
    [InlineData("")]
    [InlineData("T")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+NoSuchKey")]
    [InlineData("Ctrl+Q+T")]
    public void TryParseHotkey_InvalidInput_ReturnsFalse(string hotkey)
    {
        Assert.False(HotkeyService.TryParseHotkey(hotkey, out _, out _));
    }
}
