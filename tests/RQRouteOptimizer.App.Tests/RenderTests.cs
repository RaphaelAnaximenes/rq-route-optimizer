using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RQ.App.ViewModels;
using RQ.Core;
using Page = RQ.App.ViewModels.Page;

namespace RQ.App.Tests;

public class RenderTests
{
    // Área útil em DIPs: 1366×720 a 100/125/150/200%, janela mínima, padrão.
    [Theory] // L14
    [InlineData(1366, 720, 1, "1366x768-100")]
    [InlineData(1093, 576, 1.25, "1366x768-125")]
    [InlineData(911, 480, 1.5, "1366x768-150")]
    [InlineData(683, 360, 2, "1366x768-200")]
    [InlineData(1000, 700, 1, "minima-1000x700")]
    [InlineData(1280, 720, 1.5, "1920x1080-150")]
    public Task Pages_fit_without_clipping(double w, double h, double scale, string name) => UiThread.Run(async () =>
    {
        UiThread.BindingErrors.Clear();
        using var r = new Rig(); r.Configure(); var vm = r.Create(); await vm.StartAsync(false); var win = await r.Show(w, h); var root = (FrameworkElement)win.Content; var bad = new List<string>();
        foreach (var page in Enum.GetValues<Page>())
        {
            vm.Go.Execute(page); if (page == Page.Diagnostics) await ((AsyncCommand)vm.RefreshDiagnostics).Completion; await UiThread.Idle(); win.UpdateLayout();
            bad.AddRange(Rig.Clipped(root).Select(x => $"{page}: {x}")); Rig.Save(root, $"{name}-{page}", scale);
        }
        vm.Go.Execute(Page.Launcher); vm.ToggleHops.Execute(null); await UiThread.Idle(); bad.AddRange(Rig.Clipped(root).Select(x => "Saltos: " + x)); vm.ToggleHops.Execute(null);
        vm.AddProfile.Execute(null); await UiThread.Idle(); win.UpdateLayout(); bad.AddRange(Rig.Clipped((FrameworkElement)win.FindName("OverlayHost")).Select(x => "Perfil: " + x)); Rig.Save(root, $"{name}-perfil", scale); vm.DismissOverlay.Execute(null);
        Assert.Empty(bad); Assert.Empty(UiThread.BindingErrors);
    });

    [Fact] // L14: tela grande, 2560×1400 DIPs por escala de layout
    public Task Large_screen_and_demo() => UiThread.Run(async () =>
    {
        UiThread.BindingErrors.Clear();
        using var r = new Rig(); r.Configure(); var vm = r.Create(); await vm.StartAsync(false); var win = await r.Show(1280, 700); var root = (FrameworkElement)win.Content;
        root.LayoutTransform = new ScaleTransform(.5, .5); await UiThread.Idle(); win.UpdateLayout(); Assert.True(root.ActualWidth > 2400); Assert.Empty(Rig.Clipped(root));
        using var d = new Rig(); d.Create(demo: true); var demo = await d.Show(1280, 720); await UiThread.Idle(); Assert.Empty(Rig.Clipped(demo)); Rig.Save((FrameworkElement)demo.Content, "demonstracao"); Assert.Contains("demonstração", demo.Title);
        Assert.Empty(UiThread.BindingErrors);
    });

    [Fact] // L14: teclado e nomes acessíveis
    public Task Keyboard_focus_escape_and_accessible_names() => UiThread.Run(async () =>
    {
        using var r = new Rig(); var vm = r.Create(); var start = vm.StartAsync(false); await UiThread.Until(() => vm.HasOverlay); var win = await r.Show(1280, 720); await UiThread.Idle();
        Assert.False(((FrameworkElement)win.FindName("Body")).IsEnabled);
        Assert.Contains(win.InputBindings.OfType<KeyBinding>(), k => k.Key == Key.Escape && k.Command == vm.DismissOverlay);
        vm.DismissOverlay.Execute(null); await start; await UiThread.Idle(); Assert.True(((FrameworkElement)win.FindName("Body")).IsEnabled);
        foreach (var page in Enum.GetValues<Page>())
        {
            vm.Go.Execute(page); await UiThread.Idle();
            foreach (var c in Rig.Find<Control>((FrameworkElement)win.FindName("Body")).Where(c => c is Button or RadioButton or CheckBox or TextBox && c.IsTabStop))
            { var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c); Assert.False(string.IsNullOrWhiteSpace(peer.GetName()), $"{page}: {c.GetType().Name} sem nome"); }
        }
    });

    [Theory] // contraste mínimo WCAG AA
    [InlineData("Foreground", "Surface", 4.5)] [InlineData("Muted", "Surface", 4.5)] [InlineData("Muted", "SurfaceRaised", 4.5)] [InlineData("Muted", "WindowBackground", 4.5)] [InlineData("Accent", "SurfaceRaised", 4.5)]
    [InlineData("OnPrimary", "Primary", 4.5)] [InlineData("Success", "SurfaceRaised", 4.5)] [InlineData("Warning", "SurfaceRaised", 4.5)] [InlineData("Error", "SurfaceRaised", 4.5)] [InlineData("ConsoleText", "ConsoleBackground", 4.5)] [InlineData("InputBorder", "Surface", 3)]
    public Task Contrast(string fg, string bg, double min) => UiThread.Run(() =>
    {
        static double L(string k) { var c = ((SolidColorBrush)Application.Current.FindResource(k)).Color; static double F(byte v) { var x = v / 255.0; return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4); } return .2126 * F(c.R) + .7152 * F(c.G) + .0722 * F(c.B); }
        double a = L(fg), b = L(bg); Assert.True((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= min); return Task.CompletedTask;
    });
}
