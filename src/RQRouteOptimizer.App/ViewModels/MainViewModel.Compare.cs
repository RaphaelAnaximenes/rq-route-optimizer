using System.Collections.ObjectModel;
using System.Windows.Input;
using RQ.Core;
using RQ.Windows;

namespace RQ.App.ViewModels;

public sealed partial class MainViewModel
{
    CancellationTokenSource? compareStop; bool comparing; string compareStatus = "", verdict = "", verdictDetail = ""; IReadOnlyList<ProbeSample>? chart; double progress;

    public ICommand StartCompare { get; private set; } = null!;
    public ICommand CancelCompare { get; private set; } = null!;
    public ICommand ShowComparison { get; private set; } = null!;
    public ObservableCollection<ScenarioVm> Scenarios { get; } = [];
    public ObservableCollection<ComparisonVm> Comparisons { get; } = [];
    public bool Comparing => comparing;
    public string CompareStatus { get => compareStatus; private set => Set(ref compareStatus, value); }
    public string Verdict { get => verdict; private set => Set(ref verdict, value); }
    public string VerdictDetail { get => verdictDetail; private set => Set(ref verdictDetail, value); }
    public IReadOnlyList<ProbeSample>? Chart { get => chart; private set => Set(ref chart, value); }
    public double Progress { get => progress; private set => Set(ref progress, value); }
    public string CompareTarget => settings.Target.StatusLabel;
    public string CompareCandidate => SelectedProfile.Kind == ProfileKind.Current ? "Selecione ou cadastre outra conexão para ser a candidata." : $"Candidata: {SelectedProfile.Label}";
    public string ComparePlan
    {
        get { var o = settings.Compare.Clamp(); return $"Três janelas de até {o.WindowSeconds / 60.0:0.#} min: atual, candidata e atual de novo. Uma conexão TCP a cada {o.IntervalSeconds} s, no máximo {o.MaxAttempts} por janela."; }
    }

    void InitCompare()
    {
        StartCompare = new AsyncCommand(CompareAsync, OnError, () => IsLive && !comparing && !sessionActive && SelectedProfile.Kind != ProfileKind.Current);
        CancelCompare = new RelayCommand(() => { compareStop?.Cancel(); }, () => comparing);
        ShowComparison = new RelayCommand(p => { if (p is ComparisonVm c) Show(c.Result); });
    }
    void RaiseCompare() { foreach (var n in new[] { nameof(Comparing), nameof(CompareTarget), nameof(CompareCandidate), nameof(ComparePlan) }) Raise(n); CommandManager.InvalidateRequerySuggested(); }

    /// <summary>Destino confirmado e autorização explícita, antes de qualquer pacote sair.</summary>
    async Task<bool> EnsureProbeConsentAsync(string action)
    {
        if (!settings.Target.Confirmed)
        {
            if (await AskAsync("Confirme o destino primeiro", $"{settings.Target.Endpoint} é o padrão do código antigo; o servidor atual pode ser outro.\nAbra o jogo e use Diagnósticos para ver as conexões reais, ou confirme este destino se tiver certeza.",
                new("diag", "Ir para Diagnósticos", true), new("confirm", "Este destino está certo"), new("cancel", "Cancelar")) is var a && a == "diag") { Navigate(Page.Diagnostics); return false; }
            if (a != "confirm") return false;
            SaveNow(settings with { Target = settings.Target with { Confirmed = true, ConfirmedAtUtc = host.Clock.UtcNow } });
        }
        if (settings.ActiveProbesAllowed) return true;
        if (await AskAsync("Permitir testes de conexão?", $"{action}\nO teste só abre e fecha conexões com {settings.Target.Endpoint}; não envia comandos do jogo.\nConfira antes se as regras do seu canal do Royal Quest e do provedor permitem esse uso. Você pode desligar em Configurações.",
            new("allow", "Permitir", true), new("cancel", "Não permitir")) != "allow") return false;
        SaveNow(settings with { ActiveProbesAllowed = true, ActiveProbesAllowedAtUtc = host.Clock.UtcNow });
        return true;
    }
    void SaveNow(AppSettings s) { host.Settings.Save(s); ApplySettings(s.Normalize()); Form.Load(settings); }

    async Task CompareAsync()
    {
        var candidate = SelectedProfile;
        if (!await EnsureProbeConsentAsync("A comparação mede o tempo de abrir uma conexão TCP com o destino.")) return;
        if (!candidate.ProbeSharesRoute && await AskAsync("A comparação não será conclusiva", "Um serviço externo pode desviar só o jogo. A sonda do RQ não consegue confirmar que usa a mesma rota, então nenhuma recomendação será feita.",
            new("go", "Medir mesmo assim", true), new("cancel", "Cancelar")) != "go") return;
        using var gate = SessionLock.TryAcquire(host.Paths) ?? throw new InvalidOperationException("Já existe uma sessão em andamento.");
        using var stop = compareStop = new CancellationTokenSource();
        comparing = true; Scenarios.Clear(); Verdict = ""; VerdictDetail = ""; Chart = null; RaiseCompare(); RaiseSession();
        try
        {
            IpTools.TryParseTarget(settings.Target.Ip, settings.Target.Port, out var target);
            var runner = new ComparisonRunner(host.Probe, host.Network, host.Discovery, host.Clock);
            var report = new Progress<ComparisonProgress>(p =>
            {
                Chart = p.Samples; Progress = 100.0 * p.Samples.Count / p.MaxAttempts;
                CompareStatus = $"Janela {ComparisonEvaluator.RoleLabel(p.Role)}: {p.Stats.Attempted} tentativas, média {ReportFormatter.Ms(p.Stats.AverageMs)}, falhas {ReportFormatter.Percent(p.Stats.FailurePercent)}.";
            });
            var result = await runner.RunAsync(target, candidate, settings.Compare, settings.Thresholds, settings.GameProcess, (role, ct) => ConfirmSwitchAsync(role, candidate, ct), report, stop.Token);
            if (result.Scenarios.Count > 0) host.Sessions.SaveComparison(result);
            Show(result); AppendConsole($"[INFO] Comparação encerrada: {Verdict}");
        }
        finally { comparing = false; compareStop = null; Progress = 0; CompareStatus = ""; RaiseSession(); RebuildProfiles(); LoadComparisons(); await RefreshEnvironmentAsync(); }
    }

    async Task<bool> ConfirmSwitchAsync(ScenarioRole role, ConnectionProfile candidate, CancellationToken ct)
    {
        var (title, body) = role switch
        {
            ScenarioRole.BaselineStart => ("Janela 1 de 3: conexão atual", $"Deixe \"{candidate.Label}\" desligada e o jogo fechado."),
            ScenarioRole.Candidate => ("Janela 2 de 3: candidata", candidate.Kind == ProfileKind.WireGuardManual ? $"Ative o túnel \"{candidate.TunnelName}\" no cliente oficial do WireGuard." : $"Conecte \"{candidate.Label}\" agora."),
            _ => ("Janela 3 de 3: conexão atual de novo", $"Desligue \"{candidate.Label}\" e volte à conexão inicial.")
        };
        while (true)
        {
            CompareStatus = title;
            var d = new DialogVm(title, body + "\nO RQ não troca a conexão por você.", [new("go", "Pronto, medir", true), new("cancel", "Cancelar comparação")]); Push(d);
            using var reg = ct.Register(d.Dismiss);
            string a; try { a = await d.Answer; } finally { Pop(d); }
            if (a != "go" || ct.IsCancellationRequested) return false;
            if (role != ScenarioRole.Candidate || candidate.Kind != ProfileKind.WireGuardManual) return true;
            var state = await Task.Run(() => host.WireGuard.Inspect(host.Network.Capture(System.Net.IPAddress.Parse(settings.Target.Ip)), candidate.TunnelName), CancellationToken.None);
            if (state.State == WireGuardState.Verified) return true;
            body = $"{state.Message}\nAtive o túnel \"{candidate.TunnelName}\" e tente de novo.";
        }
    }

    void Show(ComparisonResult r)
    {
        Scenarios.Clear();
        foreach (var s in r.Scenarios)
        {
            var m = s.Stats;
            Scenarios.Add(new(ComparisonEvaluator.RoleLabel(s.Role), s.ProfileLabel, ReportFormatter.Ms(m.AverageMs), ReportFormatter.Ms(m.MedianMs), ReportFormatter.Ms(m.P95Ms), ReportFormatter.Ms(m.JitterMs), ReportFormatter.Percent(m.FailurePercent), $"{m.Succeeded}/{m.Attempted}", ComparisonEvaluator.ValidityLabel(s.Validity)));
        }
        Chart = r.Scenarios.FirstOrDefault(s => s.Role == ScenarioRole.Candidate)?.Samples ?? r.Scenarios.LastOrDefault()?.Samples;
        var consistent = ComparisonEvaluator.IsConsistent(host.Sessions.LoadComparisons(), r.Candidate.Id, r.Target);
        Verdict = VerdictText(r.Assessment.Verdict, consistent);
        VerdictDetail = string.Join(" ", r.Assessment.Reasons);
    }
    static string VerdictText(ComparisonVerdict v, bool consistent = false) => v switch
    {
        ComparisonVerdict.CandidateBetter => consistent ? "A candidata foi melhor em testes repetidos" : "A candidata foi melhor neste teste",
        ComparisonVerdict.KeepBaseline => "Mantenha a conexão atual",
        _ => "Resultado inconclusivo"
    };
    void LoadComparisons()
    {
        Comparisons.Clear();
        foreach (var c in host.Sessions.LoadComparisons().Take(50)) Comparisons.Add(new(c, c.StartedAtUtc.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), c.Candidate.Label, VerdictText(c.Assessment.Verdict)));
    }
}
