using FlowLing.App.Localization;
using Xunit;

namespace FlowLing.Tests.Localization;

public class ModelNameTests
{
    [Theory]
    [InlineData(@"D:\Models\Qwen4_35b_a3b\Qwen4-Q4_K_M.gguf", "Qwen4-Q4_K_M.gguf")]
    [InlineData("/srv/models/qwen4/", "qwen4")]
    [InlineData("deepseek-ai/DeepSeek-V4", "deepseek-ai/DeepSeek-V4")]
    [InlineData("gemma4-local:12b", "gemma4-local:12b")]
    public void Only_file_paths_are_shortened(string model, string expected) =>
        Assert.Equal(expected, EngineStatusTextConverter.ShortModelName(model));
}
