using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using RQ.Core;
using RQ.Windows;

namespace RQ.Windows.Tests;

/// <summary>Sessão de ponta a ponta: cmd.exe, wrapper, CLI, canal e jogo falso reais. Sem rede e sem o jogo real.</summary>
public abstract class SessionE2E : IDisposable
{
    protected readonly TempFolder Folder = new();
    protected readonly RqHost Host;
    protected readonly string App;
    protected readonly ConcurrentQueue<SessionEvent> Events = new();
    protected SessionE2E() { Host = new(new AppPaths(Folder.File("dados"))); App = Folder.File("Program Files RQ"); Env.Copy(Env.CliOutput, App); }
    public void Dispose() => Folder.Dispose();

    protected AppSettings Configure(int startMs, int runMs, bool opensGame = true, bool path = true)
    {
        var (launcher, game) = Env.Mock(Folder.File("Jogo Ação"), startMs, runMs, opensGame);
        var s = new AppSettings { Launcher = Env.Target(launcher), GameProcess = new("rqmock.exe", path ? game : null), GameWaitTimeoutSeconds = 30 };
        Host.Settings.Save(s); return s;
    }
    protected Process Start(Guid id, bool cmd = true)
    {
        var info = WorkerStarter.Build(App, id, cmd, false);
        info.CreateNoWindow = true; info.RedirectStandardOutput = true; info.RedirectStandardError = true;
        info.StandardOutputEncoding = info.StandardErrorEncoding = System.Text.Encoding.UTF8;
        info.Environment[AppPaths.RootVariable] = Host.Paths.Root; info.Environment["DOTNET_ROOT"] = Env.DotnetRoot;
        return Process.Start(info)!;
    }
    protected Guid Request(SessionMode mode, DateTimeOffset? at = null, bool approved = false)
    {
        var r = new SessionRequest(1, Guid.NewGuid(), mode, "current", approved, at ?? DateTimeOffset.UtcNow); Host.Sessions.SaveRequest(r); return r.SessionId;
    }
    protected async Task<(int Exit, string Out, string Err)> Run(Guid id, bool cmd, Func<SessionPipeServer, SessionEvent, Task>? on = null, bool serve = true)
    {
        await using var server = serve ? new SessionPipeServer(id) : null;
        if (server is not null) server.EventReceived += e => { Events.Enqueue(e); if (on is not null) _ = on(server, e); };
        using var p = Start(id, cmd); var o = p.StandardOutput.ReadToEndAsync(); var err = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { if (server is not null) await server.RunAsync(TimeSpan.FromSeconds(20), limit.Token); await p.WaitForExitAsync(limit.Token); }
        catch { if (!p.HasExited) p.Kill(true); throw; }
        return (p.ExitCode, await o, await err);
    }
    protected static Task Approve(SessionPipeServer s, SessionEvent e) => e.Consent is { } c ? s.SendAsync(WorkerCommandType.Answer, c.Id, c.Options.First(o => o.Primary).Id) : Task.CompletedTask;
    protected static bool IsAlive(string path) => new WindowsGameDiscovery().FindGameProcesses(new("rqmock.exe", path)).Count > 0;
}

public class PlayE2E : SessionE2E
{
    [Fact] // L03, L04, L06, L07, L12
    public async Task Full_play_session_through_real_cmd()
    {
        Configure(startMs: 500, runMs: 5000);
        var id = Request(SessionMode.Play);
        var r = await Run(id, cmd: true, Approve);
        Assert.True(r.Exit == 0, r.Out + r.Err + File.ReadLines(Path.Combine(Host.Paths.Session(id), "console.log")).Last());
        Assert.Equal(SessionOutcome.Played, Events.Last(e => e.Kind == EventKind.Completed).Outcome);
        var opened = File.ReadAllLines(Path.Combine(Folder.File("Jogo Ação"), "launcher-abriu.txt"));
        Assert.Equal(Folder.File("Jogo Ação"), opened[0]); Assert.Equal("False", opened[1]); Assert.Equal("0", opened[2]);

        // Interface, CMD, console.log e events.jsonl mostram os mesmos eventos.
        var log = File.ReadAllText(Path.Combine(Host.Paths.Session(id), "console.log"));
        foreach (var e in Events.Where(e => e.Message.Length > 0)) { Assert.Contains(e.Message, r.Out); Assert.Contains(e.Message, log); }
        var saved = File.ReadAllLines(Path.Combine(Host.Paths.Session(id), "events.jsonl")).Select(l => JsonSerializer.Deserialize<SessionEvent>(l, RqJson.Line)!.Seq);
        Assert.Equal(Events.Select(e => e.Seq), saved);
        Assert.Equal(SessionOutcome.Played, Assert.Single(Host.Sessions.LoadHistory()).Report.Outcome);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(Host.Paths.Root, "relatorios")).Length);
        // Uma sessão usada não roda de novo.
        Assert.Equal(ExitCodes.InvalidInput, (await Run(id, true, serve: false)).Exit);
    }
}

public class ConsentE2E : SessionE2E
{
    [Fact] // L09, modo discreto
    public async Task Refusal_and_closed_window_do_not_open_the_launcher()
    {
        Configure(0, 1000);
        var refused = await Run(Request(SessionMode.Play), cmd: false, (s, e) => e.Consent is { } c ? s.SendAsync(WorkerCommandType.Answer, c.Id, "cancel") : Task.CompletedTask);
        Assert.Equal(ExitCodes.Cancelled, refused.Exit);
        var gone = await Run(Request(SessionMode.Play), cmd: true, async (s, e) => { if (e.Consent is not null) await s.DisposeAsync(); });
        Assert.Equal(ExitCodes.Cancelled, gone.Exit); Assert.Contains("interface foi fechada", gone.Out);
        var cancel = await Run(Request(SessionMode.Play), cmd: true, (s, e) => e.Consent is null ? Task.CompletedTask : s.SendAsync(WorkerCommandType.Cancel));
        Assert.Equal(ExitCodes.Cancelled, cancel.Exit);
        Assert.False(File.Exists(Path.Combine(Folder.File("Jogo Ação"), "launcher-abriu.txt")));
    }
}

public class PreflightE2E : SessionE2E
{
    [Fact] // L07, L08, D01
    public async Task Preflight_works_visible_and_discreet_with_same_steps()
    {
        Configure(0, 1000);
        Assert.Equal(0, (await Run(Request(SessionMode.Preflight), cmd: true)).Exit);
        var visible = Events.Select(e => e.Code).ToList(); Events.Clear();
        Assert.Equal(0, (await Run(Request(SessionMode.Preflight), cmd: false)).Exit);
        Assert.Equal(visible, Events.Select(e => e.Code)); Assert.DoesNotContain("PROBE_START", visible);
        using (SessionLock.TryAcquire(Host.Paths))
            Assert.Equal(ExitCodes.VerificationFailed, (await Run(Request(SessionMode.Preflight), cmd: true, serve: false)).Exit);
        Assert.Equal(ExitCodes.InvalidInput, (await Run(Request(SessionMode.Play, DateTimeOffset.UtcNow.AddHours(-1)), cmd: true, serve: false)).Exit);
        Assert.Equal(ExitCodes.InvalidInput, (await Run(Guid.NewGuid(), cmd: true, serve: false)).Exit);
    }
}

public class KilledE2E : SessionE2E
{
    [Fact] // L13, W11
    public async Task Killed_cmd_leaves_a_detectable_session_and_the_game_running()
    {
        var s = Configure(startMs: 200, runMs: 25000);
        Host.Settings.Save(s with { Priority = GamePriority.AboveNormal });
        var id = Request(SessionMode.Play);
        await using var server = new SessionPipeServer(id);
        var applied = new TaskCompletionSource();
        server.EventReceived += e => { _ = Approve(server, e); if (e.Code is "PRIORITY_APPLIED") applied.TrySetResult(); };
        using var p = Start(id); _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
        var run = server.RunAsync(TimeSpan.FromSeconds(20), default);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(30));
        // Encerra só o cmd e o worker deste teste; o jogo falso é filho do launcher e continua.
        var worker = Process.GetProcessesByName("RQRouteOptimizer.Cli").Single(c => Native.ProcessIdentity(c.Id).Path?.StartsWith(App, StringComparison.OrdinalIgnoreCase) == true);
        worker.Kill(); await worker.WaitForExitAsync(); await p.WaitForExitAsync(); await run;
        var game = s.GameProcess.FullPath!; Assert.True(IsAlive(game));

        Assert.Equal(id, Assert.Single(Host.Sessions.FindInterrupted()).SessionId);
        Assert.Equal(id, Assert.Single(Host.RecoveryStore.LoadPending(out _)).SessionId);
        var g = Host.Discovery.FindGameProcesses(s.GameProcess).Single();
        using var mock = Process.GetProcessById(g.ProcessId); Assert.Equal(ProcessPriorityClass.AboveNormal, mock.PriorityClass);
        Assert.True(Host.Recovery.Rollback(id).IsClean); mock.Refresh(); Assert.Equal(ProcessPriorityClass.Normal, mock.PriorityClass);
        Assert.Empty(Host.RecoveryStore.LoadPending(out _));
        mock.Kill(); await mock.WaitForExitAsync();
    }
}

public class CliContractTests : SessionE2E
{
    [Fact]
    public async Task Help_version_invalid_input_diagnostics_and_recover()
    {
        async Task<(int, string)> Cli(params string[] a)
        {
            var i = new ProcessStartInfo(Path.Combine(App, WorkerStarter.CliName)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
            foreach (var x in a) i.ArgumentList.Add(x);
            i.Environment[AppPaths.RootVariable] = Host.Paths.Root; i.Environment["DOTNET_ROOT"] = Env.DotnetRoot;
            using var p = Process.Start(i)!; p.StandardInput.Close(); var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync(); await p.WaitForExitAsync(); return (p.ExitCode, await o + await e);
        }
        var help = await Cli("--help"); Assert.Equal(0, help.Item1); Assert.Contains("recover", help.Item2);
        Assert.Equal((0, AppInfo.Version), (await Cli("--version")) is var v ? (v.Item1, v.Item2.Trim()) : default);
        foreach (var bad in new string[][] { [], ["session"], ["session", "--id", "abc"], ["session", "--id", "& calc"], ["diagnostics"], ["exec", "calc"], ["recover", "--session", "..\\x"], ["diagnostics", "--read-only", "--output", "relativa"] })
            Assert.Equal(ExitCodes.InvalidInput, (await Cli(bad)).Item1);
        Assert.Equal(0, (await Cli("recover", "--check")).Item1);
        Assert.False(Directory.Exists(Host.Paths.Root)); // nada disso grava dados
        Assert.Equal(0, (await Cli("diagnostics", "--read-only", "--output", Folder.Path, "--support")).Item1); Assert.Single(Directory.GetFiles(Folder.Path, "rq-diagnostico-*-suporte.txt"));
        Assert.Equal(0, (await Cli("recover", "--session", Guid.NewGuid().ToString())).Item1);
        var id = Guid.NewGuid(); Host.RecoveryStore.Save(new(1, id, default, [new(Guid.NewGuid(), PriorityResource.Type, "999999:1", "x", "Normal", "High", ChangeStatus.Applied, default, default)]));
        Assert.Equal(ExitCodes.Cancelled, (await Cli("recover", "--session", id.ToString())).Item1); Assert.Equal(ExitCodes.RecoveryPending, (await Cli("recover", "--check")).Item1);
        using (SessionLock.TryAcquire(Host.Paths)) Assert.Equal(ExitCodes.VerificationFailed, (await Cli("recover", "--check")).Item1);
        Assert.Equal(0, (await Cli("recover", "--all", "--yes")).Item1); Assert.Equal(0, (await Cli("recover", "--check")).Item1); Assert.Equal(0, (await Cli("recover", "--session", id.ToString(), "--yes")).Item1);
    }
}
