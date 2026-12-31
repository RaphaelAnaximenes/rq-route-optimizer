using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RQ.App.ViewModels;
using RQ.Core;
using RQ.Windows;
using RQ.Windows.Tests;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace RQ.App.Tests;

/// <summary>Uma única thread STA com os recursos e temas reais e coleta de erros de binding.</summary>
public static class UiThread
{
    static readonly Dispatcher Ui = Start();
    public static readonly List<string> BindingErrors = [];
    static Dispatcher Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            // Application comum com os mesmos dicionários: criar RQ.App.App abriria a janela real e a pasta de dados do usuário.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var x in new[] { "Resources/Strings.pt-BR", "Themes/Theme", "Views/Overlays" }) app.Resources.MergedDictionaries.Add(new() { Source = new($"/RQRouteOptimizer;component/{x}.xaml", UriKind.Relative) });
            PresentationTraceSources.Refresh(); PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning; PresentationTraceSources.DataBindingSource.Listeners.Add(new Collector());
            ready.SetResult(Dispatcher.CurrentDispatcher); Dispatcher.Run();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); t.Start(); return ready.Task.GetAwaiter().GetResult();
    }
    sealed class Collector : TraceListener { public override void Write(string? m) { } public override void WriteLine(string? m) => BindingErrors.Add(m ?? ""); }
    public static async Task Run(Func<Task> body) => await await Ui.InvokeAsync(body).Task.WaitAsync(TimeSpan.FromSeconds(90));
    public static Task Idle() => Ui.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
    public static async Task Until(Func<bool> done, int seconds = 40)
    { var w = Stopwatch.StartNew(); while (!done()) { if (w.Elapsed.TotalSeconds > seconds) throw new TimeoutException(); await Task.Delay(30); } await Idle(); }
}

public sealed class FakeUi : IUi
{
    public string? File; public string Copied = ""; public readonly List<string> Opened = []; public int Demos;
    readonly Dispatcher d = Dispatcher.CurrentDispatcher;
    public string? PickFile(string t, string f) => File;
    public string? PickFolder(string t) => null;
    public void Copy(string t) => Copied = t;
    public void OpenFolder(string p) => Opened.Add(p);
    public void OpenProgram(string p) => Opened.Add(p);
    public void OpenDemo() => Demos++;
    public void Post(Action a) => d.BeginInvoke(a);
}

/// <summary>Conta qualquer tentativa de sair para a rede.</summary>
public sealed class NoNetwork : ILatencyProbe, ITraceService
{
    public int Calls; public RouteObservation? Route;
    public Task<ProbeSample> ProbeAsync(System.Net.IPEndPoint t, TimeSpan x, CancellationToken c) { Calls++; throw new InvalidOperationException("rede proibida no teste"); }
    public Task<RouteObservation> TraceAsync(System.Net.IPAddress d, string? f, CancellationToken c) { Calls++; return Route is null ? throw new InvalidOperationException("rede proibida no teste") : Task.FromResult(Route); }
}

public sealed class Rig : IDisposable
{
    public readonly TempFolder Folder = new(); public readonly FakeUi Ui = new(); public readonly NoNetwork Net = new(); public readonly RqHost Host; public MainViewModel Vm = null!; public MainWindow? Window;
    public string AppFolder => Folder.File("App RQ");
    public Rig() { Host = new(new AppPaths(Folder.File("dados"))) { Probe = Net, Trace = Net }; }
    public AppSettings Configure(int startMs = 300, int runMs = 2500, bool cmd = false)
    {
        var (l, g) = Env.Mock(Folder.File("Jogo Ação"), startMs, runMs);
        var s = new AppSettings { Launcher = Env.Target(l), GameProcess = new("rqmock.exe", g), ShowCmd = cmd, GameWaitTimeoutSeconds = 30, AutoExportReport = true }; Host.Settings.Save(s); return s;
    }
    public void CopyCli() { Env.Copy(Env.CliOutput, AppFolder); Environment.SetEnvironmentVariable(AppPaths.RootVariable, Host.Paths.Root); Environment.SetEnvironmentVariable("DOTNET_ROOT", Env.DotnetRoot); }
    public MainViewModel Create(bool demo = false) => Vm = new(Host, Ui, AppFolder, demo);
    public async Task<MainWindow> Show(double w, double h)
    {
        Window = new MainWindow(Vm) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -9000, Top = 0, ShowInTaskbar = false, ShowActivated = false, MinWidth = 0, MinHeight = 0, Width = w, Height = h };
        Window.Show(); await UiThread.Idle(); return Window;
    }
    public void Dispose() { Window?.ForceClose(); Folder.Dispose(); }

    public static void Click(System.Windows.Input.ICommand c, object? p = null) { Assert.True(c.CanExecute(p)); c.Execute(p); }
    public static void Choose(DialogVm d, string label) => d.Options.Single(o => o.Label == label).Command.Execute(null);

    public static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var c = VisualTreeHelper.GetChild(root, i); if (c is UIElement { IsVisible: false }) continue; if (c is T t) yield return t; foreach (var x in Find<T>(c)) yield return x; }
    }
    /// <summary>O WPF marca com LayoutClip tudo que precisou cortar por falta de espaço.</summary>
    public static List<string> Clipped(DependencyObject root) =>
        [.. Find<FrameworkElement>(root).Where(e => e is TextBlock or ButtonBase or TextBox && System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(e) is { } g && (g.Bounds.Width < e.DesiredSize.Width - 1.5 || g.Bounds.Height < e.DesiredSize.Height - 1.5 || g.Bounds.Width < e.ActualWidth - 1.5))
            .Select(e => $"{e.GetType().Name} '{(e as TextBlock)?.Text ?? (e as ContentControl)?.Content?.ToString()}'")];
    public static void Save(FrameworkElement e, string name, double scale = 1)
    {
        var b = new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth * scale), (int)Math.Ceiling(e.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); b.Render(e);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); var dir = Path.Combine(Env.Repository, "artifacts", "telas-teste"); Directory.CreateDirectory(dir); using var f = File.Create(Path.Combine(dir, name + ".png")); enc.Save(f);
    }
}
