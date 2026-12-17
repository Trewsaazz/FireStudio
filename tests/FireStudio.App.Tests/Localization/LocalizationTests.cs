using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FireStudio.App.Resources;

namespace FireStudio.App.Tests.Localization;

// Strings.resx is the English text and Strings.es.resx the Spanish one: every key must exist in both with the same
// {0} placeholders, and every key must be used by the app, so a forgotten translation or a dead string fails here.
public sealed partial class LocalizationTests
{
    private static readonly string AppSources = Path.Combine(FindRepositoryRoot(), "src", "FireStudio.App");

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FireStudio.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("FireStudio.sln not found above the test output");
    }

    private static Dictionary<string, string> Load(string fileName) =>
        XDocument.Load(Path.Combine(AppSources, "Resources", fileName)).Root!
            .Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? "");

    private static readonly Dictionary<string, string> English = Load("Strings.resx");
    private static readonly Dictionary<string, string> Spanish = Load("Strings.es.resx");

    private static void NoneOf(IEnumerable<string> keys)
    {
        var list = keys.Order().ToList();
        Assert.True(list.Count == 0, string.Join(", ", list));
    }

    [GeneratedRegex(@"\{(\d+)[^}]*\}")]
    private static partial Regex Placeholder();

    private static string Placeholders(string text) =>
        string.Join(",", Placeholder().Matches(text).Select(m => m.Groups[1].Value).Distinct().Order());

    [Fact]
    public void EveryEnglishKey_HasASpanishText_AndNothingExtra()
    {
        NoneOf(English.Keys.Except(Spanish.Keys));
        NoneOf(Spanish.Keys.Except(English.Keys));
    }

    [Fact]
    public void SpanishTexts_KeepTheEnglishPlaceholders()
    {
        var mismatched = English.Where(pair => Spanish.TryGetValue(pair.Key, out var es)
                                               && Placeholders(es) != Placeholders(pair.Value))
            .Select(pair => pair.Key);
        NoneOf(mismatched);
    }

    [Fact]
    public void SpanishTexts_AreNotEmpty()
    {
        NoneOf(Spanish.Where(pair => English[pair.Key].Length > 0 && pair.Value.Length == 0).Select(pair => pair.Key));
    }

    [Fact]
    public void EveryKey_IsUsedByTheApp()
    {
        var source = string.Concat(Directory.EnumerateFiles(AppSources, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml"))
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));
        var used = Regex.Matches(source, @"Strings\.(\w+)|GetString\(""(\w+)""").Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            .ToHashSet();
        // A key looked up by name at run time, like GetString($"Preferences_Theme{theme}"), is used by its prefix.
        var prefixes = Regex.Matches(source, @"GetString\(\$""(\w+)\{").Select(m => m.Groups[1].Value).ToList();
        NoneOf(English.Keys.Where(key => !used.Contains(key) && !prefixes.Any(key.StartsWith)));
    }

    [Fact]
    public void TheSpanishSatelliteAssembly_IsLoadedForTheSpanishCulture()
    {
        var key = English.Keys.First(k => Spanish[k] != English[k] && Placeholders(English[k]).Length == 0);
        var spanish = CultureInfo.GetCultureInfo("es");
        Assert.Equal(Spanish[key], Strings.ResourceManager.GetString(key, spanish));
        Assert.Equal(English[key], Strings.ResourceManager.GetString(key, CultureInfo.InvariantCulture));
    }
}
