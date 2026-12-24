using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LeitorEPUB.Helpers;
using Newtonsoft.Json.Linq;

namespace LeitorEPUB.Tests;

public class LanguageHelperTests
{
    public static IEnumerable<object[]> LanguageCodes => new[]
    {
        new object[] { "pt" }, new object[] { "en" }, new object[] { "es" },
        new object[] { "fr" }, new object[] { "de" }, new object[] { "it" },
        new object[] { "ar" }, new object[] { "hi" }, new object[] { "zh" },
        new object[] { "jp" }, new object[] { "ko" }, new object[] { "ru" }
    };

    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void EveryLanguageFileLoadsAndHasTheSameKeys(string code)
    {
        var helper = new LanguageHelper();

        Assert.True(helper.LoadLanguage(code), $"Falha ao carregar {code}.json");
        Assert.Equal(code, helper.CurrentLanguage);

        var expected = ReadKeys("pt");
        var actual = ReadKeys(code);
        var missing = expected.Except(actual, StringComparer.Ordinal).ToList();

        Assert.True(missing.Count == 0,
            $"{code}.json não possui: {string.Join(", ", missing)}");
    }

    [Fact]
    public void LoadLanguage_InvalidCodeKeepsCurrentLanguage()
    {
        var helper = new LanguageHelper();
        Assert.True(helper.LoadLanguage("en"));

        var loaded = helper.LoadLanguage("xx");

        Assert.False(loaded);
        Assert.Equal("en", helper.CurrentLanguage);
        Assert.Equal("File", helper.T("menu_file"));
    }

    [Theory]
    [MemberData(nameof(LanguageCodes))]
    public void AssociationMessagesMentionOnlyAssociableBookFormats(string code)
    {
        var helper = new LanguageHelper();
        Assert.True(helper.LoadLanguage(code));

        foreach (var key in new[] { "association_done", "association_needs_default" })
        {
            var message = helper.T(key);
            Assert.Contains("EPUB", message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("MOBI", message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("AZW3", message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Markdown", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HTML", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".txt", message, StringComparison.OrdinalIgnoreCase);
        }

        var title = helper.T("association_title");
        Assert.DoesNotContain(".epub", title, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnknownKeyReturnsTheKeyInsteadOfThrowing()
    {
        var helper = new LanguageHelper();
        Assert.True(helper.LoadLanguage("en"));

        Assert.Equal("chave_que_nao_existe", helper.T("chave_que_nao_existe"));
        Assert.Equal("File", helper.T("menu_file"));
    }

    private static HashSet<string> ReadKeys(string code)
    {
        var path = Path.Combine(
            AppContext.BaseDirectory, "Resources", "Languages", code + ".json");
        var root = JObject.Parse(File.ReadAllText(path));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        Flatten(root, string.Empty, keys);
        return keys;
    }

    private static void Flatten(JObject obj, string prefix, HashSet<string> keys)
    {
        foreach (var property in obj.Properties())
        {
            var key = string.IsNullOrEmpty(prefix)
                ? property.Name
                : prefix + "_" + property.Name;

            if (property.Value is JObject nested)
                Flatten(nested, key, keys);
            else
                keys.Add(key);
        }
    }
}
