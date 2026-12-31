using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Windows.Input;
using RQ.Core;
using RQ.Windows;

namespace RQ.App.ViewModels;

public sealed partial class MainViewModel
{
    MapModel? map; RouteObservation? route, reference; bool showHops, tracing; string diagnostics = "", traceStatus = "", historyText = ""; CancellationTokenSource? traceStop; HistoryVm? selectedHistory;

    public ICommand ToggleHops { get; private set; } = null!;
    public ICommand MeasureRoute { get; private set; } = null!;
    public ICommand PathPing { get; private set; } = null!;
    public ICommand CancelTrace { get; private set; } = null!;
    public ICommand RefreshDiagnostics { get; private set; } = null!;
    public ICommand SaveDiagnostics { get; private set; } = null!;
    public ICommand SaveSupport { get; private set; } = null!;
    public ICommand FindEndpoints { get; private set; } = null!;
    public ICommand ConfirmEndpoint { get; private set; } = null!;
    public ICommand ExportHistory { get; private set; } = null!;

    public ObservableCollection<HopVm> Hops { get; } = [];
    public ObservableCollection<EndpointVm> Endpoints { get; } = [];
    public ObservableCollection<HistoryVm> History { get; } = [];
    public MapModel? Map { get => map; private set => Set(ref map, value); }
    public bool ShowHops { get => showHops; private set { if (Set(ref showHops, value)) { Raise(nameof(ShowMap)); Raise(nameof(HopsLabel)); } } }
    public bool ShowMap => !showHops;
    public string HopsLabel => showHops ? "Ver mapa" : "Ver saltos";
    public bool Tracing => tracing;
    public bool HasReference => map?.Reference.Count > 0;
    public bool HasHops => Hops.Count > 0;
    public string MapSubtitle => IsDemo ? "Exemplo fictício" : route is null ? "Nenhum percurso medido" : $"Medido em {route.StartedAtUtc.ToLocalTime():dd/MM HH:mm}{(route.Error is null ? "" : ", incompleto")}. ICMP, pode diferir do jogo.";
    public string TraceStatus { get => traceStatus; private set => Set(ref traceStatus, value); }
    public string DiagnosticsText { get => diagnostics; private set => Set(ref diagnostics, value); }
    public string HistoryText { get => historyText; private set => Set(ref historyText, value); }
    public string EndpointHint => Endpoints.Count == 0 ? "Abra o jogo, entre no mundo e procure as conexões. Isso só lê a tabela do Windows." : "Confirme o endereço do mundo do jogo. Portas 80 e 443 costumam ser login ou atualização.";
    public HistoryVm? SelectedHistory { get => selectedHistory; set { if (Set(ref selectedHistory, value)) HistoryText = value is null ? "" : ReportFormatter.ToText(settings.IncludeAddressesInReport ? value.Report : ReportFormatter.Redact(value.Report)); } }

    void InitDiagnostics()
    {
        ToggleHops = new RelayCommand(() => ShowHops = !ShowHops, () => IsLive);
        bool Free() => IsLive && !tracing && !Comparing;
        MeasureRoute = new AsyncCommand(TraceAsync, OnError, Free);
        PathPing = new AsyncCommand(PathPingAsync, OnError, () => Free() && !sessionActive);
        CancelTrace = new RelayCommand(() => traceStop?.Cancel(), () => tracing);
        RefreshDiagnostics = new AsyncCommand(async () => { DiagnosticsText = "Lendo…"; try { DiagnosticsText = await Task.Run(() => DiagnosticsCollector.Collect(host)); } catch { DiagnosticsText = ""; throw; } await RefreshEnvironmentAsync(); }, OnError, () => IsLive);
        SaveDiagnostics = new AsyncCommand(() => SaveDiagnosticsAsync(false), OnError, () => IsLive);
        SaveSupport = new AsyncCommand(() => SaveDiagnosticsAsync(true), OnError, () => IsLive);
        FindEndpoints = new AsyncCommand(FindEndpointsAsync, OnError, () => IsLive);
        ConfirmEndpoint = new RelayCommand(p =>
        {
            if (p is not EndpointVm e) return;
            SaveNow(settings with { Target = new(e.Candidate.Ip, e.Candidate.Port, TargetSource.Observed, true, host.Clock.UtcNow) });
            AppendConsole($"[ OK ] Destino confirmado: {settings.Target.Endpoint}."); RebuildEndpoints();
        }, () => IsLive && !sessionActive && !Comparing);
        ExportHistory = new AsyncCommand(() => { if (selectedHistory is { } h) { var f = host.Sessions.Export(h.Report, settings); AppendConsole("[ OK ] Relatório salvo: " + Path.GetFileName(f)); ui.OpenFolder(Path.GetDirectoryName(f)!); } return Task.CompletedTask; }, OnError, () => selectedHistory is not null);
    }

    async Task SaveDiagnosticsAsync(bool support)
    {
        var folder = host.Paths.Reports(settings);
        var text = await Task.Run(() => DiagnosticsCollector.Collect(host)); if (support) text = Sanitizer.ForSupport(text);
        var file = Path.Combine(folder, $"rq-diagnostico-{DateTime.Now:yyyyMMdd-HHmmss}{(support ? "-suporte" : "")}.txt");
        await Task.Run(() => AtomicFile.Write(file, text)); AppendConsole("[ OK ] Diagnóstico salvo: " + Path.GetFileName(file)); ui.OpenFolder(folder);
    }

    async Task FindEndpointsAsync()
    {
        var (games, found) = await Task.Run(() =>
        {
            var g = host.Discovery.FindGameProcesses(settings.GameProcess);
            return (g.Count, g.Count == 0 ? [] : EndpointSelector.Rank(host.Connections.GetConnections(), g.Select(x => x.ProcessId).ToHashSet(), settings.Target));
        });
        Endpoints.Clear(); foreach (var c in found) AddEndpoint(c);
        Status = games == 0 ? $"{settings.GameProcess.Name} não está aberto" : found.Count == 0 ? "O jogo está aberto, mas sem conexão TCP visível" : $"{found.Count} conexão(ões) do jogo encontrada(s)";
        Raise(nameof(EndpointHint));
    }
    void AddEndpoint(EndpointCandidate c)
    {
        if (Endpoints.Any(e => e.Candidate.Ip == c.Ip && e.Candidate.Port == c.Port)) return;
        Endpoints.Add(new(c, c.Text, c.Reason, settings.Target.Confirmed && settings.Target.Ip == c.Ip && settings.Target.Port == c.Port)); Raise(nameof(EndpointHint));
    }
    void RebuildEndpoints() { var all = Endpoints.Select(e => e.Candidate).ToList(); Endpoints.Clear(); foreach (var c in all) AddEndpoint(c); }

    async Task TraceAsync()
    {
        if (!await EnsureProbeConsentAsync("O tracert envia pacotes ICMP até o destino e leva até 3 minutos.")) return;
        await WithTrace("Medindo o percurso…", async ct =>
        {
            var ip = IPAddress.Parse(settings.Target.Ip); var before = await Task.Run(() => host.Network.Capture(ip), CancellationToken.None);
            var r = await host.Trace.TraceAsync(ip, before.Fingerprint, ct);
            if (r.Hops.Count > 0) host.Sessions.SaveTrace(r);
            LoadTraces(); return r.Error ?? $"Percurso medido: {r.Hops.Count} saltos.";
        });
    }
    async Task PathPingAsync()
    {
        if (!await EnsureProbeConsentAsync("O pathping envia vários pacotes ICMP a cada salto e leva alguns minutos.")) return;
        await WithTrace("Pathping em andamento; leva alguns minutos…", async ct =>
        {
            var r = await TracertService.PathPingAsync(IPAddress.Parse(settings.Target.Ip), ct);
            DiagnosticsText = Sanitizer.Clean(r.StdOut + r.StdErr) + "\nPerda em um salto do meio não prova perda no destino: roteadores limitam respostas ICMP.";
            return r.Status switch { ToolStatus.Cancelled => "Pathping cancelado.", ToolStatus.TimedOut => "Pathping passou do tempo limite.", ToolStatus.StartFailed => "O pathping não abriu.", _ => r.ExitCode == 0 ? "Pathping concluído." : $"Pathping terminou com código {r.ExitCode}." };
        });
    }
    async Task WithTrace(string text, Func<CancellationToken, Task<string>> run)
    {
        using var stop = traceStop = new CancellationTokenSource(); tracing = true; TraceStatus = text; Raise(nameof(Tracing)); CommandManager.InvalidateRequerySuggested();
        try { TraceStatus = await run(stop.Token); AppendConsole("[INFO] " + TraceStatus); }
        catch { TraceStatus = "O teste falhou."; throw; }
        finally { tracing = false; traceStop = null; Raise(nameof(Tracing)); CommandManager.InvalidateRequerySuggested(); }
    }

    void LoadTraces()
    {
        var all = host.Sessions.LoadTraces().Where(t => t.Destination == settings.Target.Ip).ToList();
        route = all.FirstOrDefault(); reference = route is null ? null : all.FirstOrDefault(t => t.NetworkFingerprint != route.NetworkFingerprint);
        RebuildMap();
    }
    void RebuildMap()
    {
        if (IsDemo) return;
        Map = MapResolver.Build(snapshot, settings.Target, route, reference, settings.OriginRegion, geo);
        Hops.Clear();
        foreach (var h in route?.Hops ?? [])
        {
            var l = geo.Find(h.Ip);
            Hops.Add(new(h.Number.ToString("00"), h.Ip ?? "sem resposta", h.Status == HopStatus.Unreachable ? "inacessível" : h.Ip is null ? "?" : IpTools.ScopeLabel(h.Scope), ReportFormatter.Ms(h.BestRtt), l is null ? "não identificada" : $"{l.Label} (estimada, {l.Source})"));
        }
        RaiseMap();
    }
    void RaiseMap() { foreach (var n in new[] { nameof(MapSubtitle), nameof(HasReference), nameof(HasHops) }) Raise(n); }

    void LoadHistory()
    {
        var keep = selectedHistory?.Report.SessionId; History.Clear();
        foreach (var h in host.Sessions.LoadHistory().Take(200))
        {
            var r = h.Report;
            History.Add(new(r, r.StartedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), r.Mode == SessionMode.Play ? "Jogo" : "Pré-verificação", ReportFormatter.OutcomeText(r.Outcome), r.Network?.Label ?? "—", ReportFormatter.Ms(r.Scenarios.LastOrDefault()?.Metrics.AverageMs)));
        }
        SelectedHistory = History.FirstOrDefault(h => h.Report.SessionId == keep) ?? History.FirstOrDefault();
        lastReport = History.FirstOrDefault()?.Report; LoadComparisons();
    }
}
