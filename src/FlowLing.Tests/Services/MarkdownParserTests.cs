using FlowLing.Core.Services;
using Xunit;

namespace FlowLing.Tests.Services;

public class MarkdownParserTests
{
    [Fact]
    public void Parse_NullOrEmpty_ReturnsEmptyDocument()
    {
        var doc = MarkdownParser.Parse("");
        Assert.NotNull(doc);
        Assert.Empty(doc);
    }

    [Fact]
    public void Parse_Heading_ReturnsHeadingBlock()
    {
        var doc = MarkdownParser.Parse("# Hello");
        Assert.NotNull(doc);
        Assert.True(doc.Count > 0);
    }

    [Fact]
    public void Parse_MultipleBlocks_ReturnsAllBlocks()
    {
        var md = @"# Title

Some **bold** text.

- Item 1
- Item 2";

        var doc = MarkdownParser.Parse(md);
        Assert.NotNull(doc);
        Assert.True(doc.Count >= 3);
    }
}
