using System;
using System.Windows;
using System.Windows.Threading;
using LeitorEPUB.Helpers;

namespace LeitorEPUB;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var window = new MainWindow();
        MainWindow = window;

        // "Abrir com" do Explorer entrega o caminho em e.Args. A abertura
        // espera o Loaded para não competir com a restauração de velocidade.
        var initialFile = FileDropHelper.GetFirstEpubPath(e.Args);
        if (initialFile != null)
            window.Loaded += (s, args) => window.OpenFromShell(initialFile);

        window.Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Write(e.Exception.ToString());

        MessageBox.Show(
            "Ocorreu um erro inesperado no Leitor EPUB. O aplicativo será fechado.\n\n" +
            e.Exception.Message,
            "Leitor EPUB",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        e.Handled = true;
        Shutdown(1);
    }
}
