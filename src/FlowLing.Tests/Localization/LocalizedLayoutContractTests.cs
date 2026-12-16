using System.Xml.Linq;
using Xunit;

namespace FlowLing.Tests.Localization;

public class LocalizedLayoutContractTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void LocalizedWindows_DoNotTrimCriticalText()
    {
        foreach (var path in LocalizedWindowPaths())
        {
            var document = XDocument.Load(path);
            var trimmed = document.Descendants()
                .Where(node => (string?)node.Attribute("TextTrimming") is "CharacterEllipsis" or "WordEllipsis")
                // User data such as a model name may be longer than any layout; its full text is in the tooltip.
                .Where(node => node.Attribute("ToolTip") is null)
                .ToList();
            Assert.Empty(trimmed);
        }
    }

    [Fact]
    public void LocalizedActionButtons_AreNotLockedToChineseSizedWidths()
    {
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = XDocument.Load(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml"));
        var ball = XDocument.Load(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));

        Assert.Null(FindNamed(main, xaml, "TranslateButton").Attribute("Width"));
        Assert.Null(FindNamed(main, xaml, "CopyOutputButton").Attribute("Width"));
        Assert.Null(FindNamed(ball, xaml, "ComparisonButton").Attribute("Width"));
        Assert.Null(FindNamed(ball, xaml, "OpenInGuiButton").Attribute("Width"));
        Assert.Contains(main.Descendants(), node => (string?)node.Attribute("TextWrapping") == "Wrap");
    }

    [Fact]
    public void BallPopup_UsesLocalizedResourcesForAllVisibleLabels()
    {
        var ball = File.ReadAllText(Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml"));

        Assert.Contains("{DynamicResource Ball.Popup.Title}", ball);
        Assert.Contains("{DynamicResource Ball.Popup.Compare}", ball);
        Assert.Contains("{DynamicResource Ball.Popup.OpenMainPanel}", ball);
        Assert.DoesNotContain("Content=\"在主面板显示\"", ball);
    }

    private static IEnumerable<string> LocalizedWindowPaths()
    {
        yield return Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "MainWindow.xaml");
        yield return Path.Combine(RepositoryRoot, "src", "FlowLing.App", "Windows", "BallWindow.xaml");
    }

    private static XElement FindNamed(XDocument document, XNamespace xaml, string name) =>
        document.Descendants().Single(node => (string?)node.Attribute(xaml + "Name") == name);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
                return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
