using System.Net;

namespace RQ.Core;

public interface IClock { DateTimeOffset UtcNow { get; } Task Delay(TimeSpan time, CancellationToken ct); }
public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    public Task Delay(TimeSpan time, CancellationToken ct) => Task.Delay(time, ct);
}

public sealed record LaunchValidation(bool Ok, string Message, string? Version = null, string? Publisher = null);
public enum LaunchStatus { Started, CancelledByUser, Failed }
public sealed record LaunchResult(LaunchStatus Status, string Message);
public interface IGameLauncher
{
    bool IsElevated { get; }
    LaunchValidation Validate(GameLaunchTarget? target);
    LaunchResult Launch(GameLaunchTarget target);
}

/// <summary>PID sozinho não identifica um processo: o Windows reutiliza PIDs. O início resolve isso.</summary>
public sealed record GameProcessInfo(int ProcessId, long StartTicksUtc, string Name, string? Path, bool PathVerified);
public sealed record LauncherCandidate(string Label, string Location, string Source);
public interface IGameDiscovery
{
    IReadOnlyList<LauncherCandidate> FindLaunchers();
    IReadOnlyList<GameProcessInfo> FindGameProcesses(GameProcessIdentity identity);
}

public interface INetworkSnapshotProvider { NetworkSnapshot Capture(IPAddress? destination); }
public interface IConnectionInspector { IReadOnlyList<TcpConnectionRow> GetConnections(); }
public interface ILatencyProbe { Task<ProbeSample> ProbeAsync(IPEndPoint target, TimeSpan timeout, CancellationToken ct); }
public interface ITraceService { Task<RouteObservation> TraceAsync(IPAddress destination, string? networkFingerprint, CancellationToken ct); }
public interface IWireGuardInspector { WireGuardStatus Inspect(NetworkSnapshot? snapshot, string? tunnelName = null); }

public interface ISessionChannel
{
    void Publish(SessionEvent e);
    /// <summary>Aguarda a resposta do usuário. Lança SessionChannelClosedException se a interface sumir.</summary>
    Task<string> AskAsync(ConsentRequest request, CancellationToken ct);
}
public sealed class SessionChannelClosedException() : Exception("A interface foi fechada antes da confirmação.");

public interface ISessionStore
{
    void SaveReport(SessionReport report);
    string Export(SessionReport report, AppSettings settings);
}

public enum EventKind { Log, Step, State, Consent, Metrics, Endpoint, Completed }
public enum LogLevel { Info, Ok, Warn, Error }

public sealed record ConsentOption(string Id, string Label, bool Primary = false);
public sealed record ConsentRequest(Guid Id, string Kind, string Title, string Body, IReadOnlyList<ConsentOption> Options);

/// <summary>Mensagem versionada do worker para a interface, o CMD e o log. Uma só fonte para os três.</summary>
public sealed record SessionEvent
{
    public int V { get; init; } = 1;
    public long Seq { get; init; }
    public Guid SessionId { get; init; }
    public DateTimeOffset AtUtc { get; init; }
    public EventKind Kind { get; init; }
    public LogLevel Level { get; init; }
    public string Code { get; init; } = "";
    public string Message { get; init; } = "";
    public int? Step { get; init; }
    public StepStatus? StepStatus { get; init; }
    public LauncherState? State { get; init; }
    public ConsentRequest? Consent { get; init; }
    public LatencyStats? Metrics { get; init; }
    public EndpointCandidate? Endpoint { get; init; }
    public SessionOutcome? Outcome { get; init; }
    public string? ReportPath { get; init; }

    public string ConsoleLine()
    {
        var tag = Level switch { LogLevel.Ok => "[ OK ]", LogLevel.Warn => "[AVISO]", LogLevel.Error => "[ERRO]", _ => "[INFO]" };
        return $"{AtUtc.ToLocalTime():HH:mm:ss} {tag} {Message}";
    }

    public string LogLine() => $"{AtUtc.ToLocalTime():yyyy-MM-ddTHH:mm:ss.fffzzz} {Level,-5} {Code,-24} {(Step is { } s ? $"etapa {s}" : "-"),-8} {Message}";
}

/// <summary>Mensagens da interface para o worker. Só estes três tipos existem; não há canal para comandos.</summary>
public enum WorkerCommandType { Answer, Cancel, EndSession }
public sealed record WorkerCommand(int V, Guid SessionId, WorkerCommandType Type, Guid? ConsentId = null, string? OptionId = null);

public enum SessionMode { Preflight, Play }
public sealed record SessionRequest(int SchemaVersion, Guid SessionId, SessionMode Mode, string ProfileId, bool LaunchPreApproved, DateTimeOffset CreatedAtUtc)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public bool IsUsable(DateTimeOffset now) => SchemaVersion == AppInfo.SchemaVersion && SessionId != Guid.Empty
        && now - CreatedAtUtc < Lifetime && CreatedAtUtc - now < TimeSpan.FromMinutes(1);
}

public enum SessionOutcome { PreflightReady, Played, ObservedOnly, NeedsInput, Blocked, Cancelled, LaunchFailed, GameNotDetected, RecoveryPending, Faulted }
