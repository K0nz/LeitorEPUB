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

    public Dictionary<string, object?> Preferences { get; private set; }

    public SettingsService()
    {
        var appData = Helpers.FileHelper.GetAppDataPath();
        _progressPath = Path.Combine(appData, "progress.json");
        _preferencesPath = Path.Combine(appData, "preferences.json");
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

    public ReadingProgress? LoadProgress(string filePath)
    {
        try
        {
            if (!File.Exists(_progressPath))
                return null;

            var hash = Helpers.FileHelper.ComputeHash(filePath);
            var json = File.ReadAllText(_progressPath);
            var data = JsonConvert.DeserializeObject<Dictionary<string, ReadingProgress>>(json);
            return data != null && data.TryGetValue(hash, out var progress) ? progress : null;
        }
        catch
        {
            return null;
        }
    }

    public bool SaveProgress(string filePath, int globalIndex, int totalParagraphs, double speed)
    {
        try
        {
            var hash = Helpers.FileHelper.ComputeHash(filePath);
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

            data[hash] = new ReadingProgress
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

    public bool DeleteAllData()
    {
        var success = true;

        try
        {
            if (File.Exists(_progressPath)) File.Delete(_progressPath);
            if (File.Exists(_preferencesPath)) File.Delete(_preferencesPath);
        }
        catch
        {
            success = false;
        }

        Preferences = DefaultPreferences();
        return success;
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
