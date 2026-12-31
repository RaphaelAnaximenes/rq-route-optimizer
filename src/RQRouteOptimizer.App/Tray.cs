using RQ.App.ViewModels;
using WF = System.Windows.Forms;

namespace RQ.App;

/// <summary>Ícone na bandeja enquanto o RQ está aberto. Não inicia com o Windows.</summary>
public sealed class Tray : IDisposable
{
    readonly WF.NotifyIcon icon;
    public Tray(MainViewModel vm, MainWindow window)
    {
        var menu = new WF.ContextMenuStrip();
        var state = new WF.ToolStripMenuItem { Enabled = false };
        var end = new WF.ToolStripMenuItem("Encerrar acompanhamento", null, (_, _) => vm.Primary.Execute(null));
        var restore = new WF.ToolStripMenuItem("Restaurar alterações do RQ", null, (_, _) => { window.Reveal(); vm.Restore.Execute(null); });
        menu.Items.AddRange([new WF.ToolStripMenuItem("Abrir launcher", null, (_, _) => window.Reveal()), state, new WF.ToolStripMenuItem("Salvar relatório", null, (_, _) => vm.SaveReport.Execute(null)), end, restore,
            new WF.ToolStripSeparator(), new WF.ToolStripMenuItem("Sair", null, (_, _) => { window.Reveal(); window.Close(); })]);
        menu.Opening += (_, _) => { state.Text = vm.Status; end.Visible = vm.GamePhase; restore.Visible = !vm.SessionActive; };
        using var s = System.Windows.Application.GetResourceStream(new("pack://application:,,,/RQRouteOptimizer;component/Assets/rq.ico"))!.Stream;
        icon = new() { Icon = new(s), Text = "RQ Launcher", ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => window.Reveal();
    }
    public void Dispose() { icon.Visible = false; icon.Dispose(); }
}
