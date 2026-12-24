using System.Runtime.ExceptionServices;
using System.Windows;
using LeitorEPUB.Helpers;
using LeitorEPUB.Models;
using LeitorEPUB.Services;
using LeitorEPUB.Views;

namespace LeitorEPUB.Tests;

public class DialogResourceTests
{
    private static IEnumerable<(string Name, Func<Window> Factory)> DialogFactories()
    {
        yield return ("VoiceSelectionDialog", () => new VoiceSelectionDialog(new List<VoiceInfo>(), null));
        yield return ("SearchDialog", () => new SearchDialog(Array.Empty<string>(), Array.Empty<Chapter>(), new LanguageHelper()));
        yield return ("BookmarksDialog", () => new BookmarksDialog(Array.Empty<Bookmark>(), 0, new LanguageHelper()));
        yield return ("TypographyDialog", () => new TypographyDialog(new TypographySettings(), new LanguageHelper()));
    }

    [Fact]
    public void Dialogs_LoadCompiledXamlAndIcon()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Os diálogos usam estilos de App.xaml (StaticResource), então o
                // aplicativo precisa existir para carregar os recursos globais.
                var app = new App();
                app.InitializeComponent();

                foreach (var (name, factory) in DialogFactories())
                {
                    var dialog = factory();
                    Assert.NotNull(dialog.Icon);
                    Assert.True(dialog.Icon.Width > 0, name + " icon has no width");
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA thread timed out");

        if (failure != null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
