using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using RQ.Core;
using RQ.Windows;

namespace RQ.App.ViewModels;

/// <summary>Campos editáveis das configurações e do assistente inicial. Nada é salvo até validar tudo.</summary>
public sealed class SettingsVm : Observable
{
    string launcher = "", gameName = "", gamePath = "", ip = "", port = "", waitMinutes = "", region = "", latitude = "", longitude = "", geo = "", reports = "", window = "", error = "", saved = "";
    bool confirmed, probes, showCmd, keepCmd, autoExport, includeIps; GamePriority priority;
    AppSettings original = new();

    public string Launcher { get => launcher; set => Edit(ref launcher, value); }
    public string GameName { get => gameName; set => Edit(ref gameName, value); }
    public string GamePath { get => gamePath; set => Edit(ref gamePath, value); }
    public string Ip { get => ip; set { if (Edit(ref ip, value)) TargetConfirmed = false; } }
    public string Port { get => port; set { if (Edit(ref port, value)) TargetConfirmed = false; } }
    public bool TargetConfirmed { get => confirmed; set => Edit(ref confirmed, value); }
    public bool ProbesAllowed { get => probes; set => Edit(ref probes, value); }
    public bool ShowCmd { get => showCmd; set => Edit(ref showCmd, value); }
    public bool KeepCmdOpen { get => keepCmd; set => Edit(ref keepCmd, value); }
    public bool AutoExport { get => autoExport; set => Edit(ref autoExport, value); }
    public bool IncludeAddresses { get => includeIps; set => Edit(ref includeIps, value); }
    public string ReportFolder { get => reports; set => Edit(ref reports, value); }
    public string WaitMinutes { get => waitMinutes; set => Edit(ref waitMinutes, value); }
    public string WindowMinutes { get => window; set => Edit(ref window, value); }
    public string Region { get => region; set => Edit(ref region, value); }
    public string Latitude { get => latitude; set => Edit(ref latitude, value); }
    public string Longitude { get => longitude; set => Edit(ref longitude, value); }
    public string GeoPath { get => geo; set => Edit(ref geo, value); }
    public bool PriorityNormal { get => priority == GamePriority.Normal; set { if (value) SetPriority(GamePriority.Normal); } }
    public bool PriorityAbove { get => priority == GamePriority.AboveNormal; set { if (value) SetPriority(GamePriority.AboveNormal); } }
    public bool PriorityHigh { get => priority == GamePriority.High; set { if (value) SetPriority(GamePriority.High); } }
    public string Error { get => error; set => Set(ref error, value); }
    public string Saved { get => saved; set => Set(ref saved, value); }
    public ObservableCollection<LauncherCandidate> Candidates { get; } = [];
    public bool HasCandidates => Candidates.Count > 0;

    public ICommand BrowseLauncher { get; }
    public ICommand BrowseGame { get; }
    public ICommand BrowseGeo { get; }
    public ICommand BrowseReports { get; }
    public ICommand UseCandidate { get; }

    public SettingsVm(IUi ui)
    {
        BrowseLauncher = new RelayCommand(() => { if (ui.PickFile("Escolha o launcher oficial do jogo", "Launcher (*.exe;*.lnk;*.url)|*.exe;*.lnk;*.url") is { } f) Launcher = f; });
        BrowseGame = new RelayCommand(() => { if (ui.PickFile("Escolha o executável do jogo", "Executável (*.exe)|*.exe") is { } f) { GamePath = f; GameName = Path.GetFileName(f); } });
        BrowseGeo = new RelayCommand(() => { if (ui.PickFile("Escolha a base local de localização", "CSV (*.csv)|*.csv") is { } f) GeoPath = f; });
        BrowseReports = new RelayCommand(() => { if (ui.PickFolder("Pasta dos relatórios") is { } f) ReportFolder = f; });
        UseCandidate = new RelayCommand(p => { if (p is LauncherCandidate c) Launcher = c.Location; });
    }

    bool Edit<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    { var changed = Set(ref field, value, name); if (changed) { Saved = ""; Error = ""; } return changed; }
    void SetPriority(GamePriority p) { priority = p; Saved = ""; Raise(nameof(PriorityNormal)); Raise(nameof(PriorityAbove)); Raise(nameof(PriorityHigh)); }

    public void Load(AppSettings s)
    {
        original = s;
        Launcher = s.Launcher?.Location ?? ""; GameName = s.GameProcess.Name; GamePath = s.GameProcess.FullPath ?? "";
        Ip = s.Target.Ip; Port = s.Target.Port.ToString(CultureInfo.InvariantCulture); TargetConfirmed = s.Target.Confirmed;
        ProbesAllowed = s.ActiveProbesAllowed; ShowCmd = s.ShowCmd; KeepCmdOpen = s.KeepCmdOpen; AutoExport = s.AutoExportReport; IncludeAddresses = s.IncludeAddressesInReport;
        ReportFolder = s.ReportFolder ?? ""; WaitMinutes = (s.GameWaitTimeoutSeconds / 60.0).ToString("0.#"); WindowMinutes = (s.Compare.WindowSeconds / 60.0).ToString("0.#");
        Region = s.OriginRegion?.Label ?? ""; Latitude = s.OriginRegion?.Latitude.ToString() ?? ""; Longitude = s.OriginRegion?.Longitude.ToString() ?? "";
        GeoPath = s.GeoDatabasePath ?? ""; SetPriority(s.Priority); Error = ""; Saved = "";
    }

    static bool Number(string text, out double v) => double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    public bool TryBuild(DateTimeOffset now, out AppSettings result)
    {
        result = original;
        bool Fail(string why) { Error = why; return false; }
        GameLaunchTarget? target = null;
        if (Launcher.Trim().Length > 0)
        {
            // Do .url fica só o endereço: mudar o arquivo depois não muda o que o RQ abre.
            if (InternetShortcut.IsShortcut(Launcher)) { if (!InternetShortcut.TryRead(Launcher, out var address, out var unread)) return Fail(unread); Launcher = address; }
            if (!GameLaunchTarget.TryCreate(Launcher, now, out target, out var why)) return Fail(why);
            if (!target!.IsUri && !File.Exists(target.Location)) return Fail("O launcher oficial não existe nesse caminho.");
        }
        if (!GameProcessIdentity.IsValidName(GameName.Trim())) return Fail("O processo do jogo precisa ser um nome como rqmain.exe.");
        var path = GamePath.Trim();
        if (path.Length > 0 && (!File.Exists(path) || !Path.GetFileName(path).Equals(GameName.Trim(), StringComparison.OrdinalIgnoreCase))) return Fail("O executável do jogo não existe ou tem outro nome.");
        if (!int.TryParse(Port, out var portNumber) || !IpTools.TryParseTarget(Ip, portNumber, out var endpoint)) return Fail("O destino precisa ser um IP e uma porta válidos.");
        if (!Number(WaitMinutes, out var wait) || wait is < 0.5 or > 30) return Fail("O tempo de espera do jogo vai de 0,5 a 30 minutos.");
        if (!Number(WindowMinutes, out var win) || win is < 0.5 or > 5) return Fail("Cada janela da comparação vai de 0,5 a 5 minutos.");
        RegionHint? origin = null;
        if (Region.Trim().Length > 0)
        {
            if (!Number(Latitude, out var lat) || lat is < -90 or > 90 || !Number(Longitude, out var lon) || lon is < -180 or > 180) return Fail("Informe latitude e longitude aproximadas da região, ou deixe a região vazia.");
            origin = new(Region.Trim(), lat, lon);
        }
        if (GeoPath.Trim().Length > 0 && !File.Exists(GeoPath.Trim())) return Fail("A base de localização não existe nesse caminho.");
        if (ReportFolder.Trim().Length > 0 && !Directory.Exists(ReportFolder.Trim())) return Fail("A pasta de relatórios não existe.");

        var ip = endpoint.Address.ToString();
        var same = original.Target.Ip == ip && original.Target.Port == portNumber;
        var isDefault = ip == AppInfo.DefaultTargetIp && portNumber == AppInfo.DefaultTargetPort;
        result = original with
        {
            Launcher = target is null ? null : target.Location == original.Launcher?.Location ? original.Launcher : target,
            GameProcess = new(GameName.Trim(), path.Length == 0 ? null : path),
            Target = same && original.Target.Confirmed == TargetConfirmed ? original.Target
                : new(ip, portNumber, same ? original.Target.Source : isDefault ? TargetSource.DefaultV02 : TargetSource.Manual, TargetConfirmed, TargetConfirmed ? now : null),
            ActiveProbesAllowed = ProbesAllowed,
            ActiveProbesAllowedAtUtc = !ProbesAllowed ? null : original.ActiveProbesAllowed ? original.ActiveProbesAllowedAtUtc : now,
            ShowCmd = ShowCmd, KeepCmdOpen = KeepCmdOpen, AutoExportReport = AutoExport, IncludeAddressesInReport = IncludeAddresses,
            ReportFolder = ReportFolder.Trim() is { Length: > 0 } r ? r : null, GameWaitTimeoutSeconds = (int)(wait * 60),
            Compare = original.Compare with { WindowSeconds = (int)(win * 60) },
            OriginRegion = origin, GeoDatabasePath = GeoPath.Trim() is { Length: > 0 } g ? g : null, Priority = priority
        };
        original = result; Error = "";
        return true;
    }
}

/// <summary>Primeira abertura: escolher o launcher oficial. Não testa nem abre nada.</summary>
public sealed class SetupVm(SettingsVm form, Func<bool> save, Action close) : OverlayVm
{
    public SettingsVm Form => form;
    public ICommand Save { get; } = new RelayCommand(() =>
    {
        if (form.Launcher.Trim().Length == 0) { form.Error = "Escolha o launcher oficial para continuar, ou use \"Configurar depois\"."; return; }
        if (save()) close();
    });
    public ICommand Later { get; } = new RelayCommand(close);
    public override void Dismiss() => close();
}

public sealed class AddProfileVm : OverlayVm
{
    readonly Action close; string label = "", tunnel = "", error = "", analysis = ""; ProfileKind kind = ProfileKind.WireGuardManual;
    public string Label { get => label; set => Set(ref label, value); }
    public string Tunnel { get => tunnel; set => Set(ref tunnel, value); }
    public string Error { get => error; set => Set(ref error, value); }
    public string Analysis { get => analysis; private set => Set(ref analysis, value); }
    public bool IsWireGuard { get => kind == ProfileKind.WireGuardManual; set { if (value) Kind(ProfileKind.WireGuardManual); } }
    public bool IsOtherNetwork { get => kind == ProfileKind.OtherNetwork; set { if (value) Kind(ProfileKind.OtherNetwork); } }
    public bool IsExternal { get => kind == ProfileKind.ExternalService; set { if (value) Kind(ProfileKind.ExternalService); } }
    public ICommand Save { get; }
    public ICommand Cancel { get; }
    public ICommand Analyze { get; }

    public AddProfileVm(IUi ui, IReadOnlyList<ConnectionProfile> existing, IEnumerable<string> activeTunnels, Action<ConnectionProfile> add, Action close)
    {
        this.close = close;
        if (activeTunnels.FirstOrDefault() is { } t) tunnel = t;
        Cancel = new RelayCommand(close);
        Save = new RelayCommand(() =>
        {
            var name = Label.Trim();
            if (name.Length is 0 or > 40) { Error = "Dê um nome de até 40 caracteres."; return; }
            if (existing.Any(p => p.Label.Equals(name, StringComparison.CurrentCultureIgnoreCase))) { Error = "Já existe um perfil com esse nome."; return; }
            if (IsWireGuard && !ConnectionProfile.IsValidTunnelName(Tunnel.Trim())) { Error = "Informe o nome do túnel como aparece no WireGuard (até 32 letras, números, _ = + . -)."; return; }
            add(new($"p-{Guid.NewGuid():N}", name, kind, IsWireGuard ? Tunnel.Trim() : null)); close();
        });
        Analyze = new RelayCommand(() =>
        {
            if (ui.PickFile("Escolha um perfil para conferir", "Perfil WireGuard (*.conf)|*.conf") is not { } file) return;
            try
            {
                if (new FileInfo(file).Length > WireGuardConfigValidator.MaxLength) { Analysis = "Arquivo grande demais para um perfil WireGuard."; return; }
                var r = WireGuardConfigValidator.Analyze(File.ReadAllText(file));
                Analysis = (r.Suitability switch { ConfigSuitability.Rejected => "Recusado. ", ConfigSuitability.ManualOnly => "Uso manual. ", _ => "Compatível. " }) + string.Join(" ", r.Reasons);
                if (r.Suitability != ConfigSuitability.Rejected && Tunnel.Length == 0) Tunnel = Path.GetFileNameWithoutExtension(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Analysis = "O arquivo não pôde ser lido."; }
        });
    }
    void Kind(ProfileKind k) { kind = k; Error = ""; Raise(nameof(IsWireGuard)); Raise(nameof(IsOtherNetwork)); Raise(nameof(IsExternal)); }
    public override void Dismiss() => close();
}
