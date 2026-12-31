using System.Net;
using RQ.App.ViewModels;
using RQ.Core;
using RQ.Windows;

namespace RQ.App.Tests;

public class ViewModelTests
{
    [Fact] // L01, L05, D01
    public Task First_run_asks_for_the_launcher_and_touches_nothing() => UiThread.Run(async () =>
    {
        using var r = new Rig(); var vm = r.Create(); var start = vm.StartAsync(false);
        await UiThread.Until(() => vm.HasOverlay);
        var setup = Assert.IsType<SetupVm>(vm.Overlay); Assert.Equal("—", vm.Average); Assert.False(vm.HasHops); Assert.Contains("não verificado", vm.CompareTarget);
        setup.Save.Execute(null); Assert.NotEqual("", setup.Form.Error); Assert.True(vm.HasOverlay);
        setup.Form.Launcher = @"C:\não existe\launcher.exe"; setup.Save.Execute(null); Assert.Contains("não existe", setup.Form.Error);
        setup.Later.Execute(null); await start;
        Assert.False(vm.HasOverlay); Assert.Null(r.Host.Settings.Load(out _).Launcher); Assert.Equal(0, r.Net.Calls); Assert.Empty(r.Host.Sessions.LoadHistory());
    });

    [Fact] // L01: o jogador escolhe royalquest.url
    public Task First_run_accepts_the_base_shortcut() => UiThread.Run(async () =>
    {
        using var r = new Rig(); var vm = r.Create(); var start = vm.StartAsync(false); await UiThread.Until(() => vm.HasOverlay);
        var setup = Assert.IsType<SetupVm>(vm.Overlay); var url = System.IO.Path.Combine(r.Host.Paths.Root, "royalquest.url");
        System.IO.Directory.CreateDirectory(r.Host.Paths.Root); System.IO.File.WriteAllText(url, "[InternetShortcut]\r\nURL=http://exemplo.invalid/\r\n");
        setup.Form.Launcher = url; setup.Save.Execute(null); Assert.Contains("B.A.S.E.", setup.Form.Error); Assert.True(vm.HasOverlay);
        System.IO.File.WriteAllText(url, "[InternetShortcut]\r\nURL=B.A.S.E.://runApp?appId=rq\r\n");
        setup.Form.Launcher = url; setup.Save.Execute(null); await start;
        Assert.False(vm.HasOverlay); var saved = r.Host.Settings.Load(out _).Launcher; Assert.Equal((LaunchTargetKind.BaseUri, "B.A.S.E.://runApp?appId=rq"), (saved!.Kind, saved.Location));
    });

    [Fact] // L06, L07, L09, L12
    public Task Preflight_then_play_through_the_real_worker() => UiThread.Run(async () =>
    {
        using var r = new Rig(); r.Configure(); r.CopyCli(); var vm = r.Create(); await vm.StartAsync(false);
        Assert.Equal("Executar pré-verificação", vm.PrimaryLabel); Assert.Contains("Não abre o jogo", vm.Hint);
        Rig.Click(vm.Primary); Assert.True(vm.SessionActive); Assert.False(vm.PlayCurrent.CanExecute(null)); Assert.False(vm.Restore.CanExecute(null)); Assert.False(vm.StartCompare.CanExecute(null));
        await UiThread.Until(() => !vm.SessionActive); await ((AsyncCommand)vm.Primary).Completion;
        Assert.True(vm.PrimaryLabel == "Preparar e jogar", vm.Status + "\n" + vm.ConsoleText); Assert.DoesNotContain(vm.Steps, s => s.Status is StepStatus.Pending or StepStatus.Running); Assert.Equal(0, r.Net.Calls);

        Rig.Click(vm.Primary); await UiThread.Until(() => vm.Overlay is DialogVm || !vm.SessionActive); Assert.True(vm.Overlay is DialogVm, vm.ConsoleText);
        vm.DismissOverlay.Execute(null); await UiThread.Until(() => !vm.SessionActive); await ((AsyncCommand)vm.Primary).Completion;
        Assert.Equal(SessionOutcome.Cancelled, r.Host.Sessions.LoadHistory()[0].Report.Outcome); Assert.Empty(r.Host.Discovery.FindGameProcesses(r.Host.Settings.Load(out _).GameProcess));

        Rig.Click(vm.PlayCurrent); await UiThread.Until(() => vm.GamePhase || !vm.SessionActive || vm.HasOverlay); Assert.False(vm.HasOverlay, "o pré-consentimento não deve perguntar de novo");
        await UiThread.Until(() => !vm.SessionActive); await ((AsyncCommand)vm.PlayCurrent).Completion;
        Assert.True(r.Host.Sessions.LoadHistory()[0].Report.Outcome == SessionOutcome.Played, vm.ConsoleText); Assert.Equal(3, vm.History.Count); Assert.Contains("Aguardando", vm.ConsoleText);
    });

    [Fact] // L09
    public Task Closing_during_a_game_asks_and_never_kills_it() => UiThread.Run(async () =>
    {
        using var r = new Rig(); r.Configure(runMs: 6000); r.CopyCli(); var vm = r.Create(); await vm.StartAsync(false);
        Rig.Click(vm.PlayCurrent); await UiThread.Until(() => vm.State == LauncherState.InGame || !vm.SessionActive); Assert.True(vm.SessionActive, vm.ConsoleText);
        var close = vm.DecideCloseAsync(); await UiThread.Idle(); vm.DismissOverlay.Execute(null); Assert.Equal(CloseDecision.Stay, await close);
        close = vm.DecideCloseAsync(); Rig.Choose((DialogVm)vm.Overlay!, "Manter na bandeja"); Assert.Equal(CloseDecision.HideToTray, await close);
        close = vm.DecideCloseAsync(); Rig.Choose((DialogVm)vm.Overlay!, "Encerrar acompanhamento e sair"); Assert.Equal(CloseDecision.Close, await close);
        await UiThread.Until(() => !vm.SessionActive); Assert.Single(r.Host.Discovery.FindGameProcesses(r.Host.Settings.Load(out _).GameProcess));
        await UiThread.Until(() => r.Host.Discovery.FindGameProcesses(r.Host.Settings.Load(out _).GameProcess).Count == 0);
    });

    [Fact] // L08
    public Task A_second_session_is_refused_while_one_holds_the_lock() => UiThread.Run(async () =>
    {
        using var r = new Rig(); r.Configure(); var vm = r.Create(); await vm.StartAsync(false);
        using (SessionLock.TryAcquire(r.Host.Paths)) { Rig.Click(vm.Primary); await ((AsyncCommand)vm.Primary).Completion; }
        Assert.Contains("Já existe uma sessão", vm.Status); Assert.Empty(r.Host.Sessions.LoadHistory());
    });

    [Fact] // D01, D04, D11
    public Task Probes_need_target_and_permission_first() => UiThread.Run(async () =>
    {
        using var r = new Rig(); r.Configure(); var vm = r.Create(); await vm.StartAsync(false);
        Rig.Click(vm.MeasureRoute); await UiThread.Until(() => vm.HasOverlay); vm.DismissOverlay.Execute(null); await ((AsyncCommand)vm.MeasureRoute).Completion; Assert.Equal(0, r.Net.Calls);
        r.Net.Route = new("tracert ICMP", AppInfo.DefaultTargetIp, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [new(1, "192.168.0.1", [1.0], HopStatus.Responded, AddressScope.Private), new(2, null, [null], HopStatus.NoResponse, AddressScope.Unknown), new(3, "8.8.8.8", [40.0], HopStatus.Responded, AddressScope.Public)], false, true, null, "");
        Rig.Click(vm.MeasureRoute); await UiThread.Until(() => vm.HasOverlay); Rig.Choose((DialogVm)vm.Overlay!, "Este destino está certo");
        await UiThread.Until(() => vm.Overlay is DialogVm { Title: "Permitir testes de conexão?" }); Assert.Equal(0, r.Net.Calls);
        Rig.Choose((DialogVm)vm.Overlay!, "Permitir"); await UiThread.Until(() => !vm.HasOverlay); await ((AsyncCommand)vm.MeasureRoute).Completion;
        Assert.Equal(1, r.Net.Calls); Assert.Equal(3, vm.Hops.Count); Assert.All(vm.Hops, h => Assert.Equal("não identificada", h.Location)); Assert.Empty(vm.Map!.Points);
        Assert.True(r.Host.Settings.Load(out _).ActiveProbesAllowed);
    });

    [Fact] // D11
    public Task Profiles_are_only_registered_and_comparison_can_be_cancelled() => UiThread.Run(async () =>
    {
        using var r = new Rig(); var s = r.Configure(); r.Host.Settings.Save(s with { ActiveProbesAllowed = true, Target = s.Target with { Confirmed = true } }); var vm = r.Create(); await vm.StartAsync(false);
        Assert.False(vm.StartCompare.CanExecute(null));
        Rig.Click(vm.AddProfile); var add = Assert.IsType<AddProfileVm>(vm.Overlay); add.Save.Execute(null); Assert.NotEqual("", add.Error);
        add.Label = "Celular"; add.IsOtherNetwork = true; add.Save.Execute(null); Assert.False(vm.HasOverlay); Assert.Equal(2, vm.Profiles.Count); Assert.Equal("Perfil: Celular", vm.ProfileTag);
        Rig.Click(vm.StartCompare); await UiThread.Until(() => vm.HasOverlay); Assert.True(vm.Comparing); Assert.False(vm.Primary.CanExecute(null)); Assert.True(SessionLock.IsHeld(r.Host.Paths));
        vm.CancelCompare.Execute(null); await ((AsyncCommand)vm.StartCompare).Completion; Assert.False(vm.Comparing); Assert.Equal(0, r.Net.Calls); Assert.DoesNotContain("melhor", vm.Verdict);
        Rig.Click(vm.Profiles[1].Remove!); await UiThread.Until(() => vm.HasOverlay); Rig.Choose((DialogVm)vm.Overlay!, "Remover do RQ"); await UiThread.Until(() => vm.Profiles.Count == 1);
    });

    [Fact] // L13, W11, W14
    public Task Pending_recovery_is_offered_at_startup() => UiThread.Run(async () =>
    {
        using var r = new Rig(); r.Configure(); var id = Guid.NewGuid();
        // Processo que não existe mais: a restauração precisa concluir sem tocar em outro processo.
        var j = new RecoveryJournal(AppInfo.SchemaVersion, id, DateTimeOffset.UtcNow, [new(Guid.NewGuid(), PriorityResource.Type, "999999:1", "Prioridade do jogo", "Normal", "AboveNormal", ChangeStatus.Applied, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null)]);
        r.Host.RecoveryStore.Save(j); var vm = r.Create(); var start = vm.StartAsync(false);
        await UiThread.Until(() => vm.HasOverlay); Rig.Choose((DialogVm)vm.Overlay!, "Restaurar agora"); await start;
        Assert.Empty(r.Host.RecoveryStore.LoadPending(out _)); Assert.Contains("Restauração", vm.Status);
        Rig.Click(vm.Restore); await ((AsyncCommand)vm.Restore).Completion; Assert.Contains("Nada a restaurar", vm.Status);
    });

    [Fact] // L16
    public Task Demo_cannot_do_anything_real() => UiThread.Run(async () =>
    {
        using var r = new Rig(); var vm = r.Create(demo: true); await vm.StartAsync(true);
        Assert.All(new[] { vm.Primary, vm.PlayCurrent, vm.Restore, vm.StartCompare, vm.MeasureRoute, vm.PathPing, vm.AddProfile, vm.SaveReport, vm.SaveSettings, vm.FindEndpoints, vm.SaveDiagnostics, vm.OpenLogs, vm.Go, vm.OpenReports, vm.ConfirmEndpoint }, c => Assert.False(c.CanExecute(null)));
        Assert.True(vm.Map!.IsDemo); Assert.Contains("simulad", vm.MetricsNote); Assert.False(Directory.Exists(r.Host.Paths.Root)); Assert.Equal(0, r.Net.Calls);
        using var live = new Rig(); live.Configure(); var real = live.Create(); await real.StartAsync(false); Assert.Null(real.Metrics); Assert.Equal("—", real.Profiles[0].Value); Assert.False(real.Map!.IsDemo);
    });

    [Fact] // D14, W13
    public Task Settings_are_validated_and_target_edits_drop_confirmation() => UiThread.Run(async () =>
    {
        using var r = new Rig(); var s = r.Configure(); r.Host.Settings.Save(s with { Target = s.Target with { Confirmed = true } }); var vm = r.Create(); await vm.StartAsync(false); vm.Go.Execute("Settings"); Assert.True(vm.IsSettings);
        vm.Form.Port = "70000"; Assert.False(vm.Form.TargetConfirmed); vm.SaveSettings.Execute(null); Assert.NotEqual("", vm.Form.Error); Assert.Equal(AppInfo.DefaultTargetPort, r.Host.Settings.Load(out _).Target.Port);
        vm.Form.Ip = "127.0.0.1"; vm.Form.Port = "4254"; vm.SaveSettings.Execute(null); Assert.Equal("", vm.Form.Error); Assert.Equal("Configurações salvas.", vm.Form.Saved); Assert.False(r.Host.Settings.Load(out _).Target.Confirmed);
        await UiThread.Idle();
    });
}
