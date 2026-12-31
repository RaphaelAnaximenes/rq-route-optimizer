using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using RQ.App.ViewModels;

namespace RQ.App;

public partial class MainWindow : Window
{
    readonly MainViewModel vm; bool allowed;
    public MainWindow(MainViewModel vm)
    {
        this.vm = vm; DataContext = vm; InitializeComponent();
        // Em telas pequenas ou com escala alta, a janela nunca passa da área útil.
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(1000, area.Width); MinHeight = Math.Min(700, area.Height); Width = Math.Min(1280, area.Width); Height = Math.Min(900, area.Height);
        if (vm.IsDemo) Title += " (demonstração)";
        vm.PropertyChanged += OnVm; Closed += (_, _) => vm.PropertyChanged -= OnVm;
    }

    void OnVm(object? s, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(MainViewModel.Overlay)) FocusOverlay(); }
    void OnOverlay(object s, DependencyPropertyChangedEventArgs e) => FocusOverlay();
    void FocusOverlay() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => { if (vm.HasOverlay) OverlayContent.MoveFocus(new(FocusNavigationDirection.First)); });

    void OnSizeChanged(object s, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 1240;
        Grid.SetRow(Chips, narrow ? 1 : 0); Grid.SetColumn(Chips, narrow ? 0 : 1); Grid.SetColumnSpan(Chips, narrow ? 2 : 1); Grid.SetColumnSpan(Brand, narrow ? 2 : 1);
        Chips.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right; Chips.Margin = new(0, narrow ? 8 : 0, 0, 0);
        // Com pouca altura, o espaço vai para o conteúdo; o título da janela já identifica o RQ.
        Logo.Visibility = e.NewSize.Height < 460 && vm.IsLive ? Visibility.Collapsed : Visibility.Visible;
        Chips.Visibility = e.NewSize.Height < 460 ? Visibility.Collapsed : Visibility.Visible;
        FooterNote.Visibility = e.NewSize.Width < 960 ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (allowed || vm.IsDemo) return;
        var decision = vm.DecideCloseAsync();
        if (decision.IsCompletedSuccessfully && decision.Result == CloseDecision.Close) return;
        e.Cancel = true;
        switch (await decision)
        {
            case CloseDecision.Close: ForceClose(); break;
            case CloseDecision.HideToTray: Hide(); break;
        }
    }
    public void ForceClose() { allowed = true; Dispatcher.BeginInvoke(Close); }
    public void Reveal() { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }
}
