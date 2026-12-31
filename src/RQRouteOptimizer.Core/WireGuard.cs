using System.Net;
using System.Text.RegularExpressions;

namespace RQ.Core;

public enum WireGuardState { NotInstalled, UntrustedBinary, InstalledNoActiveTunnel, Inactive, Activating, ActiveNoRoute, Verified, Failed }

public sealed record WireGuardTunnel(string Name, string ServiceStatus, bool InterfaceUp, bool OwnedByRq);

public sealed record WireGuardStatus(WireGuardState State, string? ClientPath, string? ClientVersion, IReadOnlyList<WireGuardTunnel> Tunnels, string Message);

public static class WireGuardStateResolver
{
    /// <summary>Um serviço em execução não prova conectividade. "Verified" exige que a rota do destino use a interface do túnel.</summary>
    public static WireGuardState Resolve(bool installed, bool trusted, WireGuardTunnel? tunnel, NetworkSnapshot? snapshot)
    {
        if (!installed) return WireGuardState.NotInstalled;
        if (!trusted) return WireGuardState.UntrustedBinary;
        if (tunnel is null) return WireGuardState.InstalledNoActiveTunnel;
        return tunnel.ServiceStatus switch
        {
            "StartPending" or "ContinuePending" => WireGuardState.Activating,
            "Running" => !tunnel.InterfaceUp ? WireGuardState.Failed
                : snapshot?.Effective is { } e && e.Name.Equals(tunnel.Name, StringComparison.OrdinalIgnoreCase) ? WireGuardState.Verified
                : WireGuardState.ActiveNoRoute,
            _ => WireGuardState.Inactive
        };
    }

    public static string Describe(WireGuardState s) => s switch
    {
        WireGuardState.NotInstalled => "WireGuard não encontrado. O modo atual funciona sem ele.",
        WireGuardState.UntrustedBinary => "Há um wireguard.exe sem assinatura válida. Ele não será usado.",
        WireGuardState.InstalledNoActiveTunnel => "WireGuard instalado, sem túnel ativo.",
        WireGuardState.Inactive => "Túnel presente, mas parado.",
        WireGuardState.Activating => "Túnel em ativação.",
        WireGuardState.ActiveNoRoute => "Túnel ativo, mas a rota do destino não passa por ele.",
        WireGuardState.Verified => "Túnel ativo e usado na rota do destino.",
        _ => "O serviço do túnel está ativo, mas a interface não respondeu."
    };
}

public enum ConfigSuitability { Selective, ManualOnly, Rejected }

/// <summary>Resultado da análise de um .conf. Guarda só fatos estruturais: nenhuma chave, endereço ou endpoint.</summary>
public sealed record ConfigAnalysis(ConfigSuitability Suitability, IReadOnlyList<string> Reasons, bool HasDns, bool IsFullTunnel, int PeerCount);

/// <summary>
/// Análise estrita e somente em memória. Não copia, não importa e não executa nada do arquivo.
/// As mensagens nunca repetem valores do arquivo.
/// </summary>
public static class WireGuardConfigValidator
{
    public const int MaxLength = 64 * 1024;
    static readonly string[] InterfaceKeys = ["privatekey", "address", "listenport", "mtu", "dns", "table"];
    static readonly string[] PeerKeys = ["publickey", "presharedkey", "allowedips", "endpoint", "persistentkeepalive"];
    static readonly string[] Scripts = ["preup", "postup", "predown", "postdown"];

    public static ConfigAnalysis Analyze(string text)
    {
        var errors = new List<string>();
        ConfigAnalysis Reject(string why) { errors.Add(why); return new(ConfigSuitability.Rejected, errors, false, false, 0); }

        if (text.Length > MaxLength) return Reject("Arquivo grande demais para um perfil WireGuard.");
        if (text.Contains('\0')) return Reject("O arquivo não é texto simples.");

        Dictionary<string, List<string>>? section = null;
        var inPeer = false;
        var iface = new Dictionary<string, List<string>>();
        var peers = new List<Dictionary<string, List<string>>>();
        var interfaces = 0;
        var lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Split('#')[0].Trim().TrimStart('\uFEFF');
            if (line.Length == 0) continue;
            if (line.StartsWith('['))
            {
                switch (line.ToLowerInvariant())
                {
                    case "[interface]": interfaces++; section = iface; inPeer = false; break;
                    case "[peer]": section = []; peers.Add(section); inPeer = true; break;
                    default: return Reject($"Seção não suportada na linha {lineNo}.");
                }
                continue;
            }
            var eq = line.IndexOf('=');
            if (eq <= 0 || section is null) return Reject($"Linha {lineNo} fora do formato esperado.");
            var key = line[..eq].Trim().ToLowerInvariant();
            var value = line[(eq + 1)..].Trim();
            if (Scripts.Contains(key)) return Reject("O perfil contém scripts (PreUp/PostUp/PreDown/PostDown). O RQ não aceita scripts.");
            if (!(inPeer ? PeerKeys : InterfaceKeys).Contains(key)) return Reject($"Campo não suportado na linha {lineNo}.");
            if (value.Length == 0) return Reject($"Campo vazio na linha {lineNo}.");
            if (!section.TryGetValue(key, out var list)) section[key] = list = [];
            if (list.Count > 0 && key is not ("address" or "dns" or "allowedips")) return Reject($"Campo repetido na linha {lineNo}.");
            list.AddRange(value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }

        if (interfaces != 1) return Reject("O perfil precisa ter exatamente uma seção [Interface].");
        if (peers.Count == 0) return Reject("O perfil não tem seção [Peer].");
        if (peers.Count > 1) return Reject("Perfis com mais de um peer não são suportados.");
        var peer = peers[0];
        if (!IsKey(One(iface, "privatekey"))) return Reject("A chave da interface não está no formato esperado.");
        if (!IsKey(One(peer, "publickey"))) return Reject("A chave pública do peer não está no formato esperado.");
        if (peer.ContainsKey("presharedkey") && !IsKey(One(peer, "presharedkey"))) return Reject("A chave compartilhada não está no formato esperado.");
        if (!iface.TryGetValue("address", out var addresses) || !addresses.All(IsCidrOrIp)) return Reject("Endereço da interface ausente ou inválido.");
        if (!peer.TryGetValue("allowedips", out var allowed) || !allowed.All(IsCidrOrIp)) return Reject("AllowedIPs ausente ou inválido.");
        if (!IsEndpoint(One(peer, "endpoint"))) return Reject("Endpoint ausente ou inválido.");
        if (iface.ContainsKey("listenport") && !InRange(One(iface, "listenport"), 0, 65535)) return Reject("ListenPort inválida.");
        if (iface.ContainsKey("mtu") && !InRange(One(iface, "mtu"), 576, 65535)) return Reject("MTU inválido.");
        if (peer.ContainsKey("persistentkeepalive") && One(peer, "persistentkeepalive") != "off" && !InRange(One(peer, "persistentkeepalive"), 0, 65535)) return Reject("PersistentKeepalive inválido.");

        var full = allowed.Any(a => a.EndsWith("/0", StringComparison.Ordinal)) || HalfDefault(allowed);
        var dns = iface.ContainsKey("dns");
        var notes = new List<string>();
        if (full) notes.Add("O perfil envia todo o tráfego do PC pelo túnel. Ative-o só pelo cliente oficial.");
        if (dns) notes.Add("O perfil troca o DNS do Windows enquanto estiver ativo.");
        if (iface.ContainsKey("table")) notes.Add("O perfil altera a criação automática de rotas.");
        if (notes.Count > 0) return new(ConfigSuitability.ManualOnly, notes, dns, full, 1);
        return new(ConfigSuitability.Selective, ["Estrutura simples, sem DNS e sem túnel completo. Mesmo assim, a ativação é feita por você no cliente oficial."], false, false, 1);
    }

    static string? One(Dictionary<string, List<string>> d, string k) => d.TryGetValue(k, out var v) && v.Count == 1 ? v[0] : null;
    static bool IsKey(string? v)
    {
        if (v is not { Length: 44 }) return false;
        Span<byte> b = stackalloc byte[33];
        return Convert.TryFromBase64String(v, b, out var n) && n == 32;
    }
    static bool IsCidrOrIp(string v)
    {
        var p = v.Split('/');
        if (p.Length > 2 || !IPAddress.TryParse(p[0], out var ip)) return false;
        var max = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        return p.Length == 1 || (int.TryParse(p[1], out var n) && n >= 0 && n <= max);
    }
    static bool HalfDefault(List<string> a) => (a.Contains("0.0.0.0/1") && a.Contains("128.0.0.0/1")) || (a.Contains("::/1") && a.Contains("8000::/1"));
    static bool InRange(string? v, int min, int max) => int.TryParse(v, out var n) && n >= min && n <= max;
    static bool IsEndpoint(string? v)
    {
        if (v is null) return false;
        var i = v.LastIndexOf(':');
        if (i <= 0 || !InRange(v[(i + 1)..], 1, 65535)) return false;
        var host = v[..i];
        if (host.StartsWith('[')) return host.EndsWith(']') && IPAddress.TryParse(host[1..^1], out _);
        return Regex.IsMatch(host, @"^[A-Za-z0-9]([A-Za-z0-9.\-]{0,251}[A-Za-z0-9])?$");
    }
}
