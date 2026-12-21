using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LeitorEPUB.Views;

/// <summary>Caixa de mensagem própria, com a mesma aparência do aplicativo.</summary>
public sealed class MessageDialog : Window
{
    private MessageDialog(string message, string title, bool yesNo, bool error)
    {
        Ui.InitDialog(this, title, 470, 280, 340, 190);
        SizeToContent = SizeToContent.Manual;
        CanResize = true;

        var body = Ui.Text(message, 14, wrap: true);
        body.VerticalAlignment = VerticalAlignment.Top;
        body.TextWrapping = TextWrapping.Wrap;
        if (error)
            body.Classes.Add("accent");

        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Padding = new Thickness(4)
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 10,
            Margin = new Thickness(0, 14, 0, 0)
        };

        var text = Ui.CommonText(error ? "ok" : yesNo ? "yes" : "ok");
        var ok = Ui.Button(text, () => Close(true), "control", minWidth: 88, height: 32);
        ok.IsDefault = true;
        if (!yesNo)
            ok.IsCancel = true;
        buttons.Children.Add(ok);

        if (yesNo)
        {
            var no = Ui.Button(Ui.CommonText("no"), () => Close(false), "control", minWidth: 88, height: 32);
            no.IsCancel = true;
            buttons.Children.Add(no);
        }

        var grid = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            Margin = new Thickness(18)
        };
        grid.Children.Add(scroll);
        Grid.SetRow(buttons, 1);
        grid.Children.Add(buttons);
        Content = grid;

        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape && yesNo)
            {
                Close(false);
                e.Handled = true;
            }
        };
    }

    /// <summary>Retorna true quando o usuário confirma (OK ou Sim).</summary>
    public static Task<bool> ShowAsync(Window? owner, string message, string title, bool yesNo = false, bool error = false)
    {
        var dialog = new MessageDialog(message, title, yesNo, error);
        if (owner != null && owner.IsVisible)
            return dialog.ShowDialog<bool>(owner);
        dialog.Show();
        return Task.FromResult(true);
    }

    public static void ShowFireAndForget(Window? owner, string message, string title, bool error = false)
    {
        // Usado apenas em callbacks de eventos que não podem aguardar.
        var dialog = new MessageDialog(message, title, false, error);
        if (owner != null && owner.IsVisible)
        {
            _ = dialog.ShowDialog<bool>(owner);
        }
        else
        {
            dialog.Show();
        }
    }
}
