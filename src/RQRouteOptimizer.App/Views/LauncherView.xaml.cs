using System.Windows;
using System.Windows.Controls;
using RQ.App.ViewModels;

namespace RQ.App.Views;

public partial class LauncherView
{
    const double OneColumnBelow = 820;
    public LauncherView() => InitializeComponent();
    void OnConsole(object sender, TextChangedEventArgs e) { if (DataContext is MainViewModel { AutoScroll: true }) ConsoleBox.ScrollToEnd(); }

    /// <summary>Em janelas estreitas (ex.: 200% de escala em 1366×768) os cartões ficam em uma coluna.</summary>
    void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var one = e.NewSize.Width < OneColumnBelow;
        if (one == (RightCol.Width.Value == 0)) return;
        LeftCol.Width = new(one ? 100 : 41, GridUnitType.Star); GapCol.Width = new(one ? 0 : 16); RightCol.Width = one ? new(0) : new(59, GridUnitType.Star);
        Place(RightSide, one ? 1 : 0, one ? 0 : 2); Place(MetricsCard, one ? 2 : 1, 0); Place(ConsoleCard, one ? 3 : 1, one ? 0 : 2);
    }
    static void Place(UIElement e, int row, int column) { Grid.SetRow(e, row); Grid.SetColumn(e, column); }
}
