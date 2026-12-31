using System.Net;
using RQ.Core;

namespace RQ.Core.Tests;

sealed class FakeClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
    public Action? OnDelay;
    public Task Delay(TimeSpan t, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        UtcNow += t;
        OnDelay?.Invoke();
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}

static class Net
{
    public static AdapterInfo Adapter(string name, InterfaceClass c = InterfaceClass.Physical, bool up = true, int index = 10) =>
        new(name, name, name, "Ethernet", c, up, 1_000_000_000, index, index, ["192.168.0.10"], ["192.168.0.1"], []);
    public static NetworkSnapshot Snap(AdapterInfo? effective, params AdapterInfo[] others) => new(DateTimeOffset.UtcNow,
        [.. others, .. effective is null ? Array.Empty<AdapterInfo>() : [effective]],
        effective is null ? null : new("37.9.53.144", 10, "0.0.0.0/0", "192.168.0.1", "192.168.0.10", 25), effective, null);
    public static readonly NetworkSnapshot Direct = Snap(Adapter("Ethernet"));
    public static readonly NetworkSnapshot Vpn = Snap(Adapter("wg-casa", InterfaceClass.Vpn), Adapter("Ethernet"));
}

sealed class FakeNetwork(NetworkSnapshot s) : INetworkSnapshotProvider
{
    public NetworkSnapshot Current = s;
    public NetworkSnapshot Capture(IPAddress? d) => Current;
}

sealed class FakeProbe(Func<int, ProbeSample> next) : ILatencyProbe
{
    public int Calls;
    public Task<ProbeSample> ProbeAsync(IPEndPoint t, TimeSpan timeout, CancellationToken ct) =>
        Task.FromResult(ct.IsCancellationRequested ? new ProbeSample(DateTimeOffset.UtcNow, ProbeOutcome.Cancelled, null) : next(Calls++));
    public static ProbeSample Ok(double ms) => new(DateTimeOffset.UtcNow, ProbeOutcome.Success, ms);
    public static readonly ProbeSample Fail = new(DateTimeOffset.UtcNow, ProbeOutcome.Timeout, null);
}

sealed class FakeLauncher : IGameLauncher
{
    public bool IsElevated { get; set; }
    public bool Valid = true;
    public LaunchResult Result = new(LaunchStatus.Started, "aberto");
    public int Launches;
    public Action? OnLaunch;
    public LaunchValidation Validate(GameLaunchTarget? t) => t is null || !Valid ? new(false, "Launcher não configurado") : new(true, "Launcher oficial localizado.");
    public LaunchResult Launch(GameLaunchTarget t) { Launches++; OnLaunch?.Invoke(); return Result; }
}

sealed class FakeDiscovery : IGameDiscovery
{
    public List<GameProcessInfo> Running = [];
    public IReadOnlyList<LauncherCandidate> FindLaunchers() => [];
    public IReadOnlyList<GameProcessInfo> FindGameProcesses(GameProcessIdentity i) => [.. Running];
}

sealed class FakeConnections : IConnectionInspector
{
    public List<TcpConnectionRow> Rows = [];
    public IReadOnlyList<TcpConnectionRow> GetConnections() => Rows;
}

sealed class FakeWireGuard(WireGuardState state) : IWireGuardInspector
{
    public WireGuardState State = state;
    public WireGuardStatus Inspect(NetworkSnapshot? s, string? t = null) => new(State, null, null, [], WireGuardStateResolver.Describe(State));
}

sealed class MemoryRecoveryStore : IRecoveryStore
{
    public readonly Dictionary<Guid, RecoveryJournal> Items = [];
    public readonly List<string> Bad = [];
    public readonly List<RecoveryJournal> Writes = [];
    public RecoveryJournal? Load(Guid s) => Items.GetValueOrDefault(s);
    public void Save(RecoveryJournal j) { Items[j.SessionId] = j; Writes.Add(j); }
    public IReadOnlyList<RecoveryJournal> LoadPending(out IReadOnlyList<string> bad) { bad = Bad; return [.. Items.Values.Where(j => j.HasPending)]; }
}

sealed class FakeResource : IRecoverableResource
{
    public string Type => PriorityResource.Type;
    public Dictionary<string, string> Values = [];
    public bool Deny;
    public Action<string>? BeforeWrite;
    public string? Read(string id) => Values.GetValueOrDefault(id);
    public void Write(string id, string v) { BeforeWrite?.Invoke(v); if (Deny) throw new UnauthorizedAccessException("Acesso negado"); Values[id] = v; }
}

sealed class FakeStore : ISessionStore
{
    public readonly List<SessionReport> Saved = [];
    public int Exports;
    public bool FailExport;
    public void SaveReport(SessionReport r) => Saved.Add(r);
    public string Export(SessionReport r, AppSettings s) { if (FailExport) throw new IOException("pasta inacessível"); Exports++; return "relatorio.txt"; }
}

sealed class FakeChannel(Func<ConsentRequest, string> answer) : ISessionChannel
{
    public readonly List<SessionEvent> Events = [];
    public readonly List<ConsentRequest> Asked = [];
    public void Publish(SessionEvent e) => Events.Add(e);
    public Task<string> AskAsync(ConsentRequest r, CancellationToken ct) { Asked.Add(r); ct.ThrowIfCancellationRequested(); return Task.FromResult(answer(r)); }
    public bool Has(string code) => Events.Any(e => e.Code == code);
    public StepStatus? LastStep(int n) => Events.LastOrDefault(e => e.Step == n)?.StepStatus;
}
