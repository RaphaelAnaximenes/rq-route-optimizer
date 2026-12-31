using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RQ.Core;

public static class RqJson
{
    public static readonly JsonSerializerOptions Indented = Create(true);
    public static readonly JsonSerializerOptions Line = Create(false);
    static JsonSerializerOptions Create(bool indented) => new()
    {
        WriteIndented = indented,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };
}

public enum LaunchTargetKind { Executable, Shortcut, SteamUri, BaseUri }

/// <summary>Launcher oficial escolhido pelo usuário. É diferente do processo do jogo que será observado.</summary>
public sealed record GameLaunchTarget(LaunchTargetKind Kind, string Location, DateTimeOffset ConfirmedAtUtc, string? Label = null)
{
    static readonly Regex Steam = new(@"^steam://(rungameid|run)/\d{1,20}/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    /// <summary>Endereço que o launcher B.A.S.E. grava no atalho do jogo, por exemplo B.A.S.E.://runApp?appId=rq.</summary>
    static readonly Regex Base = new(@"^B\.A\.S\.E\.://runApp/?\?appId=[A-Za-z0-9_-]{1,40}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    [JsonIgnore] public bool IsUri => Kind is LaunchTargetKind.SteamUri or LaunchTargetKind.BaseUri;

    /// <summary>Aceita EXE, atalho .lnk e o endereço de abertura da Steam ou do B.A.S.E. Não aceita argumentos nem outros esquemas.</summary>
    public static bool TryCreate(string? text, DateTimeOffset now, out GameLaunchTarget? target, out string error)
    {
        target = null; error = "";
        text = text?.Trim().Trim('"') ?? "";
        if (text.Length == 0) { error = "Informe o launcher oficial."; return false; }
        if (Steam.IsMatch(text)) { target = new(LaunchTargetKind.SteamUri, text, now, "Steam"); return true; }
        if (Base.IsMatch(text)) { target = new(LaunchTargetKind.BaseUri, text, now, "B.A.S.E."); return true; }
        if (text.Contains("://", StringComparison.Ordinal)) { error = "Só são aceitos endereços steam://rungameid/<número> e B.A.S.E.://runApp?appId=<jogo>."; return false; }
        if (text.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || text.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(text))
        { error = "Use o caminho completo de um arquivo neste computador."; return false; }
        LaunchTargetKind? kind = Path.GetExtension(text).ToLowerInvariant() switch { ".exe" => LaunchTargetKind.Executable, ".lnk" => LaunchTargetKind.Shortcut, _ => null };
        if (kind is null) { error = "Escolha um arquivo .exe ou um atalho .lnk ou .url."; return false; }
        target = new(kind.Value, Path.GetFullPath(text), now, Path.GetFileNameWithoutExtension(text));
        return true;
    }
}

public sealed record GameProcessIdentity(string Name = AppInfo.DefaultProcessName, string? FullPath = null)
{
    public static bool IsValidName(string? n) =>
        !string.IsNullOrWhiteSpace(n) && n == Path.GetFileName(n) && n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && n.Length > 4 && n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
}

public enum TargetSource { DefaultV02, Manual, Observed }

public sealed record GameTarget(string Ip, int Port, TargetSource Source, bool Confirmed, DateTimeOffset? ConfirmedAtUtc)
{
    public static readonly GameTarget Default = new(AppInfo.DefaultTargetIp, AppInfo.DefaultTargetPort, TargetSource.DefaultV02, false, null);
    [JsonIgnore] public string Endpoint => Ip.Contains(':') ? $"[{Ip}]:{Port}" : $"{Ip}:{Port}";
    [JsonIgnore] public string StatusLabel => Confirmed ? $"{Endpoint} (confirmado)" : $"{Endpoint} (padrão do código, não verificado)";
}

public enum GamePriority { Normal, AboveNormal, High }

public sealed record CompareOptions(int IntervalSeconds = 5, int TimeoutSeconds = 3, int WindowSeconds = 180, int MaxAttempts = 60, int StopAfterConsecutiveFailures = 3)
{
    /// <summary>Mantém os testes dentro de limites conservadores, mesmo se o arquivo for editado à mão.</summary>
    public CompareOptions Clamp() => new(
        Math.Clamp(IntervalSeconds, 2, 60), Math.Clamp(TimeoutSeconds, 1, 10), Math.Clamp(WindowSeconds, 30, 300),
        Math.Clamp(MaxAttempts, 5, 60), Math.Clamp(StopAfterConsecutiveFailures, 2, 10));
}

public sealed record RegionHint(string Label, double Latitude, double Longitude);

public sealed record AppSettings
{
    public int SchemaVersion { get; init; } = AppInfo.SchemaVersion;
    public GameLaunchTarget? Launcher { get; init; }
    public GameProcessIdentity GameProcess { get; init; } = new();
    public GameTarget Target { get; init; } = GameTarget.Default;
    public string SelectedProfileId { get; init; } = ConnectionProfile.CurrentId;

    public bool ShowCmd { get; init; } = true;
    public bool KeepCmdOpen { get; init; }
    public bool AutoExportReport { get; init; } = true;
    public bool IncludeAddressesInReport { get; init; }
    public string? ReportFolder { get; init; }

    /// <summary>Consentimento explícito para abrir conexões TCP de teste e executar tracert contra o destino.</summary>
    public bool ActiveProbesAllowed { get; init; }
    public DateTimeOffset? ActiveProbesAllowedAtUtc { get; init; }

    public int GameWaitTimeoutSeconds { get; init; } = 300;
    public CompareOptions Compare { get; init; } = new();
    public ComparisonThresholds Thresholds { get; init; } = new();
    public GamePriority Priority { get; init; } = GamePriority.Normal;

    public RegionHint? OriginRegion { get; init; }
    public string? GeoDatabasePath { get; init; }
    public int RetentionDays { get; init; } = 30;
    public int RetentionSessions { get; init; } = 100;

    /// <summary>Corrige valores fora de faixa. Destinos e processos inválidos voltam ao padrão não verificado.</summary>
    public AppSettings Normalize() => this with
    {
        SchemaVersion = AppInfo.SchemaVersion,
        GameProcess = GameProcess is not null && GameProcessIdentity.IsValidName(GameProcess.Name) ? GameProcess : new(),
        Target = Target is not null && IpTools.TryParseTarget(Target.Ip, Target.Port, out _) ? Target : GameTarget.Default,
        Launcher = Launcher is not null && GameLaunchTarget.TryCreate(Launcher.Location, Launcher.ConfirmedAtUtc, out var t, out _) ? t : null,
        SelectedProfileId = string.IsNullOrWhiteSpace(SelectedProfileId) ? ConnectionProfile.CurrentId : SelectedProfileId,
        GameWaitTimeoutSeconds = Math.Clamp(GameWaitTimeoutSeconds, 30, 1800),
        Compare = (Compare ?? new()).Clamp(),
        Thresholds = Thresholds ?? new(),
        RetentionDays = Math.Clamp(RetentionDays, 1, 3650),
        RetentionSessions = Math.Clamp(RetentionSessions, 5, 5000)
    };
}

public enum ProfileKind { Current, WireGuardManual, OtherNetwork, ExternalService }

/// <summary>Rótulo de uma conexão que o usuário controla. Nunca contém chaves, endpoint ou conteúdo de .conf.</summary>
public sealed record ConnectionProfile(string Id, string Label, ProfileKind Kind, string? TunnelName = null)
{
    public const string CurrentId = "current";
    public static readonly ConnectionProfile Current = new(CurrentId, "Conexão atual", ProfileKind.Current);

    // Regra do próprio WireGuard para Windows para nomes de túnel.
    static readonly Regex Tunnel = new(@"^[a-zA-Z0-9_=+.\-]{1,32}$", RegexOptions.CultureInvariant);
    public static bool IsValidTunnelName(string? n) => n is not null && Tunnel.IsMatch(n);

    /// <summary>Se a sonda do RQ pode, em princípio, usar o mesmo caminho do jogo neste tipo de conexão.</summary>
    [JsonIgnore] public bool ProbeSharesRoute => Kind != ProfileKind.ExternalService;

    [JsonIgnore] public string KindLabel => Kind switch
    {
        ProfileKind.Current => "Rede em uso agora",
        ProfileKind.WireGuardManual => "WireGuard, ativado por você",
        ProfileKind.OtherNetwork => "Segundo acesso ou hotspot",
        _ => "Serviço externo"
    };
}
