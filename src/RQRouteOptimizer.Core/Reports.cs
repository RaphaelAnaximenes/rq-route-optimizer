using System.Globalization;
using System.Text;

namespace RQ.Core;

public sealed record ReportTarget(string Ip, int Port, string Protocol, TargetSource Source, bool Confirmed);
public sealed record ReportGame(string Channel, string State, string ProcessName, bool PathVerified, DateTimeOffset? DetectedAtUtc, DateTimeOffset? EndedAtUtc);
public sealed record ReportNetwork(string Label, string? Interface, string? InterfaceClass, string? RoutePrefix, string? NextHop, string? SourceAddress, string Profile, string? ProfileState);
public sealed record ReportScenario(Guid Id, string Role, string Method, string Profile, DateTimeOffset StartedAtUtc, DateTimeOffset EndedAtUtc, bool Preliminary, LatencyStats Metrics, IReadOnlyList<ProbeSample> Samples);
public sealed record ReportChange(string Description, ChangeStatus Status, string? Error);

public sealed record SessionReport
{
    public int SchemaVersion { get; init; } = AppInfo.SchemaVersion;
    public required Guid SessionId { get; init; }
    public string AppVersion { get; init; } = AppInfo.Version;
    public SessionMode Mode { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? EndedAtUtc { get; init; }
    public ReportTarget? Target { get; init; }
    public ReportGame? Game { get; init; }
    public ReportNetwork? Network { get; init; }
    public IReadOnlyList<ReportScenario> Scenarios { get; init; } = [];
    public IReadOnlyList<RouteObservation> RouteObservations { get; init; } = [];
    public IReadOnlyList<EndpointCandidate> ObservedEndpoints { get; init; } = [];
    public IReadOnlyList<ReportChange> Changes { get; init; } = [];
    /// <summary>Null significa que a sessão não terminou normalmente.</summary>
    public SessionOutcome? Outcome { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public static class ReportFormatter
{
    static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    public static string Ms(double? v) => v is null ? "—" : v.Value.ToString(v < 10 ? "0.0" : "0", Pt) + " ms";
    public static string Percent(double? v) => v is null ? "—" : v.Value.ToString("0.0", Pt) + "%";

    public static string OutcomeText(SessionOutcome? o) => o switch
    {
        SessionOutcome.PreflightReady => "Pré-verificação concluída",
        SessionOutcome.Played => "Jogo detectado e sessão encerrada",
        SessionOutcome.ObservedOnly => "Jogo já estava aberto; somente acompanhamento",
        SessionOutcome.NeedsInput => "Faltou configuração",
        SessionOutcome.Blocked => "Bloqueada por segurança",
        SessionOutcome.Cancelled => "Cancelada",
        SessionOutcome.LaunchFailed => "O launcher oficial não abriu",
        SessionOutcome.GameNotDetected => "Launcher aberto, jogo não detectado",
        SessionOutcome.RecoveryPending => "Restauração pendente",
        SessionOutcome.Faulted => "Erro inesperado",
        _ => "Interrompida"
    };

    /// <summary>Oculta endereços locais e saltos. O destino continua visível, pois já faz parte da configuração.</summary>
    public static SessionReport Redact(SessionReport r) => r with
    {
        Network = r.Network is null ? null : r.Network with
        {
            NextHop = IpTools.Mask(r.Network.NextHop), SourceAddress = IpTools.Mask(r.Network.SourceAddress),
            RoutePrefix = r.Network.RoutePrefix is null ? null : r.Network.RoutePrefix.EndsWith("/0", StringComparison.Ordinal) ? "rota padrão" : "rota específica"
        },
        RouteObservations = [.. r.RouteObservations.Select(Redact)]
    };

    public static RouteObservation Redact(RouteObservation o) => o with
    {
        Hops = [.. o.Hops.Select(h => h with { Ip = h.Ip is null ? null : IpTools.Mask(h.Ip) })],
        RawOutput = "[saída bruta omitida]", NetworkFingerprint = null
    };

    public static string ToText(SessionReport r)
    {
        var b = new StringBuilder();
        b.AppendLine($"{AppInfo.ProductName} {r.AppVersion} — relatório de sessão");
        b.AppendLine($"Sessão:      {r.SessionId}");
        b.AppendLine($"Início:      {r.StartedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss zzz", Pt)}");
        b.AppendLine($"Fim:         {(r.EndedAtUtc is { } e ? e.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss zzz", Pt) : "não registrado")}");
        b.AppendLine($"Resultado:   {OutcomeText(r.Outcome)}");
        if (r.Target is { } t) b.AppendLine($"Destino:     {t.Ip} porta {t.Port} {t.Protocol} ({(t.Confirmed ? "confirmado por você" : "não verificado")})");
        if (r.Game is { } g) b.AppendLine($"Jogo:        {g.ProcessName} — {g.State}");
        if (r.Network is { } n)
        {
            b.AppendLine($"Conexão:     {n.Label}");
            b.AppendLine($"Interface:   {n.Interface ?? "não identificada"}");
            b.AppendLine($"Perfil:      {n.Profile}{(n.ProfileState is null ? "" : " — " + n.ProfileState)}");
        }
        b.AppendLine();
        b.AppendLine("Medições (tempo de abertura de conexão TCP, não é o ping interno do jogo)");
        if (r.Scenarios.Count == 0) b.AppendLine("  Nenhuma medição nesta sessão.");
        foreach (var s in r.Scenarios)
        {
            var m = s.Metrics;
            b.AppendLine($"  {s.Role} · {s.Profile}{(s.Preliminary ? " · preliminar" : "")}");
            b.AppendLine($"    Média {Ms(m.AverageMs)}  Mediana {Ms(m.MedianMs)}  P95 {Ms(m.P95Ms)}{(m.IsP95Preliminary && m.P95Ms is not null ? " (amostra pequena)" : "")}  Jitter {Ms(m.JitterMs)}");
            b.AppendLine($"    Falhas TCP {Percent(m.FailurePercent)}  ({m.Succeeded} de {m.Attempted} conexões; {m.Cancelled} canceladas)");
        }
        if (r.ObservedEndpoints.Count > 0)
        {
            b.AppendLine().AppendLine("Conexões TCP observadas no processo do jogo");
            foreach (var o in r.ObservedEndpoints) b.AppendLine($"  {o.Text} — {o.Reason}");
        }
        foreach (var o in r.RouteObservations)
        {
            b.AppendLine().AppendLine($"Percurso {o.Method} (ICMP, pode diferir do TCP do jogo)");
            foreach (var h in o.Hops) b.AppendLine($"  {h.Number,2}  {h.Ip ?? "sem resposta",-40} {Ms(h.BestRtt)}");
        }
        b.AppendLine().AppendLine("Alterações feitas pelo RQ");
        if (r.Changes.Count == 0) b.AppendLine("  Nenhuma.");
        foreach (var c in r.Changes) b.AppendLine($"  {c.Description} — {c.Status}{(c.Error is null ? "" : ": " + c.Error)}");
        if (r.Warnings.Count > 0)
        {
            b.AppendLine().AppendLine("Avisos");
            foreach (var w in r.Warnings) b.AppendLine("  " + w);
        }
        b.AppendLine().AppendLine("Falhas TCP não equivalem a perda de pacotes. Este relatório não prova melhora de latência no jogo.");
        return b.ToString();
    }

    public static string ToCsv(SessionReport r)
    {
        var b = new StringBuilder("cenario;papel;perfil;horario_utc;resultado;ms\r\n");
        foreach (var s in r.Scenarios)
            foreach (var p in s.Samples)
                b.Append($"{s.Id};{Cell(s.Role)};{Cell(s.Profile)};{p.AtUtc.UtcDateTime:O};{p.Outcome};{p.Ms?.ToString("0.###", CultureInfo.InvariantCulture)}\r\n");
        return b.ToString();
    }

    // Um rótulo digitado pelo usuário não pode virar fórmula na planilha.
    static string Cell(string v) => "\"" + (v.Length > 0 && "=+-@\t".Contains(v[0]) ? "'" + v : v).Replace("\"", "\"\"") + "\"";
}
