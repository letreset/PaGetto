using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PaGetto.Web.Localization;
using Xunit;

namespace PaGetto.Web.Tests.Localization;

/// <summary>
/// Checks the translations of the web UI against the text the source of PaGetto.Web asks for:
/// <c>T["..."]</c> and <c>T.GetString("...")</c> in the pages, <c>_text["..."]</c> in the page
/// models, <c>text.GetString("...")</c> in helpers, the messages and display names of
/// attributes, <c>pagetto.t('...')</c> in the scripts, and <c>UiText("...")</c> in the feed type
/// definitions of PaGetto.Core.
/// </summary>
public class UiTextFacts
{
    private const string CSharpString = "\"((?:[^\"\\\\]|\\\\.)*)\"";

    private static readonly Regex[] CSharpPatterns =
    [
        new(@"\b(?:T|_text)\s*\[\s*" + CSharpString),
        new(@"\b(?:T|_?text)\.GetString\(\s*" + CSharpString),
        new(@"^\s*\[.*\bErrorMessage\s*=\s*" + CSharpString, RegexOptions.Multiline),
        new(@"\bDisplay\(\s*Name\s*=\s*" + CSharpString),
    ];

    private static readonly Regex ScriptPattern = new(@"\bpagetto\.t\(\s*'((?:[^'\\]|\\.)*)'");

    private static readonly Regex FeedTypePattern = new(@"\bUiText\(" + CSharpString);

    private static readonly Regex Placeholder = new(@"\{\d+\}");

    private static readonly Regex Tag = new(@"</?[a-zA-Z][^>]*>");

    private static readonly string WebProject = FindWebProject();

    private static readonly Lazy<IReadOnlySet<string>> UsedTexts = new(FindUsedTexts);

    public static TheoryData<string> Translations()
    {
        var data = new TheoryData<string>();
        foreach (var language in UiLanguages.All.Where(language => language != UiLanguages.Default))
        {
            data.Add(language.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void TranslatesEveryText(string language)
    {
        var translations = ReadTranslations(language);

        var missing = UsedTexts.Value.Where(text => !translations.ContainsKey(text)).Order(StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0, $"UiText.{language}.resx has no translation of:\n" + string.Join("\n", missing));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void TranslatesOnlyUsedTexts(string language)
    {
        var unused = ReadTranslations(language).Keys.Where(text => !UsedTexts.Value.Contains(text)).Order(StringComparer.Ordinal).ToList();

        Assert.True(unused.Count == 0, $"UiText.{language}.resx translates text that is no longer used:\n" + string.Join("\n", unused));
    }

    [Fact]
    public void UsesTextsThatDifferInMoreThanCase()
    {
        // Resource names are case-insensitive: of two that differ only in case, the build keeps one.
        var clashes = UsedTexts.Value
            .GroupBy(text => text, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => string.Join(" / ", group))
            .ToList();

        Assert.True(clashes.Count == 0, "These texts differ only in case, so one can't be translated:\n" + string.Join("\n", clashes));
    }

    [Theory]
    [MemberData(nameof(Translations))]
    public void KeepsPlaceholdersAndMarkup(string language)
    {
        var broken = ReadTranslations(language)
            .Where(entry => !SameParts(Placeholder, entry.Key, entry.Value) || !SameParts(Tag, entry.Key, entry.Value))
            .Select(entry => entry.Key)
            .ToList();

        Assert.True(broken.Count == 0, $"UiText.{language}.resx changes the placeholders or tags of:\n" + string.Join("\n", broken));
    }

    [Fact]
    public void GivesTheScriptsTheirText()
    {
        var layout = File.ReadAllText(Path.Combine(WebProject, "Pages", "Shared", "_Layout.cshtml"));

        var missing = FindScriptTexts()
            .Where(text => !layout.Contains($"[\"{text}\"] = T.GetString(\"{text}\")", StringComparison.Ordinal))
            .ToList();

        Assert.True(missing.Count == 0, "window.pagettoText in _Layout.cshtml lacks:\n" + string.Join("\n", missing));
    }

    private static bool SameParts(Regex pattern, string text, string translation)
    {
        var expected = pattern.Matches(text).Select(match => match.Value).Order(StringComparer.Ordinal);
        var actual = pattern.Matches(translation).Select(match => match.Value).Order(StringComparer.Ordinal);

        return expected.SequenceEqual(actual);
    }

    private static Dictionary<string, string> ReadTranslations(string language)
    {
        var resx = XDocument.Load(Path.Combine(WebProject, "Localization", $"UiText.{language}.resx"));

        return resx.Root!.Elements("data").ToDictionary(
            data => (string)data.Attribute("name"),
            data => (string)data.Element("value"),
            StringComparer.Ordinal);
    }

    private static IReadOnlySet<string> FindUsedTexts()
    {
        var texts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(WebProject, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cshtml", StringComparison.Ordinal) || file.EndsWith(".cs", StringComparison.Ordinal))
            .Where(file => !IsBuildOutput(file)))
        {
            var source = File.ReadAllText(file);
            foreach (var pattern in CSharpPatterns)
            {
                foreach (Match match in pattern.Matches(source))
                {
                    texts.Add(Unescape(match.Groups[1].Value));
                }
            }
        }

        texts.UnionWith(FindScriptTexts());

        var core = Path.Combine(WebProject, "..", "PaGetto.Core");
        foreach (var file in Directory.EnumerateDirectories(core).SelectMany(folder => Directory.EnumerateFiles(folder, "*FeedType.cs")))
        {
            texts.UnionWith(FeedTypePattern.Matches(File.ReadAllText(file)).Select(match => Unescape(match.Groups[1].Value)));
        }

        return texts;
    }

    private static List<string> FindScriptTexts()
    {
        return Directory.EnumerateFiles(Path.Combine(WebProject, "wwwroot", "js"), "*.js")
            .SelectMany(file => ScriptPattern.Matches(File.ReadAllText(file)))
            .Select(match => Unescape(match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static string Unescape(string literal)
    {
        return Regex.Replace(literal, @"\\(.)", match => match.Groups[1].Value);
    }

    private static bool IsBuildOutput(string file)
    {
        var relative = Path.GetRelativePath(WebProject, file).Replace('\\', '/');

        return relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal);
    }

    private static string FindWebProject()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var project = Path.Combine(directory.FullName, "src", "PaGetto.Web");
            if (File.Exists(Path.Combine(project, "PaGetto.Web.csproj")))
            {
                return project;
            }
        }

        throw new InvalidOperationException("The source of PaGetto.Web was not found above " + AppContext.BaseDirectory);
    }
}
