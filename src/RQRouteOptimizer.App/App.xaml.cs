using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using RQ.App.ViewModels;
using RQ.Core;
using RQ.Windows;

namespace RQ.App;

public partial class App : Application
{
    /// <summary>O instalador usa este nome para saber que o RQ está aberto.</summary>
    public const string InstanceName = "RQRouteOptimizer.Gui";
    Mutex? mutex; EventWaitHandle? show, play; Tray? tray; MainWindow? window; RqHost? host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, a) => { a.Handled = true; Report(a.Exception); };
        host = new RqHost();
        if (e.Args.Contains("--demo")) { ShutdownMode = ShutdownMode.OnLastWindowClose; OpenDemo(); return; }

        var name = InstanceName + InstanceSuffix(host.Paths.Root); var startPlay = e.Args.Contains("--play");
        mutex = new Mutex(false, name, out var first);
        show = new(false, EventResetMode.AutoReset, name + ".show"); play = new(false, EventResetMode.AutoReset, name + ".play");
        if (!first) { (startPlay ? play : show).Set(); Shutdown(); return; }

        var vm = new MainViewModel(host, new UiServices(Dispatcher, OpenDemo), AppContext.BaseDirectory);
        MainWindow = window = new MainWindow(vm);
        window.Closed += (_, _) => Shutdown();
        vm.WindowRequested += window.Reveal; vm.CloseRequested += window.Close;
        vm.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(vm.SessionActive) && !vm.SessionActive && !window.IsVisible) { window.WindowState = WindowState.Minimized; window.Show(); } };
        tray = new Tray(vm, window); window.Show();
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(window.Reveal), null, -1, false);
        ThreadPool.RegisterWaitForSingleObject(play, (_, _) => Dispatcher.BeginInvoke(() => { window.Reveal(); vm.RequestPlay(); }), null, -1, false);
        try { await vm.StartAsync(startPlay); } catch (Exception x) { Report(x); }
    }

    /// <summary>Só pastas de dados alternativas (testes) recebem sufixo.</summary>
    static string InstanceSuffix(string root) => string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RQ_DATA_ROOT")) ? "" : "." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())))[..12];
    void OpenDemo() { var w = new MainWindow(new MainViewModel(host!, new UiServices(Dispatcher, () => { }), AppContext.BaseDirectory, demo: true)); if (window is not null) w.Owner = window; w.Show(); }

    void Report(Exception e)
    {
        var text = Sanitizer.Clean(e.ToString());
        try { Directory.CreateDirectory(host!.Paths.Root); File.AppendAllText(Path.Combine(host.Paths.Root, "erros-interface.log"), $"{DateTimeOffset.Now:O} {text}\n"); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        MessageBox.Show("Ocorreu um erro inesperado. O jogo e a rede não foram alterados por esta falha.\n\n" + Sanitizer.CleanLine(e.Message) + "\n\nDetalhes: erros-interface.log, na pasta de dados do RQ.", "RQ Route Optimizer", MessageBoxButton.OK, MessageBoxImage.Error);
    }
    protected override void OnExit(ExitEventArgs e) { tray?.Dispose(); mutex?.Dispose(); base.OnExit(e); }
}
