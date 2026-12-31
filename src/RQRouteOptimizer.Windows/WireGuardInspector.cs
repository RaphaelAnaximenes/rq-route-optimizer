using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using RQ.Core;

namespace RQ.Windows;

/// <summary>
/// Detecta o WireGuard oficial só por leitura. Não chama "wg show", não abre a pasta de configurações,
/// não instala, não inicia e não para túneis.
/// </summary>
public sealed class WireGuardInspector : IWireGuardInspector
{
    public const string ServicePrefix = "WireGuardTunnel$";
    public const string OwnedPrefix = "RQ-";
    readonly string clientPath;
    readonly Func<string, bool> trust;
    readonly Func<IReadOnlyList<(string Name, string Status)>> services;

    public WireGuardInspector() : this(DefaultClientPath, IsOfficial, ReadServices) { }
    internal WireGuardInspector(string clientPath, Func<string, bool> trust, Func<IReadOnlyList<(string, string)>> services)
    { this.clientPath = clientPath; this.trust = trust; this.services = services; }

    static string DefaultClientPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WireGuard", "wireguard.exe");

    public WireGuardStatus Inspect(NetworkSnapshot? snapshot, string? tunnelName = null)
    {
        var installed = File.Exists(clientPath);
        var trusted = installed && trust(clientPath);
        IReadOnlyList<(string Name, string Status)> found;
        try { found = services(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        { return new(WireGuardState.Failed, installed ? clientPath : null, null, [], "O Windows não permitiu ler os serviços do WireGuard. O modo atual continua disponível."); }
        var tunnels = found.Select(s =>
        {
            var name = s.Name[ServicePrefix.Length..];
            var up = snapshot?.Adapters.Any(a => a.IsUp && a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? false;
            return new WireGuardTunnel(name, s.Status, up, name.StartsWith(OwnedPrefix, StringComparison.Ordinal));
        }).ToList();

        var tunnel = tunnelName is not null
            ? tunnels.FirstOrDefault(t => t.Name.Equals(tunnelName, StringComparison.OrdinalIgnoreCase))
            : tunnels.OrderByDescending(t => t.ServiceStatus == "Running").FirstOrDefault();
        var state = WireGuardStateResolver.Resolve(installed, trusted, tunnel, snapshot);
        var message = tunnelName is not null && state == WireGuardState.InstalledNoActiveTunnel
            ? $"O túnel \"{tunnelName}\" não está ativo no WireGuard."
            : WireGuardStateResolver.Describe(state);
        return new(state, installed ? clientPath : null, trusted ? FileVersionInfo.GetVersionInfo(clientPath).ProductVersion : null, tunnels, message);
    }

    static List<(string, string)> ReadServices()
    {
        var result = new List<(string, string)>();
        foreach (var s in ServiceController.GetServices())
            using (s)
                if (s.ServiceName.StartsWith(ServicePrefix, StringComparison.Ordinal))
                {
                    try { result.Add((s.ServiceName, s.Status.ToString())); }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception) { result.Add((s.ServiceName, "Unknown")); }
                }
        return result;
    }

    static readonly Lock CacheGate = new();
    static (string Path, DateTime Written, bool Ok)? cache;

    static bool IsOfficial(string path)
    {
        var written = File.GetLastWriteTimeUtc(path);
        lock (CacheGate) if (cache is { } c && c.Path == path && c.Written == written) return c.Ok;
        var ok = Native.HasValidSignature(path) && Signer(path).Contains("WireGuard", StringComparison.OrdinalIgnoreCase);
        lock (CacheGate) cache = (path, written, ok);
        return ok;
    }

    internal static string Signer(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057 // Não há substituto no .NET para ler o certificado de um PE assinado; a confiança é decidida por WinVerifyTrust.
            using var c = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return c.Subject;
        }
        catch (System.Security.Cryptography.CryptographicException) { return ""; }
    }
}
