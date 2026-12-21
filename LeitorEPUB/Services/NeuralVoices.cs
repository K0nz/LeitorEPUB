using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace LeitorEPUB.Services;

/// <summary>
/// Catálogo das vozes neurais opcionais do Windows. O Piper usa os modelos
/// .onnx instalados pelo usuário; o Kokoro usa um catálogo fixo de vozes
/// (o modelo e o arquivo de vozes são baixados por instalar-voz-neural.ps1).
/// </summary>
public sealed class KokoroVoiceSpec
{
    public string EngineVoice { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public CultureInfo Culture { get; init; } = CultureInfo.InvariantCulture;
    public VoiceGender Gender { get; init; }
    public string LanguageTag { get; init; } = string.Empty;
    public string WorkerLang { get; init; } = string.Empty;
    public string Name => NeuralVoiceCatalog.KokoroPrefix + EngineVoice;
}

public static class NeuralVoiceCatalog
{
    public const string KokoroPrefix = "kokoro:";
    public const string PiperPrefix = "piper:";
    public const string DefaultWindowsRootName = "vozes";

    private static readonly IReadOnlyList<KokoroVoiceSpec> KokoroVoices = BuildKokoroCatalog();

    public static IReadOnlyList<KokoroVoiceSpec> Kokoro => KokoroVoices;

    public static List<VoiceInfo> CreateKokoroVoices()
    {
        return KokoroVoices.Select(spec => new VoiceInfo
        {
            Name = spec.Name,
            Description = spec.Description,
            Culture = spec.Culture,
            Gender = spec.Gender,
            LanguageTag = spec.LanguageTag,
            Enabled = true
        }).ToList();
    }

    public static bool IsNeuralVoice(string? voiceName) =>
        !string.IsNullOrWhiteSpace(voiceName) &&
        (voiceName!.StartsWith(KokoroPrefix, StringComparison.OrdinalIgnoreCase) ||
         voiceName.StartsWith(PiperPrefix, StringComparison.OrdinalIgnoreCase));

    public static bool IsKokoroVoice(string? voiceName) =>
        !string.IsNullOrWhiteSpace(voiceName) &&
        voiceName!.StartsWith(KokoroPrefix, StringComparison.OrdinalIgnoreCase);

    public static bool IsPiperVoice(string? voiceName) =>
        !string.IsNullOrWhiteSpace(voiceName) &&
        voiceName!.StartsWith(PiperPrefix, StringComparison.OrdinalIgnoreCase);

    public static KokoroVoiceSpec? FindKokoro(string voiceName)
    {
        if (string.IsNullOrWhiteSpace(voiceName))
            return null;
        return KokoroVoices.FirstOrDefault(v =>
            string.Equals(v.Name, voiceName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(v.EngineVoice, voiceName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Lê o .onnx.json de uma voz Piper e monta a entrada exibida no seletor
    /// de vozes. Também aceita o fallback pelo nome do arquivo.
    /// </summary>
    public static VoiceInfo? ParsePiperVoice(string modelPath, string? configJson)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
            return null;

        var fileName = Path.GetFileNameWithoutExtension(modelPath.Trim());
        if (string.IsNullOrWhiteSpace(fileName))
            return null;

        var fallbackParts = fileName.Split('-');
        var fallbackLang = fallbackParts.Length > 0 ? fallbackParts[0] : string.Empty;
        var fallbackName = fallbackParts.Length > 1 ? fallbackParts[1] : fileName;
        var fallbackQuality = fallbackParts.Length > 2 ? fallbackParts[^1] : string.Empty;

        var langCode = fallbackLang;
        var speakerName = fallbackName;
        var quality = fallbackQuality;

        if (!string.IsNullOrWhiteSpace(configJson))
        {
            try
            {
                var root = JObject.Parse(configJson);
                var configuredLang = root["language"]?["code"]?.ToString();
                if (!string.IsNullOrWhiteSpace(configuredLang))
                    langCode = configuredLang!;

                var numSpeakers = root["num_speakers"]?.Value<int?>() ?? 1;
                if (numSpeakers > 1)
                    quality = string.IsNullOrEmpty(quality) ? "multi" : quality + ", multi";
            }
            catch
            {
                // Um JSON inválido não deve esconder a voz se o nome permitir exibi-la.
            }
        }

        if (string.IsNullOrWhiteSpace(langCode))
            langCode = "und";

        var normalizedLang = langCode.Trim().Replace('_', '-');
        var culture = MakeCulture(normalizedLang);

        // Nome amigável: "faber" -> "Faber"; "eva_k" -> "Eva K".
        var displayVoice = string.Join(" ",
            speakerName.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
        if (string.IsNullOrWhiteSpace(displayVoice))
            displayVoice = "voz";

        var qualityText = QualityLabel(quality);
        var description = string.IsNullOrWhiteSpace(qualityText)
            ? $"Piper {displayVoice} ({normalizedLang})"
            : $"Piper {displayVoice} ({normalizedLang}, {qualityText})";

        return new VoiceInfo
        {
            Name = PiperPrefix + fileName,
            Description = description,
            Culture = culture,
            LanguageTag = normalizedLang,
            Gender = VoiceGender.NotSet,
            Enabled = true
        };
    }

    private static string QualityLabel(string quality)
    {
        return quality.Trim().ToLowerInvariant() switch
        {
            "x_low" => "qualidade mínima",
            "low" => "qualidade baixa",
            "medium" => "qualidade média",
            "high" => "qualidade alta",
            "" => string.Empty,
            var other => other
        };
    }

    private static CultureInfo MakeCulture(string languageTag)
    {
        var tag = (languageTag ?? string.Empty).Trim().Replace('_', '-');
        if (tag.Equals("jp", StringComparison.OrdinalIgnoreCase) ||
            tag.StartsWith("jp-", StringComparison.OrdinalIgnoreCase))
        {
            return new CultureInfo("ja-JP");
        }

        try
        {
            if (!string.IsNullOrWhiteSpace(tag))
                return CultureInfo.GetCultureInfo(tag);
        }
        catch { }

        var neutral = tag.Split('-')[0];
        try
        {
            if (neutral.Equals("jp", StringComparison.OrdinalIgnoreCase)) return new CultureInfo("ja-JP");
            if (neutral.Equals("zh", StringComparison.OrdinalIgnoreCase)) return new CultureInfo("zh-CN");
            if (!string.IsNullOrWhiteSpace(neutral))
                return CultureInfo.GetCultureInfo(neutral);
        }
        catch { }

        return CultureInfo.InvariantCulture;
    }

    private static IReadOnlyList<KokoroVoiceSpec> BuildKokoroCatalog()
    {
        var result = new List<KokoroVoiceSpec>();
        AddGroup(result, "pt-br", "pt-BR", "pt-BR", "feminina", "masculina",
            ("pf_dora", 'f'),
            ("pm_alex", 'm'),
            ("pm_santa", 'm'));
        AddGroup(result, "en-us", "en-US", "en-US", "female", "male",
            ("af_alloy", 'f'), ("af_aoede", 'f'), ("af_bella", 'f'), ("af_heart", 'f'),
            ("af_jessica", 'f'), ("af_kore", 'f'), ("af_nicole", 'f'), ("af_nova", 'f'),
            ("af_river", 'f'), ("af_sarah", 'f'), ("af_sky", 'f'),
            ("am_adam", 'm'), ("am_echo", 'm'), ("am_eric", 'm'), ("am_fenrir", 'm'),
            ("am_liam", 'm'), ("am_michael", 'm'), ("am_onyx", 'm'), ("am_puck", 'm'),
            ("am_santa", 'm'));
        AddGroup(result, "en-gb", "en-GB", "en-GB", "female", "male",
            ("bf_alice", 'f'), ("bf_emma", 'f'), ("bf_isabella", 'f'), ("bf_lily", 'f'),
            ("bm_daniel", 'm'), ("bm_fable", 'm'), ("bm_george", 'm'), ("bm_lewis", 'm'));
        AddGroup(result, "es", "es-ES", "es", "femenina", "masculina",
            ("ef_dora", 'f'), ("em_alex", 'm'), ("em_santa", 'm'));
        AddGroup(result, "fr-fr", "fr-FR", "fr-FR", "féminine", "masculine",
            ("ff_siwis", 'f'));
        AddGroup(result, "hi", "hi-IN", "hi", "female", "male",
            ("hf_alpha", 'f'), ("hf_beta", 'f'), ("hm_omega", 'm'), ("hm_psi", 'm'));
        AddGroup(result, "it", "it-IT", "it-IT", "femminile", "maschile",
            ("if_sara", 'f'), ("im_nicola", 'm'));
        AddGroup(result, "ja", "ja-JP", "ja", "female", "male",
            ("jf_alpha", 'f'), ("jf_gongitsune", 'f'), ("jf_nezumi", 'f'), ("jf_tebukuro", 'f'),
            ("jm_kumo", 'm'));
        return result;
    }

    private static void AddGroup(
        List<KokoroVoiceSpec> target,
        string workerLang,
        string cultureTag,
        string languageTag,
        string femaleWord,
        string maleWord,
        params (string Id, char Gender)[] entries)
    {
        var culture = MakeCulture(cultureTag);
        foreach (var (id, gender) in entries)
        {
            var bare = id.Contains('_') ? id[(id.IndexOf('_') + 1)..] : id;
            var displayName = string.Join(" ",
                bare.Split('_', StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
            var genderWord = gender == 'f' ? femaleWord : maleWord;
            target.Add(new KokoroVoiceSpec
            {
                EngineVoice = id,
                DisplayName = displayName,
                Description = $"Kokoro {displayName} ({cultureTag}, {genderWord})",
                Culture = culture,
                Gender = gender == 'f' ? VoiceGender.Female : VoiceGender.Male,
                LanguageTag = languageTag,
                WorkerLang = workerLang
            });
        }
    }
}

public sealed class PiperVoiceModel
{
    public VoiceInfo Voice { get; init; } = new();
    public string ModelPath { get; init; } = string.Empty;
}

public sealed class PiperInstall
{
    public string PythonPath { get; init; } = string.Empty;
    public string WorkerScript { get; init; } = string.Empty;
    public string VoicesDirectory { get; init; } = string.Empty;
    public List<PiperVoiceModel> Voices { get; init; } = new();
}

public sealed class KokoroInstall
{
    public string PythonPath { get; init; } = string.Empty;
    public string WorkerScript { get; init; } = string.Empty;
    public string ModelPath { get; init; } = string.Empty;
    public string VoicesPath { get; init; } = string.Empty;
}

public sealed class NeuralInstallations
{
    public string Root { get; init; } = string.Empty;
    public PiperInstall? Piper { get; init; }
    public KokoroInstall? Kokoro { get; init; }

    public static NeuralInstallations Discover()
    {
        return Discover(GetDefaultRoot(), GetDefaultScriptsDir());
    }

    public static string GetDefaultRoot()
    {
        var envRoot = Environment.GetEnvironmentVariable("LEITOREPUB_VOZES_DIR");
        if (!string.IsNullOrWhiteSpace(envRoot))
            return envRoot!;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = AppContext.BaseDirectory;
        return Path.Combine(localAppData, "LeitorEPUB", NeuralVoiceCatalog.DefaultWindowsRootName);
    }

    public static string GetDefaultScriptsDir()
    {
        var envScripts = Environment.GetEnvironmentVariable("LEITOREPUB_NEURAL_SCRIPTS");
        if (!string.IsNullOrWhiteSpace(envScripts))
            return envScripts!;
        return Path.Combine(AppContext.BaseDirectory, "Resources", "Neural");
    }

    /// <summary>
    /// Descobre instalações no layout do Windows (Scripts\python.exe). O
    /// parâmetro <paramref name="useWindowsVenv"/> permite testar os dois
    /// layouts sem depender do sistema operacional.
    /// </summary>
    public static NeuralInstallations Discover(
        string root, string scriptsDir, bool useWindowsVenv = true)
    {
        var piperScript = Path.Combine(scriptsDir, "piper_worker.py");
        var kokoroScript = Path.Combine(scriptsDir, "kokoro_worker.py");
        var pythonParts = useWindowsVenv
            ? new[] { "venv", "Scripts", "python.exe" }
            : new[] { "venv", "bin", "python" };

        static string PythonIn(string rootDir, string[] parts)
        {
            var path = rootDir;
            foreach (var part in parts)
                path = Path.Combine(path, part);
            return path;
        }

        PiperInstall? piper = null;
        var piperRoot = Path.Combine(root, "piper");
        var piperPython = PythonIn(piperRoot, pythonParts);
        var piperVoicesDir = Path.Combine(piperRoot, "vozes");
        if (File.Exists(piperPython) && File.Exists(piperScript) && Directory.Exists(piperVoicesDir))
        {
            var models = new List<PiperVoiceModel>();
            foreach (var modelPath in Directory.EnumerateFiles(piperVoicesDir, "*.onnx")
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var configPath = modelPath + ".json";
                if (!File.Exists(configPath))
                    continue;

                string configJson = string.Empty;
                try { configJson = File.ReadAllText(configPath); } catch { }
                var voice = NeuralVoiceCatalog.ParsePiperVoice(modelPath, configJson);
                if (voice == null)
                    continue;

                models.Add(new PiperVoiceModel { Voice = voice, ModelPath = modelPath });
            }

            if (models.Count > 0)
            {
                piper = new PiperInstall
                {
                    PythonPath = piperPython,
                    WorkerScript = piperScript,
                    VoicesDirectory = piperVoicesDir,
                    Voices = models
                };
            }
        }

        KokoroInstall? kokoro = null;
        var kokoroRoot = Path.Combine(root, "kokoro");
        var kokoroPython = PythonIn(kokoroRoot, pythonParts);
        var kokoroModel = Path.Combine(kokoroRoot, "modelos", "kokoro-v1.0.onnx");
        var kokoroVoices = Path.Combine(kokoroRoot, "modelos", "voices-v1.0.bin");
        if (File.Exists(kokoroPython) && File.Exists(kokoroScript) &&
            File.Exists(kokoroModel) && File.Exists(kokoroVoices))
        {
            kokoro = new KokoroInstall
            {
                PythonPath = kokoroPython,
                WorkerScript = kokoroScript,
                ModelPath = kokoroModel,
                VoicesPath = kokoroVoices
            };
        }

        return new NeuralInstallations { Root = root, Piper = piper, Kokoro = kokoro };
    }
}
