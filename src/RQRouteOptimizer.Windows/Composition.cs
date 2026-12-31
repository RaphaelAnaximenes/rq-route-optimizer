using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using RQ.Core;

namespace RQ.Windows;

/// <summary>Monta as implementações reais. A CLI e a interface usam a mesma composição.</summary>
public sealed class RqHost
{
    public AppPaths Paths { get; }
    public IClock Clock { get; } = new SystemClock();
    public SettingsStore Settings { get; }
    public SessionFileStore Sessions { get; }
    public RecoveryFileStore RecoveryStore { get; }
    public RecoveryManager Recovery { get; }
    public IGameLauncher Launcher { get; init; } = new WindowsGameLauncher();
    public IGameDiscovery Discovery { get; init; } = new WindowsGameDiscovery();
    public INetworkSnapshotProvider Network { get; init; }
    public IConnectionInspector Connections { get; init; } = new WindowsConnectionInspector();
    public ILatencyProbe Probe { get; init; }
    public ITraceService Trace { get; init; }
    public IWireGuardInspector WireGuard { get; init; } = new WireGuardInspector();
    public LegacyJournalReader Legacy { get; init; } = new();

    public RqHost(AppPaths? paths = null)
    {
        Paths = paths ?? new();
        Settings = new(Paths); Sessions = new(Paths); RecoveryStore = new(Paths);
        Recovery = new(RecoveryStore, [new PriorityResourceHandler()], Clock);
        Network = new WindowsNetworkSnapshot(Clock); Probe = new TcpConnectProbe(Clock); Trace = new TracertService(Clock);
    }

    public SessionServices SessionServices => new(Launcher, Discovery, Network, Connections, Probe, WireGuard, Recovery, RecoveryStore, Sessions, Clock);
}

/// <summary>Diagnóstico somente leitura. Não abre conexões, não executa tracert e não altera nada.</summary>
public static class DiagnosticsCollector
{
    public static string Collect(RqHost host)
    {
        var s = host.Settings.Load(out var warning);
        var b = new StringBuilder();
        b.AppendLine($"{AppInfo.ProductName} {AppInfo.Version} — diagnóstico somente leitura");
        b.AppendLine($"Gerado em {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}").AppendLine();
        b.AppendLine($"Windows:        {WindowsName()} ({RuntimeInformation.OSArchitecture})");
        b.AppendLine($"Administrador:  {(host.Launcher.IsElevated ? "sim (feche e abra normalmente)" : "não")}");
        if (warning is not null) b.AppendLine("Aviso:          " + warning);
        b.AppendLine($"Launcher:       {host.Launcher.Validate(s.Launcher).Message}");
        b.AppendLine($"Destino:        {s.Target.StatusLabel}");

        var snap = host.Network.Capture(System.Net.IPAddress.Parse(s.Target.Ip));
        b.AppendLine().AppendLine("REDE").AppendLine($"  {snap.ConnectionLabel}");
        if (snap.Route is { } r) b.AppendLine($"  Rota até o destino: {r.Prefix} por {snap.Effective?.Name ?? "?"}, próximo salto {r.NextHop}, origem {r.SourceAddress}");
        else b.AppendLine("  Sem rota até o destino. " + snap.RouteError);
        foreach (var a in snap.Adapters.Where(a => a.IsUp && a.Class != InterfaceClass.Loopback))
            b.AppendLine($"  [{ClassLabel(a.Class)}] {a.Name} — {a.Description}; enlace {(a.LinkSpeedBps is { } v ? $"{v / 1_000_000} Mb/s" : "não disponível")}; IP {string.Join(", ", a.Addresses)}; gateway {(a.Gateways.Count > 0 ? string.Join(", ", a.Gateways) : "nenhum")}; DNS {(a.Dns.Count > 0 ? string.Join(", ", a.Dns) : "nenhum")}");

        var wg = host.WireGuard.Inspect(snap);
        b.AppendLine().AppendLine("WIREGUARD").AppendLine($"  {wg.Message}{(wg.ClientVersion is null ? "" : $" Versão {wg.ClientVersion}.")}");
        foreach (var t in wg.Tunnels) b.AppendLine($"  Túnel {t.Name}: serviço {t.ServiceStatus}, interface {(t.InterfaceUp ? "ativa" : "inativa")}, {(t.OwnedByRq ? "prefixo RQ" : "externo")}");

        var games = host.Discovery.FindGameProcesses(s.GameProcess);
        b.AppendLine().AppendLine("JOGO").AppendLine(games.Count == 0 ? $"  {s.GameProcess.Name} não está em execução." : $"  {games.Count} processo(s) {s.GameProcess.Name}.");
        foreach (var g in games) b.AppendLine($"  PID {g.ProcessId}: {g.Path ?? "caminho protegido"} ({(g.PathVerified ? "caminho conferido" : "caminho não conferido")})");
        if (games.Count > 0)
            foreach (var c in EndpointSelector.Rank(host.Connections.GetConnections(), games.Select(g => g.ProcessId).ToHashSet(), s.Target))
                b.AppendLine($"  TCP {c.Text} — {c.Reason}");

        var pending = host.RecoveryStore.LoadPending(out var bad);
        b.AppendLine().AppendLine("RESTAURAÇÃO").AppendLine($"  Pendências desta versão: {pending.Count}. Registros ilegíveis: {bad.Count}.").AppendLine("  " + host.Legacy.Read().Message);
        return Sanitizer.Clean(b.ToString());
    }

    static string ClassLabel(InterfaceClass c) => c switch { InterfaceClass.Physical => "física", InterfaceClass.Vpn => "VPN", InterfaceClass.VirtualOther => "virtual", _ => "outra" };

    public static string WindowsName()
    {
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var build = Environment.OSVersion.Version.Build;
        // O Registro ainda diz "Windows 10" no Windows 11.
        var name = (k?.GetValue("ProductName") as string ?? "Windows").Replace("Windows 10", build >= 22000 ? "Windows 11" : "Windows 10");
        return $"{name} {k?.GetValue("DisplayVersion")} build {build}";
    }
}
