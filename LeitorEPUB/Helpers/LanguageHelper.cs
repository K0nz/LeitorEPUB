using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LeitorEPUB.Helpers;

public class LanguageHelper
{
    private Dictionary<string, string> _strings = new();
    private Dictionary<string, string> _fallbackStrings = new();
    private string _currentLanguage = "pt";

    public string CurrentLanguage => _currentLanguage;

    public LanguageHelper()
    {
        TryLoadLanguage("pt", out var fallback);
        _fallbackStrings = fallback;
        _strings = new Dictionary<string, string>(fallback);
    }

    /// <summary>
    /// Carrega um idioma. Retorna false e mantém o idioma atual se o arquivo
    /// estiver ausente ou inválido, em vez de derrubar o aplicativo.
    /// </summary>
    public bool LoadLanguage(string languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
            return false;

        if (!TryLoadLanguage(languageCode, out var strings))
            return false;

        _strings = strings;
        _currentLanguage = languageCode;
        return true;
    }

    private static bool TryLoadLanguage(string languageCode, out Dictionary<string, string> strings)
    {
        strings = new Dictionary<string, string>();

        try
        {
            var baseDirectory = AppContext.BaseDirectory;
            if (string.IsNullOrEmpty(baseDirectory))
            {
                baseDirectory = Path.GetDirectoryName(
                    System.Reflection.Assembly.GetExecutingAssembly().Location) ?? string.Empty;
            }

            var path = Path.Combine(baseDirectory, "Resources", "Languages", languageCode + ".json");
            if (!File.Exists(path))
                path = Path.Combine(Directory.GetCurrentDirectory(), "Resources", "Languages", languageCode + ".json");

            if (!File.Exists(path))
                return false;

            var json = File.ReadAllText(path);
            var token = JToken.Parse(json);

            if (token is not JObject jObject)
                return false;

            var isHierarchical = jObject.Properties().Any(p => p.Value is JObject);
            if (isHierarchical)
            {
                FlattenJson(jObject, string.Empty, strings);
            }
            else
            {
                var data = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
                if (data == null)
                    return false;

                strings = data;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void FlattenJson(JObject obj, string prefix, Dictionary<string, string> target)
    {
        foreach (var property in obj.Properties())
        {
            var key = string.IsNullOrEmpty(prefix) ? property.Name : $"{prefix}_{property.Name}";

            if (property.Value is JObject nestedObject)
            {
                FlattenJson(nestedObject, key, target);
            }
            else if (property.Value is JValue value)
            {
                target[key] = value.Value?.ToString() ?? string.Empty;
            }
        }
    }

    public string T(string key, params object[] args)
    {
        var text = _strings.TryGetValue(key, out var value)
            ? value
            : _fallbackStrings.TryGetValue(key, out var fallback)
                ? fallback
                : key;

        if (args != null && args.Length > 0)
        {
            try { return string.Format(text, args); }
            catch { return text; }
        }

        return text;
    }
}
