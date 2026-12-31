using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using RQ.Core;
using RQ.Windows;

namespace RQ.App.ViewModels;

public enum Page { Launcher, Compare, History, Diagnostics, Settings }

/// <summary>Estado da janela. O fluxo de sessão fica no worker; aqui só se mostram eventos e se enviam respostas.</summary>
public sealed partial class MainViewModel : Observable
{
    readonly RqHost host; readonly IUi ui; readonly string appFolder;
    readonly List<OverlayVm> overlays = [];
    AppSettings settings = new();
    GeoDatabase geo = GeoDatabase.Empty;
    Page page = Page.Launcher;
    string status = LauncherStateMachine.Text(LauncherState.Idle), connection = "Lendo a rede…", wireGuard = "WireGuard: lendo…";
    NetworkSnapshot? snapshot; WireGuardStatus? wg;

    public bool IsDemo { get; }
    public bool IsLive => !IsDemo;
    public string Version => $"v{AppInfo.Version}";
    public AppSettings Settings => settings;
    public ObservableCollection<StepVm> Steps { get; } =
    [
        new(1, "Verificar jogo e destino", "Launcher oficial e porta TCP"), new(2, "Validar acesso à rede", "Interface e rota em uso"),
        new(3, "Comparar / confirmar perfil", "Preserva a conexão atual"), new(4, "Preparar restauração", "Alterações só com sua confirmação")
    ];
    public ObservableCollection<ProfileVm> Profiles { get; } = [];
    public SettingsVm Form { get; }

    public Page Page { get => page; private set { if (Set(ref page, value)) foreach (var n in new[] { nameof(IsLauncher), nameof(IsCompare), nameof(IsHistory), nameof(IsDiagnostics), nameof(IsSettings) }) Raise(n); } }
    public bool IsLauncher => page == Page.Launcher;
    public bool IsCompare => page == Page.Compare;
    public bool IsHistory => page == Page.History;
    public bool IsDiagnostics => page == Page.Diagnostics;
    public bool IsSettings => page == Page.Settings;

    public OverlayVm? Overlay => overlays.LastOrDefault();
    public bool HasOverlay => overlays.Count > 0;
    public string Status { get => status; private set => Set(ref status, value); }
    public string Connection { get => connection; private set => Set(ref connection, value); }
    public string WireGuard { get => wireGuard; private set => Set(ref wireGuard, value); }

    public ICommand Go { get; }
    public ICommand DismissOverlay { get; }
    public ICommand AddProfile { get; }
    public ICommand SaveSettings { get; }
    public ICommand ReloadSettings { get; }
    public ICommand OpenReports { get; }
    public ICommand OpenDemo { get; }
    public ICommand OpenWireGuard { get; }

    public MainViewModel(RqHost host, IUi ui, string appFolder, bool demo = false)
    {
        this.host = host; this.ui = ui; this.appFolder = appFolder; IsDemo = demo;
        Form = new(ui);
        Go = new RelayCommand(p => { if (p is Page t || Enum.TryParse(p as string, out t)) Navigate(t); }, () => IsLive);
        DismissOverlay = new RelayCommand(() => Overlay?.Dismiss(), () => HasOverlay);
        AddProfile = new RelayCommand(ShowAddProfile, () => IsLive && !SessionActive && !Comparing);
        SaveSettings = new RelayCommand(() => TrySave(), () => IsLive && !SessionActive && !Comparing);
        ReloadSettings = new RelayCommand(() => Form.Load(settings), () => IsLive);
        OpenReports = new RelayCommand(() => { var f = host.Paths.Reports(settings); Directory.CreateDirectory(f); ui.OpenFolder(f); }, () => IsLive);
        OpenDemo = new RelayCommand(ui.OpenDemo, () => IsLive);
        OpenWireGuard = new RelayCommand(() => { if (wg?.ClientPath is { } p && wg.State != WireGuardState.UntrustedBinary) ui.OpenProgram(p); }, () => IsLive && wg?.ClientPath is not null && wg.State != WireGuardState.UntrustedBinary);
        InitSession(); InitCompare(); InitDiagnostics();
        if (demo) LoadDemo(); else LoadLive();
    }

    void LoadDemo()
    {
        Connection = "Demonstração"; WireGuard = "Dados simulados"; Status = "Demonstração: nenhuma ação real";
        foreach (var (p, s) in DemoData.Profiles) Profiles.Add(new(p, p.Label, s, "simulado", p.Id == "demo-wg", new RelayCommand(() => { }, () => false), null));
        Metrics = DemoData.Profiles[1].Stats; MetricsNote = "Valores simulados"; Map = DemoData.Map();
        foreach (var l in DemoData.Console) AppendConsole(l);
        RaiseMap();
    }

    void LoadLive()
    {
        settings = host.Settings.Load(out var warning); Form.Load(settings);
        AppendConsole($"[INFO] RQ Launcher {AppInfo.Version}. Nada é testado nem alterado ao abrir.");
        if (warning is not null) AppendConsole("[AVISO] " + warning);
        LoadGeo(); RebuildProfiles(); LoadHistory(); LoadTraces();
    }

    /// <summary>Chamado depois que a janela aparece. Só leitura local.</summary>
    public async Task StartAsync(bool play)
    {
        if (IsDemo) return;
        await RefreshEnvironmentAsync();
        if (host.Launcher.IsElevated) { AppendConsole("[AVISO] O RQ está aberto como administrador. Feche e abra normalmente."); }
        host.Sessions.ApplyRetention(settings, host.RecoveryStore, host.Clock.UtcNow);
        await CheckInterruptedAsync();
        if (settings.Launcher is null) { if (await SetupAsync() && play) await StartSessionAsync(SessionMode.Play, false); }
        else if (play) await StartSessionAsync(SessionMode.Play, false);
    }

    public async Task RefreshEnvironmentAsync()
    {
        var target = System.Net.IPAddress.Parse(settings.Target.Ip);
        (snapshot, wg) = await Task.Run(() => { var s = host.Network.Capture(target); return (s, host.WireGuard.Inspect(s)); });
        Connection = snapshot.ConnectionLabel;
        WireGuard = wg.State switch
        {
            WireGuardState.NotInstalled => "WireGuard: não encontrado", WireGuardState.UntrustedBinary => "WireGuard: arquivo não confiável", WireGuardState.InstalledNoActiveTunnel => "WireGuard: sem túnel ativo",
            WireGuardState.Inactive => "WireGuard: túnel parado", WireGuardState.Activating => "WireGuard: ativando", WireGuardState.ActiveNoRoute => "WireGuard: ativo, fora da rota", WireGuardState.Verified => "WireGuard: em uso na rota", _ => "WireGuard: falha na leitura"
        };
        RebuildProfiles(); RebuildMap(); CommandManager.InvalidateRequerySuggested();
    }

    void Navigate(Page target)
    {
        Page = target;
        if (target == Page.History) LoadHistory();
        if (target == Page.Settings) { Form.Load(settings); FindLaunchers(); }
        if (target == Page.Diagnostics && DiagnosticsText.Length == 0) RefreshDiagnostics.Execute(null);
    }

    void OnError(Exception e) { var m = Sanitizer.Describe(e); Status = "Falhou: " + Sanitizer.CleanLine(e.Message); AppendConsole("[ERRO] " + m); }

    // ---- painéis ----
    void Push(OverlayVm o) { overlays.Add(o); Raise(nameof(Overlay)); Raise(nameof(HasOverlay)); CommandManager.InvalidateRequerySuggested(); }
    void Pop(OverlayVm o) { overlays.Remove(o); Raise(nameof(Overlay)); Raise(nameof(HasOverlay)); CommandManager.InvalidateRequerySuggested(); }
    public async Task<string> AskAsync(string title, string body, params ConsentOption[] options)
    {
        var d = new DialogVm(title, body, options); Push(d);
        try { return await d.Answer; } finally { Pop(d); }
    }

    Task<bool> SetupAsync()
    {
        Form.Load(settings); FindLaunchers();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        SetupVm? vm = null;
        vm = new(Form, TrySave, () => { Pop(vm!); done.TrySetResult(settings.Launcher is not null); });
        Push(vm); return done.Task;
    }

    void FindLaunchers()
    {
        Form.Candidates.Clear();
        foreach (var c in host.Discovery.FindLaunchers()) Form.Candidates.Add(c);
        Form.UseCandidate.CanExecute(null);
    }

    bool TrySave()
    {
        if (!Form.TryBuild(host.Clock.UtcNow, out var next)) return false;
        try { host.Settings.Save(next); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Form.Error = "As configurações não foram salvas: " + Sanitizer.CleanLine(e.Message); return false; }
        ApplySettings(next); Form.Load(settings); Form.Saved = "Configurações salvas."; return true;
    }

    void ApplySettings(AppSettings next)
    {
        var targetChanged = settings.Target.Endpoint != next.Target.Endpoint;
        settings = next; LoadGeo(); RebuildProfiles(); if (targetChanged) LoadTraces(); RebuildMap(); RaiseSession(); Raise(nameof(TargetText)); Raise(nameof(CompareTarget));
        if (targetChanged) _ = RefreshEnvironmentAsync();
    }

    void LoadGeo()
    {
        geo = GeoDatabase.Empty;
        if (settings.GeoDatabasePath is not { } p) return;
        try
        {
            if (new FileInfo(p).Length > 20_000_000) { AppendConsole("[AVISO] A base de localização tem mais de 20 MB e não foi carregada."); return; }
            geo = GeoDatabase.Parse(File.ReadAllText(p), out var errors);
            if (errors.Count > 0) AppendConsole($"[AVISO] Base de localização: {errors.Count} linha(s) ignorada(s).");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppendConsole("[AVISO] A base de localização não pôde ser lida."); }
    }

    // ---- perfis ----
    ConnectionProfile SelectedProfile => Profiles.FirstOrDefault(p => p.IsSelected)?.Profile ?? ConnectionProfile.Current;
    public string ProfileTag => "Perfil: " + (Profiles.FirstOrDefault(p => p.IsSelected)?.Label ?? "Conexão atual");
    public string ModeTag => IsDemo ? "Demonstração" : settings.ShowCmd ? "CMD visível" : "Modo discreto";

    void RebuildProfiles()
    {
        if (IsDemo) return;
        var list = host.Settings.LoadProfiles(out _); var comparisons = host.Sessions.LoadComparisons();
        var selected = list.Any(p => p.Id == settings.SelectedProfileId) ? settings.SelectedProfileId : ConnectionProfile.CurrentId;
        Profiles.Clear();
        foreach (var p in list)
        {
            var (stats, note) = LatestMetrics(p, comparisons);
            var remove = p.Kind == ProfileKind.Current ? null : new AsyncCommand(() => RemoveProfileAsync(p), OnError, () => !SessionActive && !Comparing);
            Profiles.Add(new(p, p.Kind == ProfileKind.Current && snapshot is not null ? snapshot.ConnectionLabel : p.Label, stats, note, p.Id == selected, new RelayCommand(() => SelectProfile(p.Id), () => !SessionActive && !Comparing), remove));
        }
        ShowSelectedMetrics(); Raise(nameof(ProfileTag)); Raise(nameof(ModeTag)); RaiseCompare();
    }

    (LatencyStats?, string) LatestMetrics(ConnectionProfile p, IReadOnlyList<ComparisonResult> comparisons)
    {
        var target = System.Net.IPEndPoint.Parse(settings.Target.Endpoint).ToString();
        foreach (var c in comparisons.Where(c => c.Target == target))
        {
            var valid = c.Scenarios.Where(s => s.Validity == ScenarioValidity.Valid && s.Stats.Succeeded > 0 && s.ProfileId == p.Id).ToList();
            if (valid.Count > 0) return (LatencyStats.FromWindows([.. valid.Select(v => v.Samples)]), $"Comparação de {c.StartedAtUtc.ToLocalTime():dd/MM HH:mm}");
        }
        var quick = host.Sessions.LoadHistory().Select(h => h.Report).FirstOrDefault(r => r.Scenarios.Count > 0 && r.Target?.Ip == settings.Target.Ip && r.Target.Port == settings.Target.Port
            && (r.Network?.Profile == p.Label || (p.Kind == ProfileKind.Current && r.Network?.Profile == ConnectionProfile.Current.Label)));
        return quick is not null && quick.Scenarios[^1].Metrics.Succeeded > 0 ? (quick.Scenarios[^1].Metrics, $"Preliminar, {quick.StartedAtUtc.ToLocalTime():dd/MM HH:mm}") : (null, "Sem medição");
    }

    void SelectProfile(string id)
    {
        foreach (var p in Profiles) p.IsSelected = p.Profile.Id == id;
        settings = settings with { SelectedProfileId = id }; host.Settings.Save(settings);
        ShowSelectedMetrics(); Raise(nameof(ProfileTag)); RaiseCompare();
    }

    void ShowSelectedMetrics() { var p = Profiles.FirstOrDefault(x => x.IsSelected); Metrics = p?.Stats; MetricsNote = p?.Note ?? "Sem medição"; }

    void ShowAddProfile()
    {
        AddProfileVm? vm = null;
        vm = new(ui, host.Settings.LoadProfiles(out _), wg?.Tunnels.Where(t => t.ServiceStatus == "Running").Select(t => t.Name) ?? [], p =>
        {
            host.Settings.SaveProfiles([.. host.Settings.LoadProfiles(out _), p]);
            settings = settings with { SelectedProfileId = p.Id }; host.Settings.Save(settings); RebuildProfiles();
            AppendConsole($"[INFO] Perfil \"{p.Label}\" cadastrado. O RQ não ativa a conexão por você.");
        }, () => Pop(vm!));
        Push(vm);
    }

    async Task RemoveProfileAsync(ConnectionProfile p)
    {
        if (await AskAsync($"Remover \"{p.Label}\"?", "Só o cadastro no RQ será removido. O túnel e o arquivo no WireGuard continuam como estão.", new("remove", "Remover do RQ", true), new("cancel", "Manter")) != "remove") return;
        host.Settings.SaveProfiles(host.Settings.LoadProfiles(out _).Where(x => x.Id != p.Id));
        if (settings.SelectedProfileId == p.Id) { settings = settings with { SelectedProfileId = ConnectionProfile.CurrentId }; host.Settings.Save(settings); }
        RebuildProfiles();
    }

    // ---- indicadores ----
    LatencyStats? metrics; string metricsNote = "Sem medição";
    public LatencyStats? Metrics { get => metrics; private set { metrics = value; foreach (var n in new[] { nameof(Metrics), nameof(Average), nameof(P95), nameof(Jitter), nameof(Failures), nameof(MetricsDetail) }) Raise(n); } }
    public string MetricsNote { get => metricsNote; private set => Set(ref metricsNote, value); }
    public string Average => ReportFormatter.Ms(metrics?.AverageMs);
    public string P95 => ReportFormatter.Ms(metrics?.P95Ms);
    public string Jitter => ReportFormatter.Ms(metrics?.JitterMs);
    public string Failures => ReportFormatter.Percent(metrics?.FailurePercent);
    public string MetricsDetail => metrics is null ? "Tempo de conexão TCP, não é o ping do jogo."
        : $"Mediana {ReportFormatter.Ms(metrics.MedianMs)}, {metrics.Attempted} tentativas{(metrics.IsP95Preliminary ? ", P95 preliminar" : "")}. Não é o ping do jogo.";
}
