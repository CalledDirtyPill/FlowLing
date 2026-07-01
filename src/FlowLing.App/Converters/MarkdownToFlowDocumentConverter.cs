using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using FlowLing.Core.Services;
using MarkdigBlock = Markdig.Syntax.Block;

namespace FlowLing.App.Converters;

public static class MarkdownToFlowDocumentConverter
{
    private static readonly FontFamily CodeFont = new("Consolas");

    public static FlowDocument Convert(string markdown)
    {
        var doc = new FlowDocument();
        var ast = MarkdownParser.Parse(markdown);

        foreach (var block in ast)
        {
            var element = ConvertBlock(block);
            if (element != null)
                doc.Blocks.Add(element);
        }

        return doc;
    }

    private static System.Windows.Documents.Block? ConvertBlock(MarkdigBlock block)
    {
        return block switch
        {
            HeadingBlock h => ConvertHeading(h),
            ParagraphBlock p => ConvertParagraph(p),
            CodeBlock c => ConvertCodeBlock(c),
            ListBlock l => ConvertList(l),
            QuoteBlock q => ConvertQuote(q),
            ThematicBreakBlock => new BlockUIContainer(new System.Windows.Controls.Separator()),
            _ => ConvertParagraphFallback(block)
        };
    }

    private static Paragraph ConvertHeading(HeadingBlock h)
    {
        var fontSize = h.Level switch
        {
            1 => 24.0,
            2 => 20.0,
            3 => 16.0,
            _ => 14.0
        };

        var para = new Paragraph
        {
            FontSize = fontSize,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, fontSize * 0.3, 0, 4)
        };

        AddInlines(para, h.Inline);
        return para;
    }

    private static Paragraph ConvertParagraph(ParagraphBlock p)
    {
        var para = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
        AddInlines(para, p.Inline);
        return para;
    }

    private static Section ConvertCodeBlock(CodeBlock c)
    {
        var para = new Paragraph
        {
            FontFamily = CodeFont,
            Background = new SolidColorBrush(Color.FromRgb(40, 40, 40)),
            Foreground = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4, 0, 8)
        };
        para.Inlines.Add(new Run(c.Lines.ToString()));

        var section = new Section();
        section.Blocks.Add(para);
        return section;
    }

    private static List ConvertList(ListBlock l)
    {
        var list = new List();

        foreach (var item in l)
        {
            if (item is ListItemBlock li)
            {
                var listItem = new ListItem();
                var para = new Paragraph();
                AddInlines(para, li);
                listItem.Blocks.Add(para);
                list.ListItems.Add(listItem);
            }
        }

        return list;
    }

    private static Section ConvertQuote(QuoteBlock q)
    {
        var section = new Section
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(180, 180, 180)),
            BorderThickness = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(8, 0, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(100, 100, 100)),
            Margin = new Thickness(0, 4, 0, 8)
        };

        foreach (var block in q)
        {
            var element = ConvertBlock(block);
            if (element != null)
                section.Blocks.Add(element);
        }

        return section;
    }

    private static Paragraph ConvertParagraphFallback(MarkdigBlock block)
    {
        var para = new Paragraph();
        if (block is LeafBlock leaf && leaf.Inline != null)
        {
            AddInlines(para, leaf.Inline);
        }
        return para;
    }

    private static void AddInlines(Paragraph para, ContainerInline? inline)
    {
        if (inline == null) return;
        AddInlinesRecursive(para, inline);
    }

    private static void AddInlines(Paragraph para, ListItemBlock li)
    {
        if (li.Count > 0 && li[0] is ParagraphBlock pb && pb.Inline != null)
        {
            AddInlinesRecursive(para, pb.Inline);
        }
    }

    private static void AddInlinesRecursive(Paragraph para, ContainerInline inline)
    {
        foreach (var child in inline)
        {
            switch (child)
            {
                case LiteralInline lit:
                    para.Inlines.Add(new Run(lit.Content.ToString() ?? ""));
                    break;
                case EmphasisInline em:
                    var emphasisRun = new Run();
                    foreach (var sub in em)
                    {
                        if (sub is LiteralInline subLit)
                        {
                            emphasisRun.Text += subLit.Content.ToString();
                        }
                    }
                    if (em.DelimiterCount == 1)
                        emphasisRun.FontStyle = FontStyles.Italic;
                    else if (em.DelimiterCount == 2)
                        emphasisRun.FontWeight = FontWeights.Bold;
                    else if (em.DelimiterCount >= 3)
                    {
                        emphasisRun.FontStyle = FontStyles.Italic;
                        emphasisRun.FontWeight = FontWeights.Bold;
                    }
                    para.Inlines.Add(emphasisRun);
                    break;
                case CodeInline code:
                    para.Inlines.Add(new Run(code.Content)
                    {
                        FontFamily = CodeFont,
                        Background = new SolidColorBrush(Color.FromRgb(230, 230, 230))
                    });
                    break;
                case LinkInline link:
                    var linkRun = new Run(link.Title ?? link.Url ?? "");
                    para.Inlines.Add(linkRun);
                    break;
                case ContainerInline container:
                    AddInlinesRecursive(para, container);
                    break;
            }
        }
    }
}
