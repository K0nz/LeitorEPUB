using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LeitorEPUB.Services;

public static class ThemeService
{
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, uint attr, ref int attrValue, int attrSize);

    private const uint DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const uint DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;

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
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            return value is int intValue && intValue == 0;
        }
        catch { return false; }
    }

    public static void ApplyTitleBarTheme(Window window)
    {
        try
        {
            var helper = new System.Windows.Interop.WindowInteropHelper(window);
            var hwnd = helper.EnsureHandle();

            // Precisa enviar 0 no tema claro também; antes a barra ficava
            // escura até reiniciar o aplicativo depois de trocar o tema.
            int useDarkMode = IsDarkMode ? 1 : 0;
            int result = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE,
                ref useDarkMode, sizeof(int));
            if (result != 0)
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD,
                    ref useDarkMode, sizeof(int));
        }
        catch { }
    }

    private static void UpdateResources()
    {
        var app = Application.Current;
        if (app == null) return;
        var resources = app.Resources;
        if (resources == null) return;

        if (IsDarkMode)
        {
            resources["BackgroundBrush"] = new SolidColorBrush(Color.FromRgb(27, 24, 21));
            resources["ForegroundBrush"] = new SolidColorBrush(Color.FromRgb(244, 238, 230));
            resources["MutedForegroundBrush"] = new SolidColorBrush(Color.FromRgb(183, 172, 159));
            resources["TextBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(36, 32, 28));
            resources["ButtonBrush"] = new SolidColorBrush(Color.FromRgb(48, 42, 37));
            resources["ButtonHoverBrush"] = new SolidColorBrush(Color.FromRgb(62, 54, 48));
            resources["ButtonPressedBrush"] = new SolidColorBrush(Color.FromRgb(75, 65, 57));
            resources["FocusBrush"] = new SolidColorBrush(Color.FromRgb(230, 165, 126));
            resources["AccentBrush"] = new SolidColorBrush(Color.FromRgb(217, 121, 80));
            resources["AccentSoftBrush"] = new SolidColorBrush(Color.FromRgb(83, 54, 42));
            resources["BorderBrush"] = new SolidColorBrush(Color.FromRgb(68, 59, 51));
            resources["ChoiceBrush"] = new SolidColorBrush(Color.FromRgb(42, 37, 33));
            resources["PanelBrush"] = new SolidColorBrush(Color.FromRgb(33, 29, 25));
            resources["MenuBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(33, 29, 25));
            resources["MenuItemHoverBrush"] = new SolidColorBrush(Color.FromRgb(62, 54, 48));
            resources["SubMenuBrush"] = new SolidColorBrush(Color.FromRgb(42, 37, 33));
            resources["SubMenuBorderBrush"] = new SolidColorBrush(Color.FromRgb(68, 59, 51));
        }
        else
        {
            resources["BackgroundBrush"] = new SolidColorBrush(Color.FromRgb(251, 248, 242));
            resources["ForegroundBrush"] = new SolidColorBrush(Color.FromRgb(36, 33, 29));
            resources["MutedForegroundBrush"] = new SolidColorBrush(Color.FromRgb(109, 101, 91));
            resources["TextBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(255, 253, 248));
            resources["ButtonBrush"] = new SolidColorBrush(Color.FromRgb(241, 234, 224));
            resources["ButtonHoverBrush"] = new SolidColorBrush(Color.FromRgb(232, 222, 209));
            resources["ButtonPressedBrush"] = new SolidColorBrush(Color.FromRgb(220, 208, 192));
            resources["FocusBrush"] = new SolidColorBrush(Color.FromRgb(178, 84, 47));
            resources["AccentBrush"] = new SolidColorBrush(Color.FromRgb(178, 84, 47));
            resources["AccentSoftBrush"] = new SolidColorBrush(Color.FromRgb(240, 216, 203));
            resources["BorderBrush"] = new SolidColorBrush(Color.FromRgb(222, 211, 196));
            resources["ChoiceBrush"] = new SolidColorBrush(Color.FromRgb(255, 253, 248));
            resources["PanelBrush"] = new SolidColorBrush(Color.FromRgb(244, 237, 227));
            resources["MenuBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(244, 237, 227));
            resources["MenuItemHoverBrush"] = new SolidColorBrush(Color.FromRgb(232, 222, 209));
            resources["SubMenuBrush"] = new SolidColorBrush(Color.FromRgb(255, 253, 248));
            resources["SubMenuBorderBrush"] = new SolidColorBrush(Color.FromRgb(222, 211, 196));
        }

        foreach (Window window in Application.Current.Windows)
        {
            window.InvalidateVisual();
        }
    }
}