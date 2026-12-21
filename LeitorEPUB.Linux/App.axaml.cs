using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using LeitorEPUB.Helpers;
using LeitorEPUB.Services;

namespace LeitorEPUB;

public partial class App : Application
{
    private SingleInstanceHelper? _singleInstance;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? Array.Empty<string>();
            var initialFile = FileDropHelper.GetFirstEpubPath(args);

            _singleInstance = new SingleInstanceHelper();
            if (!_singleInstance.IsFirstInstance &&
                SingleInstanceHelper.TrySend(initialFile, TimeSpan.FromSeconds(3)))
            {
                // Entrega o arquivo à instância aberta e encerra sem criar
                // outra janela. Sair aqui evita iniciar o Dispatcher já desligado.
                Environment.Exit(0);
                return;
            }

            ThemeService.ApplyTheme("system");
            var window = new MainWindow();
            desktop.MainWindow = window;
            window.Opened += (_, _) =>
            {
                if (initialFile != null)
                    window.OpenFromShell(initialFile);
            };
            window.Show();

            _singleInstance.StartListening(path => Dispatcher.UIThread.Post(() =>
            {
                window.ActivateReaderWindow();
                if (!string.IsNullOrWhiteSpace(path))
                    window.OpenFromShell(path);
            }));

            desktop.Exit += (_, _) => _singleInstance?.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
