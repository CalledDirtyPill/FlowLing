using FlowLing.Core.Models;
using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class ModelConfigurationEditorTests
{
    [Fact]
    public void TryDeleteEngine_RemovesSelectedEngine()
    {
        var first = new EngineConfig { Id = "first", Name = "First" };
        var second = new EngineConfig { Id = "second", Name = "Second" };
        var config = new AppConfig
        {
            DefaultEngine = first.Id,
            Engines = [first, second]
        };

        var deleted = ModelConfigurationEditor.TryDeleteEngine(config, second);

        Assert.True(deleted);
        Assert.Equal([first], config.Engines);
        Assert.Equal(first.Id, config.DefaultEngine);
    }

    [Fact]
    public void TryDeleteEngine_WhenDeletingDefault_FallsBackToFirstRemainingEngine()
    {
        var first = new EngineConfig { Id = "first", Name = "First" };
        var selected = new EngineConfig { Id = "selected", Name = "Selected" };
        var config = new AppConfig
        {
            DefaultEngine = selected.Id,
            Engines = [first, selected]
        };

        var deleted = ModelConfigurationEditor.TryDeleteEngine(config, selected);

        Assert.True(deleted);
        Assert.Equal(first.Id, config.DefaultEngine);
    }

    [Fact]
    public void TryDeleteEngine_WhenOnlyOneEngineRemains_DoesNotDeleteIt()
    {
        var only = new EngineConfig { Id = "only", Name = "Only" };
        var config = new AppConfig
        {
            DefaultEngine = only.Id,
            Engines = [only]
        };

        var deleted = ModelConfigurationEditor.TryDeleteEngine(config, only);

        Assert.False(deleted);
        Assert.Equal([only], config.Engines);
        Assert.Equal(only.Id, config.DefaultEngine);
    }
}
