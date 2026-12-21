using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace LeitorEPUB.Services;

/// <summary>
/// Paleta quente da marca aplicada em tempo de execução. A detecção do tema
/// escuro usa as configurações do GNOME (gsettings) e variáveis do ambiente.
/// </summary>
public static class ThemeService
{
    public static bool IsDarkMode { get; private set; }
    public static string CurrentTheme { get; private set; } = "system";

    public static void ApplyTheme(string theme)
    {
        CurrentTheme = theme;
        IsDarkMode = theme switch
        {
            "dark" => true,
            "light" => false,
            "system" => IsSystemDark(),
            _ => false
        };
        UpdateResources();
    }

    private static bool IsSystemDark()
    {
        try
        {
            var colorScheme = RunGsettings("org.gnome.desktop.interface", "color-scheme");
            if (!string.IsNullOrWhiteSpace(colorScheme))
            {
                var value = colorScheme.ToLowerInvariant();
                if (value.Contains("prefer-dark"))
                    return true;
                if (value.Contains("prefer-light"))
                    return false;
            }

            var gtkTheme = RunGsettings("org.gnome.desktop.interface", "gtk-theme");
            if (!string.IsNullOrWhiteSpace(gtkTheme) &&
                gtkTheme.ToLowerInvariant().Contains("dark"))
            {
                return true;
            }

            var envTheme = Environment.GetEnvironmentVariable("GTK_THEME");
            if (!string.IsNullOrWhiteSpace(envTheme) &&
                envTheme.ToLowerInvariant().Contains("dark"))
            {
                return true;
            }
        }
        catch
        {
            // Sem gsettings: segue o tema claro.
        }

        return false;
    }

    private static string? RunGsettings(string schema, string key)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "gsettings",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("get");
            psi.ArgumentList.Add(schema);
            psi.ArgumentList.Add(key);

            using var process = Process.Start(psi);
            if (process == null)
                return null;

            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(600))
            {
                try { process.Kill(true); } catch { }
                return null;
            }

            return output.Trim();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>No Linux a barra de título pertence ao gerenciador de janelas.</summary>
    public static void ApplyTitleBarTheme(Window window)
    {
    }

    private static void UpdateResources()
    {
        var app = Application.Current;
        if (app?.Resources == null)
            return;

        var r = app.Resources;
        if (IsDarkMode)
        {
            r["BackgroundBrush"] = Brush(27, 24, 21);
            r["ForegroundBrush"] = Brush(244, 238, 230);
            r["MutedForegroundBrush"] = Brush(183, 172, 159);
            r["TextBackgroundBrush"] = Brush(36, 32, 28);
            r["ButtonBrush"] = Brush(48, 42, 37);
            r["ButtonHoverBrush"] = Brush(62, 54, 48);
            r["ButtonPressedBrush"] = Brush(75, 65, 57);
            r["FocusBrush"] = Brush(230, 165, 126);
            r["AccentBrush"] = Brush(217, 121, 80);
            r["AccentSoftBrush"] = Brush(83, 54, 42);
            r["BorderBrush"] = Brush(68, 59, 51);
            r["ChoiceBrush"] = Brush(42, 37, 33);
            r["PanelBrush"] = Brush(33, 29, 25);
            r["MenuBackgroundBrush"] = Brush(33, 29, 25);
            r["MenuItemHoverBrush"] = Brush(62, 54, 48);
            r["SubMenuBrush"] = Brush(42, 37, 33);
            r["SubMenuBorderBrush"] = Brush(68, 59, 51);
        }
        else
        {
            r["BackgroundBrush"] = Brush(251, 248, 242);
            r["ForegroundBrush"] = Brush(36, 33, 29);
            r["MutedForegroundBrush"] = Brush(109, 101, 91);
            r["TextBackgroundBrush"] = Brush(255, 253, 248);
            r["ButtonBrush"] = Brush(241, 234, 224);
            r["ButtonHoverBrush"] = Brush(232, 222, 209);
            r["ButtonPressedBrush"] = Brush(220, 208, 192);
            r["FocusBrush"] = Brush(178, 84, 47);
            r["AccentBrush"] = Brush(178, 84, 47);
            r["AccentSoftBrush"] = Brush(240, 216, 203);
            r["BorderBrush"] = Brush(222, 211, 196);
            r["ChoiceBrush"] = Brush(255, 253, 248);
            r["PanelBrush"] = Brush(244, 237, 227);
            r["MenuBackgroundBrush"] = Brush(244, 237, 227);
            r["MenuItemHoverBrush"] = Brush(232, 222, 209);
            r["SubMenuBrush"] = Brush(255, 253, 248);
            r["SubMenuBorderBrush"] = Brush(222, 211, 196);
        }

        app.RequestedThemeVariant = IsDarkMode ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    private static SolidColorBrush Brush(byte r, byte g, byte b) =>
        new(Color.FromRgb(r, g, b));
}
