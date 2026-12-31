using System.Net;
using RQ.Core;

namespace RQ.Core.Tests;

public class NetworkTests
{
    const string Portuguese = """

        Rastreando a rota para 37.9.53.144 com no máximo 30 saltos

          1    <1 ms    <1 ms    <1 ms  192.168.0.1
          2     *        *        *     Esgotado o tempo limite do pedido.
          3     9 ms     *       11 ms  100.64.0.1
          4   198 ms   197 ms   199 ms  37.9.53.144

        Rastreamento concluído.
        """;
    const string English = """
        Tracing route to example.net [2001:db8::1]
        over a maximum of 30 hops:

          1     1 ms     1 ms     1 ms  fe80::1
          2    12 ms    11 ms    12 ms  router.example.net [2001:db8:1::5]
          3     *        *        *     Request timed out.
          4  2001:db8:1::5  reports: Destination net unreachable.

        Trace complete.
        """;

    [Fact] // D12
    public void Parses_portuguese_tracert()
    {
        var h = TraceParser.Parse(Portuguese);
        Assert.Equal([1, 2, 3, 4], h.Select(x => x.Number));
        Assert.Equal((AddressScope.Private, 1d), (h[0].Scope, h[0].BestRtt));
        Assert.Equal((HopStatus.NoResponse, (string?)null, (double?)null), (h[1].Status, h[1].Ip, h[1].BestRtt));
        Assert.Equal((AddressScope.CarrierNat, 9d), (h[2].Scope, h[2].BestRtt));
        Assert.Equal("37.9.53.144", h[3].Ip);
    }

    [Fact] // D12
    public void Parses_english_ipv6_and_unreachable()
    {
        var h = TraceParser.Parse(English);
        Assert.Equal(4, h.Count);
        Assert.Equal(("2001:db8:1::5", 11d), (h[1].Ip, h[1].BestRtt));
        Assert.Equal(HopStatus.Unreachable, h[3].Status);
        Assert.Empty(TraceParser.Parse("texto qualquer\n")); Assert.Empty(TraceParser.Parse(""));
    }

    static TcpConnectionRow Row(int pid, string remote, TcpState s = TcpState.Established) => new(pid, IPEndPoint.Parse("192.168.0.10:50000"), IPEndPoint.Parse(remote), s);

    [Fact] // D02
    public void Ranks_candidates_without_assuming_the_first()
    {
        var list = EndpointSelector.Rank([
            Row(1, "203.0.113.5:443"), Row(1, "198.51.100.7:9000"), Row(2, "[2001:db8::9]:4254"), Row(1, "127.0.0.1:4254"),
            Row(1, "203.0.113.9:4254", TcpState.Listen), Row(99, "203.0.113.8:4254"), Row(1, "198.51.100.7:9000")], new HashSet<int> { 1, 2 }, null);
        Assert.Equal(["[2001:db8::9]:4254", "198.51.100.7:9000", "203.0.113.5:443"], list.Select(c => c.Text));
        Assert.Contains("pista", list[0].Reason);
        var known = EndpointSelector.Rank([Row(1, "203.0.113.5:443"), Row(1, "198.51.100.7:4254")], new HashSet<int> { 1 }, new("203.0.113.5", 443, TargetSource.Observed, true, null));
        Assert.Equal(443, known[0].Port);
    }

    [Theory]
    [InlineData("Wireless80211", "Wi-Fi", "Intel Wi-Fi 6", InterfaceClass.Physical)]
    [InlineData("Ethernet", "Ethernet", "Realtek PCIe GbE", InterfaceClass.Physical)]
    [InlineData("53", "casa", "WireGuard Tunnel", InterfaceClass.Vpn)]
    [InlineData("Ppp", "Trabalho", "Trabalho", InterfaceClass.Vpn)]
    [InlineData("Ethernet", "Ethernet 3", "TAP-Windows Adapter V9", InterfaceClass.Vpn)]
    [InlineData("Ethernet", "vEthernet (WSL)", "Hyper-V Virtual Ethernet Adapter", InterfaceClass.VirtualOther)]
    [InlineData("Tunnel", "Teredo", "Microsoft Teredo Tunneling Adapter", InterfaceClass.VirtualOther)]
    [InlineData("Loopback", "Loopback", "Software Loopback", InterfaceClass.Loopback)]
    public void Classifies_interfaces(string type, string name, string desc, InterfaceClass expected) => Assert.Equal(expected, InterfaceClassifier.Classify(type, name, desc));

    [Fact] // D03
    public void Never_calls_a_vpn_connection_direct()
    {
        Assert.Equal("Conexão atual (direta)", Net.Direct.ConnectionLabel);
        Assert.Equal("Conexão atual (VPN detectada)", Net.Vpn.ConnectionLabel);
        Assert.DoesNotContain("direta", Net.Snap(Net.Adapter("Ethernet"), Net.Adapter("wg", InterfaceClass.Vpn)).ConnectionLabel);
        Assert.DoesNotContain("direta", Net.Snap(null).ConnectionLabel);
    }

    [Theory]
    [InlineData("37.9.53.144", 4254, true)] [InlineData("2001:db8::1", 4254, true)] [InlineData("127.0.0.1", 80, true)]
    [InlineData("10.1", 80, false)] [InlineData("0.0.0.0", 80, false)] [InlineData("255.255.255.255", 80, false)]
    [InlineData("224.0.0.1", 80, false)] [InlineData("ff02::1", 80, false)] [InlineData("1.2.3.4", 0, false)]
    [InlineData("1.2.3.4", 70000, false)] [InlineData("exemplo.com", 80, false)] [InlineData("", 80, false)]
    public void Validates_targets(string ip, int port, bool ok) => Assert.Equal(ok, IpTools.TryParseTarget(ip, port, out _));

    [Theory]
    [InlineData("172.16.0.1", AddressScope.Private)] [InlineData("172.32.0.1", AddressScope.Public)] [InlineData("100.64.1.1", AddressScope.CarrierNat)]
    [InlineData("169.254.1.1", AddressScope.LinkLocal)] [InlineData("fe80::1", AddressScope.LinkLocal)] [InlineData("fd00::1", AddressScope.Private)] [InlineData("::1", AddressScope.Loopback)]
    public void Classifies_scopes(string ip, AddressScope s) => Assert.Equal(s, IpTools.Scope(IPAddress.Parse(ip)));

    static WireGuardTunnel Tunnel(string status, bool up = true) => new("wg-casa", status, up, false);

    [Fact] // W01, W06
    public void Running_service_alone_is_not_verified()
    {
        Assert.Equal(WireGuardState.NotInstalled, WireGuardStateResolver.Resolve(false, false, null, null));
        Assert.Equal(WireGuardState.UntrustedBinary, WireGuardStateResolver.Resolve(true, false, Tunnel("Running"), Net.Vpn));
        Assert.Equal(WireGuardState.InstalledNoActiveTunnel, WireGuardStateResolver.Resolve(true, true, null, Net.Direct));
        Assert.Equal(WireGuardState.Inactive, WireGuardStateResolver.Resolve(true, true, Tunnel("Stopped"), Net.Direct));
        Assert.Equal(WireGuardState.Activating, WireGuardStateResolver.Resolve(true, true, Tunnel("StartPending"), Net.Direct));
        Assert.Equal(WireGuardState.Failed, WireGuardStateResolver.Resolve(true, true, Tunnel("Running", false), Net.Direct));
        Assert.Equal(WireGuardState.ActiveNoRoute, WireGuardStateResolver.Resolve(true, true, Tunnel("Running"), Net.Direct));
        Assert.Equal(WireGuardState.Verified, WireGuardStateResolver.Resolve(true, true, Tunnel("Running"), Net.Vpn));
    }

    [Fact] // D16
    public void Map_never_invents_locations()
    {
        var route = new RouteObservation("tracert", "37.9.53.144", default, default, TraceParser.Parse(Portuguese), true, true, null, "");
        var empty = MapResolver.Build(null, GameTarget.Default, null, null, null, GeoDatabase.Empty);
        Assert.Empty(empty.Points); Assert.Empty(empty.Selected); Assert.Equal("Nenhum percurso medido", empty.Caption);
        Assert.Equal(TopologyState.Unverified, empty.Topology[3].State);
        var noGeo = MapResolver.Build(Net.Direct, GameTarget.Default, route, null, null, GeoDatabase.Empty);
        Assert.Empty(noGeo.Points); Assert.Contains("sem localização", noGeo.Caption);

        var db = GeoDatabase.Parse("rede;rótulo;latitude;longitude;fonte;data;confiança\n37.9.53.0/24;Cidade X;50.1;8.7;Base local;2026-12;baixa\n10.0.0.0/8;Inventado;1;1;x;x;x\nlixo\n1.1.1.1;Sem fonte;1;1;;;", out var errors);
        Assert.Equal(2, errors.Count);
        Assert.Null(db.Find("10.0.0.1")); // IP privado nunca ganha cidade
        var withGeo = MapResolver.Build(Net.Direct, GameTarget.Default, route, null, new("São Paulo", -23.5, -46.6), db);
        Assert.Equal(2, withGeo.Points.Count);
        var line = Assert.Single(withGeo.Selected);
        Assert.True(line.HasGap); // CGNAT e salto sem resposta no meio
        Assert.Contains("estimada", line.To.Tooltip); Assert.Contains("Base local", line.To.Tooltip);
        Assert.Empty(MapResolver.Build(Net.Direct, GameTarget.Default, null, null, new("São Paulo", -23.5, -46.6), db).Selected);
    }

    [Fact]
    public void Projection_matches_the_prototype_anchor()
    {
        var (x, y) = MapProjection.Project(-23.55, -46.63);
        Assert.Equal(341.64, x, 1); Assert.Equal(429.77, y, 1);
    }
}
