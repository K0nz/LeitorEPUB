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
    private SingleInstanceHelper? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        // "Abrir com" do Explorer entrega o caminho em e.Args.
        var initialFile = FileDropHelper.GetFirstBookPath(e.Args);

        _singleInstance = new SingleInstanceHelper();
        if (!_singleInstance.IsFirstInstance)
        {
            // O Windows abriu outro .epub com o leitor já em execução: entrega
            // o arquivo à janela existente e evita duas sessões concorrentes.
            if (SingleInstanceHelper.TrySend(initialFile, TimeSpan.FromSeconds(3)))
            {
                Shutdown();
                return;
            }
        }

        var window = new MainWindow();
        MainWindow = window;

        // A abertura espera o Loaded para não competir com a restauração de
        // velocidade e da geometria da janela.
        if (initialFile != null)
            window.Loaded += (s, args) => window.OpenFromShell(initialFile);

        window.Show();

        _singleInstance.StartListening(path => Dispatcher.BeginInvoke(new Action(() =>
        {
            window.ActivateReaderWindow();
            if (!string.IsNullOrWhiteSpace(path))
                window.OpenFromShell(path);
        })));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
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
