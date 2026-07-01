using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Resources;
using FlowLing.Core.Localization;
using Xunit;

namespace FlowLing.Tests.Localization;

public class LocalizationResourceTests
{
    private static readonly string RepositoryRoot = FindRepositoryRoot();

    [Fact]
    public void EverySupportedCultureHasExactlyEnglishKeys()
    {
        var baseline = LoadStrings("en-US");

        foreach (var culture in UiCultureCatalog.CultureNames)
        {
            var localized = LoadStrings(culture);
            Assert.Equal(
                baseline.Keys.Order(StringComparer.Ordinal),
                localized.Keys.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ResourcesContainNoEmptyOrPendingValues()
    {
        foreach (var culture in UiCultureCatalog.CultureNames)
        foreach (var pair in LoadStrings(culture))
        {
            Assert.False(string.IsNullOrWhiteSpace(pair.Value), $"{culture}:{pair.Key}");
            Assert.DoesNotContain("TRANSLATION_PENDING", pair.Value, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("[$", pair.Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FormatPlaceholdersMatchEnglishBaseline()
    {
        var baseline = LoadStrings("en-US");

        foreach (var culture in UiCultureCatalog.CultureNames)
        foreach (var pair in LoadStrings(culture))
        {
            Assert.Equal(
                Placeholders(baseline[pair.Key]),
                Placeholders(pair.Value));
        }
    }

    [Fact]
    public void CompiledApplicationContainsEveryCultureDictionary()
    {
        using var stream = typeof(global::FlowLing.App.App).Assembly.GetManifestResourceStream("FlowLing.App.g.resources");
        Assert.NotNull(stream);
        using var reader = new ResourceReader(stream!);
        var resourceNames = reader.Cast<System.Collections.DictionaryEntry>()
            .Select(entry => entry.Key.ToString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var culture in UiCultureCatalog.CultureNames)
        {
            Assert.Contains(
                $"resources/strings.{culture.ToLowerInvariant()}.baml",
                resourceNames);
        }
    }

    private static IReadOnlyDictionary<string, string> LoadStrings(string culture)
    {
        var path = Path.Combine(
            RepositoryRoot,
            "src",
            "FlowLing.App",
            "Resources",
            $"Strings.{culture}.xaml");
        Assert.True(File.Exists(path), $"Missing localization resource: {path}");

        var document = XDocument.Load(path);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        return document.Root!
            .Elements()
            .ToDictionary(
                element => element.Attribute(xaml + "Key")!.Value,
                element => element.Value,
                StringComparer.Ordinal);
    }

    private static string[] Placeholders(string value) =>
        Regex.Matches(value, "\\{\\d+(?::[^}]*)?\\}")
            .Select(match => match.Value.Split(':')[0] + "}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) &&
                File.Exists(Path.Combine(directory.FullName, "src", "FlowLing.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
