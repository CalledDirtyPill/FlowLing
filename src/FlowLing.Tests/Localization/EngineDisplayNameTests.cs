using FlowLing.App.Localization;
using FlowLing.Core.Models;
using Xunit;

namespace FlowLing.Tests.Localization;

public class EngineDisplayNameTests
{
    [Theory]
    [InlineData("Ollama (本地)")]
    [InlineData("Ollama（本地）")]
    [InlineData("Ollama (Local)")]
    public void BuiltInOllamaName_UsesLocalizedResource(string storedName)
    {
        var engine = new EngineConfig { Id = "ollama", Name = storedName };

        var displayName = EngineDisplayName.Get(engine, _ => "Ollama (Local)");

        Assert.Equal("Ollama (Local)", displayName);
    }

    [Fact]
    public void CustomEngineName_IsNeverTranslated()
    {
        var engine = new EngineConfig { Id = "custom", Name = "我的本地模型" };

        Assert.Equal("我的本地模型", EngineDisplayName.Get(engine, _ => "ignored"));
    }

    [Fact]
    public void RuntimeMetadata_CanSwitchBetweenLocalizedOllamaNames()
    {
        var chinese = EngineDisplayName.ReplaceBuiltInNames("Ollama (本地) (ollama) · 12 ms", "Ollama（本地）");
        var english = EngineDisplayName.ReplaceBuiltInNames(chinese, "Ollama (Local)");

        Assert.Equal("Ollama (Local) (ollama) · 12 ms", english);
    }
}
