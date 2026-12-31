using System.Diagnostics;
using RQ.Core;
using RQ.Windows;

namespace RQ.Windows.Tests;

public class StorageTests
{
    static SessionReport Report(int daysAgo = 0, SessionOutcome? o = SessionOutcome.Played) => new() { SessionId = Guid.NewGuid(), StartedAtUtc = DateTimeOffset.UtcNow.AddDays(-daysAgo), Outcome = o };

    [Fact]
    public void Settings_and_profiles_survive_and_corruption_is_preserved()
    {
        using var t = new TempFolder(); var store = new SettingsStore(new(t.Path));
        store.Save(new() { ShowCmd = false, Launcher = Env.Target(@"C:\Ação\L.exe") });
        store.SaveProfiles([ConnectionProfile.Current, new("a", "Casa", ProfileKind.WireGuardManual, "wg-casa"), new("b", "Ruim", ProfileKind.WireGuardManual, "x; calc")]);
        Assert.False(store.Load(out var w).ShowCmd); Assert.Null(w); Assert.Equal(["current", "a"], store.LoadProfiles(out _).Select(p => p.Id));
        File.WriteAllText(t.File("settings.json"), "{ quebrado");
        Assert.True(store.Load(out w).ShowCmd); Assert.NotNull(w); Assert.Single(Directory.GetFiles(t.Path, "settings.json.corrompido-*"));
        Assert.Empty(Directory.GetFiles(t.Path, "*.tmp"));
    }

    [Fact] // D14
    public void Exports_are_unique_and_hide_addresses_by_default()
    {
        using var t = new TempFolder(); var paths = new AppPaths(t.Path); var store = new SessionFileStore(paths);
        var r = Report() with
        {
            Network = new("x", "Ethernet", "Physical", "0.0.0.0/0", "192.168.7.1", "192.168.7.20", "p", null),
            Scenarios = [new(Guid.NewGuid(), "A", "tcp-connect", "p", default, default, true, LatencyStats.Empty, [new(DateTimeOffset.UtcNow, ProbeOutcome.Success, 12.5)])]
        };
        var a = store.Export(r, new()); var b = store.Export(r with { SessionId = Guid.NewGuid() }, new() { IncludeAddressesInReport = true });
        Assert.NotEqual(a, b); Assert.Equal(6, Directory.GetFiles(Path.Combine(t.Path, "relatorios")).Length);
        Assert.DoesNotContain("192.168.7.20", File.ReadAllText(Path.ChangeExtension(a, ".json"))); Assert.Contains("192.168.7.20", File.ReadAllText(Path.ChangeExtension(b, ".json")));
        store.SaveReport(r); Assert.Single(File.ReadAllLines(Path.Combine(paths.Session(r.SessionId), "samples.jsonl")));
    }

    [Fact] // D15
    public void Blocked_report_folder_raises_an_error()
    {
        using var t = new TempFolder(); File.WriteAllText(t.File("arquivo"), "");
        Assert.ThrowsAny<IOException>(() => new SessionFileStore(new(t.Path)).Export(Report(), new() { ReportFolder = t.File("arquivo") }));
    }

    [Fact] // L13
    public void Interrupted_sessions_are_found_only_without_a_live_worker()
    {
        using var t = new TempFolder(); var paths = new AppPaths(t.Path); var store = new SessionFileStore(paths);
        store.SaveReport(Report()); var broken = Report(o: null); store.SaveReport(broken);
        using (SessionLock.TryAcquire(paths)) { Assert.Empty(store.FindInterrupted()); Assert.Null(SessionLock.TryAcquire(paths)); }
        Assert.Equal(broken.SessionId, Assert.Single(store.FindInterrupted()).SessionId);
        store.MarkInterrupted(broken); Assert.Empty(store.FindInterrupted());
    }

    [Fact]
    public void Retention_keeps_recent_pending_and_unknown_folders()
    {
        using var t = new TempFolder(); var paths = new AppPaths(t.Path); var store = new SessionFileStore(paths); var recovery = new RecoveryFileStore(paths);
        var recent = Report(1); var old = Report(60); var pending = Report(60);
        foreach (var r in new[] { recent, old, pending }) store.SaveReport(r);
        Directory.CreateDirectory(Path.Combine(paths.Sessions, "pasta do usuario"));
        recovery.Save(new(1, pending.SessionId, default, [new(Guid.NewGuid(), "process-priority", "1:1", "x", "Normal", "High", ChangeStatus.Applied, default, default)]));
        Assert.Equal(1, store.ApplyRetention(new(), recovery, DateTimeOffset.UtcNow));
        Assert.False(Directory.Exists(paths.Session(old.SessionId))); Assert.True(Directory.Exists(paths.Session(pending.SessionId))); Assert.True(Directory.Exists(Path.Combine(paths.Sessions, "pasta do usuario")));
        File.WriteAllText(Path.Combine(paths.Recovery, "lixo.json"), "{"); recovery.LoadPending(out var bad); Assert.Single(bad);
    }

    [Theory] // E04
    [InlineData(null, LegacyState.None)] [InlineData("[]", LegacyState.None)] [InlineData("{ quebrado", LegacyState.Unrecognized)] [InlineData("{}", LegacyState.Unrecognized)]
    [InlineData("""[{"Key":"SOFTWARE\\Outro","Name":"x","Kind":4}]""", LegacyState.Unrecognized)]
    [InlineData("""[{"Group":"QoS","Key":"SOFTWARE\\Policies\\Microsoft\\Windows\\QoS\\OtimizadorJogo","Name":"Version","KeyExisted":false,"Existed":false,"Kind":1,"Old":null}]""", LegacyState.Valid)]
    [InlineData("""[{"Key":"SYSTEM\\CurrentControlSet\\Services\\Tcpip\\Parameters\\Interfaces\\{6F9619FF-8B86-D011-B42D-00C04FC964FF}","Name":"TCPNoDelay","Kind":4}]""", LegacyState.Valid)]
    public void Legacy_backup_is_read_without_changes(string? content, LegacyState expected)
    {
        using var t = new TempFolder(); if (content is not null) File.WriteAllText(t.File("backup.json"), content);
        Assert.Equal(expected, new LegacyJournalReader(t.Path).Read().State);
        if (content is not null) Assert.Equal(content, File.ReadAllText(t.File("backup.json")));
    }

    [Fact] // E02, E03: prioridade em processo criado pelo próprio teste
    public void Priority_changes_only_the_exact_process()
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            using var t = new TempFolder(); var store = new RecoveryFileStore(new(t.Path)); var m = new RecoveryManager(store, [new PriorityResourceHandler()], new SystemClock());
            var start = Native.ProcessIdentity(p.Id).StartTicks!.Value; var session = Guid.NewGuid();
            Assert.Equal(ChangeStatus.Applied, m.Apply(session, PriorityResource.Type, $"{p.Id}:{start}", "AboveNormal", "teste").Status);
            p.Refresh(); Assert.Equal(ProcessPriorityClass.AboveNormal, p.PriorityClass);
            Assert.True(m.Rollback(session).IsClean); p.Refresh(); Assert.Equal(ProcessPriorityClass.Normal, p.PriorityClass);
            Assert.Null(new PriorityResourceHandler().Read($"{p.Id}:{start + 1}")); // mesmo PID, outro início
            Assert.Throws<InvalidOperationException>(() => new PriorityResourceHandler().Write($"{p.Id}:{start}", "RealTime"));
            p.Kill(); p.WaitForExit(); Assert.Null(new PriorityResourceHandler().Read($"{p.Id}:{start}"));
        }
        finally { if (!p.HasExited) p.Kill(); }
    }
}
