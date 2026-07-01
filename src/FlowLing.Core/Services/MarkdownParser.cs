using Markdig;
using Markdig.Syntax;

namespace FlowLing.Core.Services;

public static class MarkdownParser
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .Build();

    public static MarkdownDocument Parse(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return Markdig.Markdown.Parse("", Pipeline);

        return Markdig.Markdown.Parse(markdown, Pipeline);
    }
}
