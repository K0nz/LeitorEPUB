using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using LeitorEPUB.Models;

namespace LeitorEPUB.Services;

public class SettingsService
{
    private readonly string _progressPath;
    private readonly string _preferencesPath;
    private readonly string _bookmarksPath;
    private readonly string _bookVoicesPath;

    public Dictionary<string, object?> Preferences { get; private set; }

    public SettingsService(string? appDataPath = null)
    {
        var appData = string.IsNullOrWhiteSpace(appDataPath)
            ? Helpers.FileHelper.GetAppDataPath()
            : appDataPath;
        Directory.CreateDirectory(appData);

        _progressPath = Path.Combine(appData, "progress.json");
        _preferencesPath = Path.Combine(appData, "preferences.json");
        _bookmarksPath = Path.Combine(appData, "bookmarks.json");
        _bookVoicesPath = Path.Combine(appData, "book_voices.json");
        Preferences = DefaultPreferences();
        LoadPreferences();
    }

    private static Dictionary<string, object?> DefaultPreferences() => new()
    {
        ["voice"] = null,
        ["speed"] = 1.0,
        ["language"] = "pt",
        ["theme"] = "system"
    };

    private void LoadPreferences()
    {
        try
        {
            if (!File.Exists(_preferencesPath))
                return;

            var json = File.ReadAllText(_preferencesPath);
            var preferences = JsonConvert.DeserializeObject<Dictionary<string, object?>>(json);
            if (preferences == null)
                return;

            foreach (var pair in preferences)
                Preferences[pair.Key] = pair.Value;
        }
        catch
        {
            // Preferências corrompidas não devem impedir o aplicativo de abrir.
        }
    }

    public bool SavePreferences()
    {
        try
        {
            WriteAtomic(_preferencesPath, JsonConvert.SerializeObject(Preferences, Formatting.Indented));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public ReadingProgress? LoadProgress(string filePath, string? bookKey = null)
    {
        try
        {
            if (!File.Exists(_progressPath))
                return null;

            var key = ResolveKey(filePath, bookKey);
            var legacyKey = LegacyKey(filePath);
            var json = File.ReadAllText(_progressPath);
            var data = JsonConvert.DeserializeObject<Dictionary<string, ReadingProgress>>(json);
            if (data == null)
                return null;

            if (data.TryGetValue(key, out var progress))
                return progress;

            // Dados da versão 1.4 e anteriores eram indexados pelo caminho.
            return key != legacyKey && data.TryGetValue(legacyKey, out var legacy)
                ? legacy
                : null;
        }
        catch
        {
            return null;
        }
    }

    public bool SaveProgress(
        string filePath,
        int globalIndex,
        int totalParagraphs,
        double speed,
        string? bookKey = null)
    {
        try
        {
            var key = ResolveKey(filePath, bookKey);
            var legacyKey = LegacyKey(filePath);
            Dictionary<string, ReadingProgress> data;

            if (File.Exists(_progressPath))
            {
                var json = File.ReadAllText(_progressPath);
                data = JsonConvert.DeserializeObject<Dictionary<string, ReadingProgress>>(json)
                       ?? new Dictionary<string, ReadingProgress>();
            }
            else
            {
                data = new Dictionary<string, ReadingProgress>();
            }

            MigrateLegacyEntry(data, key, legacyKey);

            data[key] = new ReadingProgress
            {
                File = filePath,
                GlobalIndex = globalIndex,
                TotalParagraphs = totalParagraphs,
                Speed = speed,
                LastAccess = DateTime.Now
            };

            WriteAtomic(_progressPath, JsonConvert.SerializeObject(data, Formatting.Indented));
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Voz escolhida para este livro. Fica separada do progresso para não se
    /// perder quando a posição é recalculada ou o livro é aberto pela primeira
    /// vez.
    /// </summary>
    public string? LoadBookVoice(string filePath, string? bookKey = null)
    {
        try
        {
            if (!File.Exists(_bookVoicesPath))
                return null;

            var key = ResolveKey(filePath, bookKey);
            var legacyKey = LegacyKey(filePath);
            var json = File.ReadAllText(_bookVoicesPath);
            var data = JsonConvert.DeserializeObject<Dictionary<string, string>>(json);
            if (data == null)
                return null;

            if (data.TryGetValue(key, out var voice))
                return voice;

            return key != legacyKey && data.TryGetValue(legacyKey, out var legacy)
                ? legacy
                : null;
        }
        catch
        {
            return null;
        }
    }

    public bool SaveBookVoice(string filePath, string? voice, string? bookKey = null)
    {
        try
        {
            var key = ResolveKey(filePath, bookKey);
            var legacyKey = LegacyKey(filePath);
            Dictionary<string, string> data;

            if (File.Exists(_bookVoicesPath))
            {
                var json = File.ReadAllText(_bookVoicesPath);
                data = JsonConvert.DeserializeObject<Dictionary<string, string>>(json)
                       ?? new Dictionary<string, string>();
            }
            else
            {
                data = new Dictionary<string, string>();
            }

            MigrateLegacyEntry(data, key, legacyKey);

            if (string.IsNullOrWhiteSpace(voice))
            {
                data.Remove(key);
                if (key != legacyKey)
                    data.Remove(legacyKey);
            }
            else
            {
                data[key] = voice.Trim();
            }

            WriteAtomic(_bookVoicesPath, JsonConvert.SerializeObject(data, Formatting.Indented));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public List<Bookmark> LoadBookmarks(string filePath, string? bookKey = null)
    {
        try
        {
            if (!File.Exists(_bookmarksPath))
                return new List<Bookmark>();

            var key = ResolveKey(filePath, bookKey);
            var legacyKey = LegacyKey(filePath);
            var json = File.ReadAllText(_bookmarksPath);
            var data = JsonConvert.DeserializeObject<Dictionary<string, List<Bookmark>>>(json);
            if (data == null)
                return new List<Bookmark>();

            if (data.TryGetValue(key, out var bookmarks) && bookmarks != null)
                return bookmarks;

            return key != legacyKey &&
                   data.TryGetValue(legacyKey, out var legacy) &&
                   legacy != null
                ? legacy
                : new List<Bookmark>();
        }
        catch
        {
            return new List<Bookmark>();
        }
    }

    public bool SaveBookmarks(
        string filePath,
        IEnumerable<Bookmark> bookmarks,
        string? bookKey = null)
    {
        try
        {
            var key = ResolveKey(filePath, bookKey);
            var legacyKey = LegacyKey(filePath);
            Dictionary<string, List<Bookmark>> data;

            if (File.Exists(_bookmarksPath))
            {
                var json = File.ReadAllText(_bookmarksPath);
                data = JsonConvert.DeserializeObject<Dictionary<string, List<Bookmark>>>(json)
                       ?? new Dictionary<string, List<Bookmark>>();
            }
            else
            {
                data = new Dictionary<string, List<Bookmark>>();
            }

            MigrateLegacyEntry(data, key, legacyKey);

            data[key] = bookmarks?.OrderBy(b => b.GlobalIndex).ToList() ?? new List<Bookmark>();
            WriteAtomic(_bookmarksPath, JsonConvert.SerializeObject(data, Formatting.Indented));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool DeleteAllData()
    {
        var success = true;

        try
        {
            if (File.Exists(_progressPath)) File.Delete(_progressPath);
            if (File.Exists(_preferencesPath)) File.Delete(_preferencesPath);
            if (File.Exists(_bookmarksPath)) File.Delete(_bookmarksPath);
            if (File.Exists(_bookVoicesPath)) File.Delete(_bookVoicesPath);
        }
        catch
        {
            success = false;
        }

        Preferences = DefaultPreferences();
        return success;
    }

    private static string ResolveKey(string filePath, string? bookKey)
    {
        return string.IsNullOrWhiteSpace(bookKey)
            ? LegacyKey(filePath)
            : bookKey.Trim();
    }

    private static string LegacyKey(string filePath) =>
        Helpers.FileHelper.ComputeHash(filePath);

    /// <summary>
    /// Move uma entrada antiga do caminho para a nova identidade do livro,
    /// preservando os dados até que o chamador grave o valor atualizado.
    /// </summary>
    private static void MigrateLegacyEntry<T>(
        Dictionary<string, T> data,
        string key,
        string legacyKey)
    {
        if (key == legacyKey)
            return;

        if (!data.TryGetValue(legacyKey, out var legacy))
            return;

        data.Remove(legacyKey);
        if (!data.ContainsKey(key))
            data[key] = legacy;
    }

    private static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, content, new UTF8Encoding(false));

        try
        {
            if (File.Exists(path))
                File.Replace(temporaryPath, path, null);
            else
                File.Move(temporaryPath, path);
        }
        catch
        {
            // Fallback para sistemas de arquivos que não suportam Replace.
            File.Copy(temporaryPath, path, true);
            File.Delete(temporaryPath);
        }
    }
}
