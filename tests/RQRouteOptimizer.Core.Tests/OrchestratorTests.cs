using System.Net;
using RQ.Core;

namespace RQ.Core.Tests;

public class OrchestratorTests
{
    readonly FakeClock clock = new();
    readonly FakeLauncher launcher = new();
    readonly FakeDiscovery game = new();
    readonly FakeConnections connections = new();
    readonly FakeNetwork network = new(Net.Direct);
    readonly FakeWireGuard wg = new(WireGuardState.NotInstalled);
    readonly FakeProbe probe = new(_ => FakeProbe.Ok(100));
    readonly MemoryRecoveryStore journal = new();
    readonly FakeResource resource = new() { Values = { ["50:7"] = "Normal" } };
    readonly FakeStore store = new();
    FakeChannel channel = new(r => r.Options.First(o => o.Primary).Id);
    AppSettings settings = new() { Launcher = new(LaunchTargetKind.Executable, @"C:\Jogo\Launcher.exe", default) };
    ConnectionProfile profile = ConnectionProfile.Current;
    static readonly GameProcessInfo Process = new(50, 7, "rqmain.exe", @"C:\Jogo\rqmain.exe", true);

    /// <summary>O launcher falso abre o jogo; ele fecha depois de alguns ciclos.</summary>
    void GameRunsFor(int ticks)
    {
        launcher.OnLaunch = () =>
        {
            game.Running.Add(Process);
            var left = ticks;
            clock.OnDelay = () => { if (--left == 0) { game.Running.Clear(); resource.Values.Clear(); } };
        };
    }

    async Task<SessionReport> Run(SessionMode mode = SessionMode.Play, bool approved = false, CancellationToken cancel = default, CancellationToken end = default)
    {
        var s = new SessionServices(launcher, game, network, connections, probe, wg, new(journal, [resource], clock), journal, store, clock);
        return await new SessionOrchestrator(s, channel, new(1, Guid.NewGuid(), mode, profile.Id, approved, clock.UtcNow), settings, profile).RunAsync(cancel, end);
    }

    [Fact] // E01, L12
    public async Task Default_session_opens_launcher_and_changes_nothing()
    {
        GameRunsFor(20);
        connections.Rows.Add(new(50, IPEndPoint.Parse("192.168.0.10:5000"), IPEndPoint.Parse("203.0.113.5:4254"), TcpState.Established));
        var r = await Run();
        Assert.Equal(SessionOutcome.Played, r.Outcome); Assert.Equal(1, launcher.Launches); Assert.Equal(0, probe.Calls);
        Assert.Empty(r.Changes); Assert.Empty(journal.Writes); Assert.Equal(1, store.Exports);
        Assert.Equal("203.0.113.5", Assert.Single(r.ObservedEndpoints).Ip);
        Assert.Null(store.Saved[0].Outcome); Assert.Equal(r.Outcome, store.Saved[^1].Outcome);
        Assert.Equal(StepStatus.NotApplicable, channel.LastStep(4));
        Assert.Equal(channel.Events.Select(e => e.Seq), Enumerable.Range(1, channel.Events.Count).Select(i => (long)i));
    }

    [Fact] // D01
    public async Task Preflight_never_launches_nor_probes_unconfirmed_target()
    {
        settings = settings with { ActiveProbesAllowed = true };
        var r = await Run(SessionMode.Preflight);
        Assert.Equal(SessionOutcome.PreflightReady, r.Outcome); Assert.Equal(0, launcher.Launches); Assert.Equal(0, probe.Calls); Assert.Equal(0, store.Exports);
        Assert.Equal(StepStatus.Warning, channel.LastStep(1)); Assert.Empty(channel.Asked);
    }

    [Fact]
    public async Task Confirmed_target_with_consent_gets_a_preliminary_probe()
    {
        settings = settings with { ActiveProbesAllowed = true, Target = settings.Target with { Confirmed = true } };
        var r = await Run(SessionMode.Preflight);
        Assert.Equal(5, probe.Calls); Assert.True(Assert.Single(r.Scenarios).Preliminary); Assert.Equal(StepStatus.Verified, channel.LastStep(1));
        settings = settings with { ActiveProbesAllowed = false };
        await Run(SessionMode.Preflight); Assert.Equal(5, probe.Calls);
    }

    [Fact] // L01, L02
    public async Task Missing_launcher_needs_input()
    {
        launcher.Valid = false;
        Assert.Equal(SessionOutcome.NeedsInput, (await Run()).Outcome); Assert.Equal(StepStatus.Failed, channel.LastStep(1)); Assert.Equal(0, launcher.Launches);
        Assert.Equal(SessionOutcome.NeedsInput, (await Run(SessionMode.Preflight)).Outcome);
        Assert.Equal(ExitCodes.VerificationFailed, SessionOrchestrator.ExitCode(SessionOutcome.NeedsInput));
    }

    [Fact]
    public async Task Elevated_app_is_blocked()
    {
        launcher.IsElevated = true;
        Assert.Equal(SessionOutcome.Blocked, (await Run()).Outcome); Assert.Equal(0, launcher.Launches);
    }

    [Fact] // L09
    public async Task Declined_consent_unknown_answer_and_closed_ui_do_not_launch()
    {
        channel = new(_ => "cancel"); Assert.Equal(SessionOutcome.Cancelled, (await Run()).Outcome);
        channel = new(_ => "sim-para-tudo"); Assert.Equal(SessionOutcome.Cancelled, (await Run()).Outcome);
        channel = new(_ => throw new SessionChannelClosedException()); Assert.Equal(SessionOutcome.Cancelled, (await Run()).Outcome);
        using var c = new CancellationTokenSource(); c.Cancel();
        channel = new(_ => "launch"); Assert.Equal(SessionOutcome.Cancelled, (await Run(cancel: c.Token)).Outcome);
        Assert.Equal(0, launcher.Launches);
    }

    [Fact] // L10
    public async Task Game_not_detected_times_out_honestly()
    {
        var r = await Run(approved: true);
        Assert.Equal(SessionOutcome.GameNotDetected, r.Outcome); Assert.NotEqual("detectado", r.Game!.State); Assert.Empty(channel.Asked);
    }

    [Fact] // L11
    public async Task Running_game_is_only_observed()
    {
        settings = settings with { Priority = GamePriority.High };
        game.Running.Add(Process); var left = 6; clock.OnDelay = () => { if (--left == 0) game.Running.Clear(); };
        var r = await Run();
        Assert.Equal(SessionOutcome.ObservedOnly, r.Outcome); Assert.Equal(0, launcher.Launches); Assert.Empty(journal.Writes); Assert.Empty(channel.Asked);
    }

    [Fact]
    public async Task Game_opened_during_consent_is_not_launched_twice()
    {
        channel = new(_ => { game.Running.Add(Process); var left = 4; clock.OnDelay = () => { if (--left == 0) game.Running.Clear(); }; return "launch"; });
        Assert.Equal(SessionOutcome.ObservedOnly, (await Run()).Outcome); Assert.Equal(0, launcher.Launches);
    }

    [Fact]
    public async Task Launch_failure_and_uac_denied_are_distinct()
    {
        launcher.Result = new(LaunchStatus.Failed, "erro"); Assert.Equal(SessionOutcome.LaunchFailed, (await Run()).Outcome);
        launcher.Result = new(LaunchStatus.CancelledByUser, "uac"); Assert.Equal(SessionOutcome.Cancelled, (await Run()).Outcome);
    }

    [Fact]
    public async Task Inactive_tunnel_asks_and_can_fall_back_to_current()
    {
        profile = new("p", "Meu túnel", ProfileKind.WireGuardManual, "wg-casa"); wg.State = WireGuardState.InstalledNoActiveTunnel;
        channel = new(r => r.Kind == "profile" ? "current" : "launch"); GameRunsFor(5);
        Assert.Equal("Conexão atual (direta)", (await Run()).Network!.Profile);

        channel = new(r => { if (r.Kind == "profile") { wg.State = WireGuardState.Verified; network.Current = Net.Vpn; return "recheck"; } return "launch"; });
        Assert.Equal("Verified", (await Run(SessionMode.Preflight)).Network!.ProfileState); Assert.Equal(StepStatus.Verified, channel.LastStep(3));
    }

    [Fact]
    public async Task Vpn_from_others_is_a_warning_not_direct()
    {
        network.Current = Net.Vpn; await Run(SessionMode.Preflight);
        Assert.Equal(StepStatus.Warning, channel.LastStep(2)); Assert.Contains(channel.Events, e => e.Message.Contains("VPN detectada"));
        network.Current = Net.Snap(null); await Run(SessionMode.Preflight); Assert.Equal(StepStatus.Failed, channel.LastStep(2));
    }

    [Fact]
    public async Task Priority_is_applied_with_consent_and_restored_at_end()
    {
        settings = settings with { Priority = GamePriority.AboveNormal };
        using var end = new CancellationTokenSource();
        launcher.OnLaunch = () => { game.Running.Add(Process); var n = 3; clock.OnDelay = () => { if (--n == 0) { Assert.Equal("AboveNormal", resource.Values["50:7"]); end.Cancel(); } }; };
        var r = await Run(approved: true, end: end.Token);
        Assert.Single(channel.Asked); // alteração sempre pede confirmação
        Assert.Equal("Normal", resource.Values["50:7"]); Assert.Equal(ChangeStatus.Restored, Assert.Single(r.Changes).Status);
    }

    [Fact]
    public async Task Failed_restore_ends_as_recovery_pending_and_blocks_new_changes()
    {
        settings = settings with { Priority = GamePriority.AboveNormal };
        using var end = new CancellationTokenSource();
        launcher.OnLaunch = () => { game.Running.Add(Process); var n = 3; clock.OnDelay = () => { if (--n == 0) { resource.Deny = true; end.Cancel(); } }; };
        var r = await Run(end: end.Token);
        Assert.Equal(SessionOutcome.RecoveryPending, r.Outcome); Assert.True(channel.Has("RESTORE_PENDING"));
        game.Running.Clear(); clock.OnDelay = null; var writes = journal.Writes.Count;
        await Run(SessionMode.Preflight); Assert.Equal(StepStatus.Warning, channel.LastStep(4)); Assert.Equal(writes, journal.Writes.Count);
    }

    [Fact] // D15
    public async Task Export_failure_is_visible()
    {
        store.FailExport = true; GameRunsFor(5);
        Assert.Equal(SessionOutcome.Played, (await Run()).Outcome); Assert.True(channel.Has("REPORT_FAILED"));
    }

    [Fact]
    public async Task Network_change_during_game_only_warns()
    {
        GameRunsFor(20); var before = launcher.OnLaunch; launcher.OnLaunch = () => { before!(); var d = clock.OnDelay; var n = 0; clock.OnDelay = () => { d!(); if (++n == 3) network.Current = Net.Vpn; }; };
        await Run(); Assert.True(channel.Has("NETWORK_CHANGED"));
    }

    [Fact]
    public void State_machine_refuses_shortcuts()
    {
        var m = new LauncherStateMachine();
        Assert.Throws<InvalidOperationException>(() => m.Move(LauncherState.InGame));
        m.Move(LauncherState.Checking); m.Move(LauncherState.Cancelling); m.Move(LauncherState.Completed);
        Assert.False(m.CanMove(LauncherState.Faulted));
    }

    [Fact]
    public void Requests_expire_and_cannot_come_from_the_future()
    {
        var r = new SessionRequest(1, Guid.NewGuid(), SessionMode.Play, "current", false, clock.UtcNow);
        Assert.True(r.IsUsable(clock.UtcNow)); Assert.False(r.IsUsable(clock.UtcNow.AddMinutes(11))); Assert.False(r.IsUsable(clock.UtcNow.AddMinutes(-2)));
    }
}
