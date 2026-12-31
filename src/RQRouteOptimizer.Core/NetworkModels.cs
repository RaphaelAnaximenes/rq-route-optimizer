using System.Net;
using System.Net.Sockets;

namespace RQ.Core;

public enum InterfaceClass { Physical, Vpn, VirtualOther, Loopback, Unknown }

/// <summary>Interface como o Windows a descreve. LinkSpeed é a velocidade do enlace, não da internet.</summary>
public sealed record AdapterInfo(
    string Id, string Name, string Description, string Type, InterfaceClass Class, bool IsUp,
    long? LinkSpeedBps, int? IPv4Index, int? IPv6Index,
    IReadOnlyList<string> Addresses, IReadOnlyList<string> Gateways, IReadOnlyList<string> Dns);

/// <summary>Rota escolhida pelo Windows para um destino (GetBestRoute2). Não envia tráfego.</summary>
public sealed record RouteInfo(string Destination, uint InterfaceIndex, string Prefix, string NextHop, string SourceAddress, uint Metric)
{
    public bool IsDefaultRoute => Prefix.EndsWith("/0", StringComparison.Ordinal);
}

public sealed record NetworkSnapshot(
    DateTimeOffset AtUtc, IReadOnlyList<AdapterInfo> Adapters, RouteInfo? Route, AdapterInfo? Effective, string? RouteError)
{
    public IEnumerable<AdapterInfo> ActiveVpns => Adapters.Where(a => a.IsUp && a.Class == InterfaceClass.Vpn);
    public bool EffectiveIsVpn => Effective?.Class == InterfaceClass.Vpn;

    /// <summary>Identifica o caminho local usado. Muda quando a interface, o próximo salto ou o IP de origem mudam.</summary>
    public string? Fingerprint => Route is null ? null : $"{Effective?.Id ?? Route.InterfaceIndex.ToString()}|{Route.NextHop}|{Route.SourceAddress}|{Route.Prefix}";

    /// <summary>"Direta" só quando nenhuma VPN está ativa e a interface efetiva é física.</summary>
    public string ConnectionLabel =>
        Effective is null ? "Conexão atual (interface não identificada)"
        : EffectiveIsVpn ? "Conexão atual (VPN detectada)"
        : ActiveVpns.Any() ? "Conexão atual (VPN ativa fora desta rota)"
        : Effective.Class == InterfaceClass.Physical ? "Conexão atual (direta)"
        : "Conexão atual (interface virtual)";
}

public static class InterfaceClassifier
{
    static readonly string[] VpnWords =
        ["wireguard", "wintun", "vpn", "tap-windows", "tap adapter", "tun adapter", "openvpn", "cloudflare warp", "exitlag", "tailscale", "zerotier", "nordlynx", "mullvad"];
    static readonly string[] VirtualWords =
        ["hyper-v", "virtual", "vmware", "virtualbox", "npcap", "loopback adapter", "bluetooth"];

    public static InterfaceClass Classify(string type, string name, string description)
    {
        var text = $"{name} {description}".ToLowerInvariant();
        if (type.Equals("Loopback", StringComparison.OrdinalIgnoreCase)) return InterfaceClass.Loopback;
        if (type.Equals("Ppp", StringComparison.OrdinalIgnoreCase) || VpnWords.Any(text.Contains)) return InterfaceClass.Vpn;
        // Túneis de transição do Windows (Teredo, ISATAP, 6to4) não são VPN.
        if (type.Equals("Tunnel", StringComparison.OrdinalIgnoreCase)) return InterfaceClass.VirtualOther;
        if (VirtualWords.Any(text.Contains)) return InterfaceClass.VirtualOther;
        return type is "Ethernet" or "GigabitEthernet" or "FastEthernetT" or "Wireless80211" or "Wwanpp" or "Wwanpp2" or "Wman"
            ? InterfaceClass.Physical : InterfaceClass.Unknown;
    }
}

public enum AddressScope { Loopback, LinkLocal, Private, CarrierNat, Public, Unknown }

public static class IpTools
{
    public static AddressScope Scope(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return AddressScope.Loopback;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) return AddressScope.Unknown;
            if (b[0] == 169 && b[1] == 254) return AddressScope.LinkLocal;
            if (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168)) return AddressScope.Private;
            if (b[0] == 100 && b[1] is >= 64 and <= 127) return AddressScope.CarrierNat;
            return AddressScope.Public;
        }
        if (ip.Equals(IPAddress.IPv6Any)) return AddressScope.Unknown;
        if (ip.IsIPv6LinkLocal) return AddressScope.LinkLocal;
        if (ip.IsIPv6UniqueLocal) return AddressScope.Private;
        return AddressScope.Public;
    }

    public static string ScopeLabel(AddressScope s) => s switch
    {
        AddressScope.Loopback => "este PC",
        AddressScope.LinkLocal => "link local",
        AddressScope.Private => "rede privada",
        AddressScope.CarrierNat => "CGNAT da operadora",
        AddressScope.Public => "internet",
        _ => "desconhecido"
    };

    /// <summary>Oculta a parte que identifica o host: 203.0.x.x ou 2001:db8:…</summary>
    public static string Mask(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "—";
        if (!IPAddress.TryParse(text.Split('%')[0], out var ip)) return "[oculto]";
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return $"{b[0]}.{b[1]}.x.x";
        }
        var v6 = ip.GetAddressBytes();
        return $"{v6[0]:x2}{v6[1]:x2}:{v6[2]:x2}{v6[3]:x2}:…";
    }

    public static bool TryParseTarget(string? ip, int port, out IPEndPoint endpoint)
    {
        endpoint = new IPEndPoint(IPAddress.None, 0);
        if (port is < 1 or > 65535 || string.IsNullOrWhiteSpace(ip)) return false;
        // "1" ou "10.1" são aceitos por IPAddress.TryParse, mas quase sempre são erro de digitação.
        if (!ip.Contains(':') && ip.Trim().Split('.').Length != 4) return false;
        if (!IPAddress.TryParse(ip.Trim(), out var parsed)) return false;
        if (Scope(parsed) is AddressScope.Unknown || parsed.IsIPv6Multicast || parsed.Equals(IPAddress.Broadcast)) return false;
        if (parsed.AddressFamily == AddressFamily.InterNetwork && parsed.GetAddressBytes()[0] is >= 224 and <= 239) return false;
        endpoint = new IPEndPoint(parsed, port);
        return true;
    }
}

public enum TcpState { Closed = 1, Listen, SynSent, SynReceived, Established, FinWait1, FinWait2, CloseWait, Closing, LastAck, TimeWait, DeleteTcb, Unknown = 0 }

public sealed record TcpConnectionRow(int ProcessId, IPEndPoint Local, IPEndPoint Remote, TcpState State);

/// <summary>Conexão observada do processo do jogo. É um candidato; só vira destino com confirmação do usuário.</summary>
public sealed record EndpointCandidate(string Ip, int Port, int ProcessId, string Reason, int Score)
{
    public string Text => Ip.Contains(':') ? $"[{Ip}]:{Port}" : $"{Ip}:{Port}";
}

public static class EndpointSelector
{
    /// <summary>Lista candidatos em ordem de plausibilidade. A porta 4254 é uma pista, não prova.</summary>
    public static IReadOnlyList<EndpointCandidate> Rank(IEnumerable<TcpConnectionRow> rows, IReadOnlySet<int> gamePids, GameTarget? known)
    {
        var result = new List<EndpointCandidate>();
        foreach (var r in rows)
        {
            if (!gamePids.Contains(r.ProcessId) || r.State != TcpState.Established) continue;
            if (r.Remote.Port == 0 || IPAddress.IsLoopback(r.Remote.Address)) continue;
            var address = r.Remote.Address.IsIPv4MappedToIPv6 ? r.Remote.Address.MapToIPv4() : r.Remote.Address;
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) continue;
            var ip = address.ToString();
            var (score, reason) =
                known is { Confirmed: true } && known.Ip == ip && known.Port == r.Remote.Port ? (100, "Igual ao destino já confirmado")
                : r.Remote.Port == AppInfo.DefaultTargetPort ? (60, "Porta 4254, padrão da v0.2 (pista, não prova)")
                : r.Remote.Port is 80 or 443 or 8080 ? (10, "Porta web: provável login, atualização ou CDN")
                : (40, "Conexão TCP estabelecida pelo jogo");
            result.Add(new EndpointCandidate(ip, r.Remote.Port, r.ProcessId, reason, score));
        }
        return result.DistinctBy(c => (c.Ip, c.Port)).OrderByDescending(c => c.Score).ThenBy(c => c.Ip).ToList();
    }
}
