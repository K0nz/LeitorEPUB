using LeitorEPUB.Helpers;
using LeitorEPUB.Services;
using Newtonsoft.Json.Linq;

namespace LeitorEPUB.Tests;

public class LinuxLanguageOverrideTests
{
    private static readonly string[] Codes =
    {
        "ar", "de", "en", "es", "fr", "hi", "it", "jp", "ko", "pt", "ru", "zh"
    };

    private static Dictionary<string, string> ReadFlat(string code)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Resources", "Languages", code + ".json");
        var root = JObject.Parse(File.ReadAllText(path));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(root, string.Empty, result);
        return result;
    }

    private static void Flatten(JObject obj, string prefix, Dictionary<string, string> target)
    {
        foreach (var property in obj.Properties())
        {
            var key = string.IsNullOrEmpty(prefix) ? property.Name : prefix + "_" + property.Name;
            if (property.Value is JObject nested)
                Flatten(nested, key, target);
            else
                target[key] = property.Value.ToString();
        }
    }

    [Fact]
    public void EveryLanguageOverrideHasSameKeySetAsBase()
    {
        var expected = ReadFlat("pt").Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        Assert.Equal(121, expected.Length);

        foreach (var code in Codes)
        {
            var keys = ReadFlat(code).Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
            Assert.True(expected.SequenceEqual(keys), $"Chaves diferentes em {code}.json");
        }
    }

    [Fact]
    public void LinuxSpecificTextsMentionLinuxSpeechStackInsteadOfWindows()
    {
        foreach (var code in Codes)
        {
            var values = ReadFlat(code);
            var about = values["messages_about_text"];
            var selectFailed = values["dialogs_voice_select_failed"];
            var restoreFailed = values["dialogs_voice_restore_failed"];
            var association = values["association_needs_default"];

            Assert.DoesNotContain("Windows", about, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Linux", about, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Windows", selectFailed, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Windows", restoreFailed, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Windows", association, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("MOBI", association, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Markdown", association, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HTML", association, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".txt", association, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("HTML", values["association_done"], StringComparison.OrdinalIgnoreCase);

            // Deve manter os marcadores usados por string.Format.
            Assert.Contains("{0}", selectFailed);
            Assert.Contains("{0}", restoreFailed);
        }
    }

    [Fact]
    public void PortugueseOverrideReflectsSpeechDispatcherAndDesktopAssociation()
    {
        var values = ReadFlat("pt");

        Assert.Contains("speech-dispatcher", values["messages_about_text"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("espeak-ng", values["messages_about_text"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("configurações do sistema", values["association_needs_default"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sistema", values["dialogs_voice_restore_failed"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void LanguageHelperLoadsOverriddenLinuxText()
    {
        var helper = new LanguageHelper();
        Assert.True(helper.LoadLanguage("pt"));
        Assert.Contains("Linux", helper.T("messages_about_text"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("speech-dispatcher", helper.T("messages_about_text"), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ThemeService_NormalizesLightDarkAndSystemWithoutCrashing()
    {
        try
        {
            ThemeService.ApplyTheme("dark");
            Assert.True(ThemeService.IsDarkMode);
            Assert.Equal("dark", ThemeService.CurrentTheme);

            ThemeService.ApplyTheme("light");
            Assert.False(ThemeService.IsDarkMode);
            Assert.Equal("light", ThemeService.CurrentTheme);

            ThemeService.ApplyTheme("system");
            Assert.Equal("system", ThemeService.CurrentTheme);
        }
        finally
        {
            ThemeService.ApplyTheme("system");
        }
    }
}
