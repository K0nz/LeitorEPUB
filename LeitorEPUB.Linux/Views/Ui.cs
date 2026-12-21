using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LeitorEPUB.Views;

/// <summary>Pequenos atalhos para montar a interface Avalonia em código.</summary>
internal static class Ui
{
    public static string CurrentLanguage { get; set; } = "pt";

    private static readonly Dictionary<string, Dictionary<string, string>> Common = new()
    {
        ["pt"] = new() { ["ok"] = "OK", ["yes"] = "Sim", ["no"] = "Não", ["cancel"] = "Cancelar" },
        ["en"] = new() { ["ok"] = "OK", ["yes"] = "Yes", ["no"] = "No", ["cancel"] = "Cancel" },
        ["es"] = new() { ["ok"] = "OK", ["yes"] = "Sí", ["no"] = "No", ["cancel"] = "Cancelar" },
        ["fr"] = new() { ["ok"] = "OK", ["yes"] = "Oui", ["no"] = "Non", ["cancel"] = "Annuler" },
        ["de"] = new() { ["ok"] = "OK", ["yes"] = "Ja", ["no"] = "Nein", ["cancel"] = "Abbrechen" },
        ["it"] = new() { ["ok"] = "OK", ["yes"] = "Sì", ["no"] = "No", ["cancel"] = "Annulla" },
        ["ar"] = new() { ["ok"] = "حسنًا", ["yes"] = "نعم", ["no"] = "لا", ["cancel"] = "إلغاء" },
        ["hi"] = new() { ["ok"] = "ठीक", ["yes"] = "हाँ", ["no"] = "नहीं", ["cancel"] = "रद्द करें" },
        ["zh"] = new() { ["ok"] = "确定", ["yes"] = "是", ["no"] = "否", ["cancel"] = "取消" },
        ["jp"] = new() { ["ok"] = "OK", ["yes"] = "はい", ["no"] = "いいえ", ["cancel"] = "キャンセル" },
        ["ko"] = new() { ["ok"] = "확인", ["yes"] = "예", ["no"] = "아니요", ["cancel"] = "취소" },
        ["ru"] = new() { ["ok"] = "ОК", ["yes"] = "Да", ["no"] = "Нет", ["cancel"] = "Отмена" }
    };

    public static string CommonText(string key)
    {
        if (Common.TryGetValue(CurrentLanguage, out var map) && map.TryGetValue(key, out var value))
            return value;
        return Common["en"].TryGetValue(key, out var en) ? en : key;
    }

    public static TextBlock Text(
        string text = "",
        double fontSize = 13,
        FontWeight? weight = null,
        string classes = null!,
        bool wrap = false,
        TextAlignment? align = null)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (weight.HasValue)
            block.FontWeight = weight.Value;
        if (align.HasValue)
            block.TextAlignment = align.Value;
        if (!string.IsNullOrEmpty(classes))
        {
            foreach (var cls in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                block.Classes.Add(cls);
        }
        return block;
    }

    public static Button Button(
        string content,
        Action click,
        string classes = "control",
        double width = double.NaN,
        double height = double.NaN,
        double minWidth = 0,
        double fontSize = 13)
    {
        var button = new Button
        {
            Content = content,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!double.IsNaN(width)) button.Width = width;
        if (!double.IsNaN(height)) button.Height = height;
        if (minWidth > 0) button.MinWidth = minWidth;
        button.FontSize = fontSize;
        if (!string.IsNullOrEmpty(classes))
        {
            foreach (var cls in classes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                button.Classes.Add(cls);
        }
        button.Click += (_, _) => click();
        return button;
    }

    public static void SetTip(Control control, string tip) => ToolTip.SetTip(control, tip);

    public static void SetName(Control control, string name) => AutomationProperties.SetName(control, name);

    public static void InitDialog(Window window, string title, double width, double height, double minWidth, double minHeight)
    {
        window.Title = title;
        window.Width = width;
        window.Height = height;
        window.MinWidth = minWidth;
        window.MinHeight = minHeight;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.ShowInTaskbar = false;
    }

    public static StackPanel Row(double spacing, params Control?[] children)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = spacing,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var child in children)
        {
            if (child != null)
                panel.Children.Add(child);
        }
        return panel;
    }
}
