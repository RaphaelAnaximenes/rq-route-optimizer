using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using RQ.Core;
using RQ.Windows;

namespace RQ.Windows.Tests;

public class ReadOnlyTests
{
    static readonly IClock Clock = new SystemClock();

    [Fact]
    public void Tcp_table_finds_our_own_loopback_connection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork); client.Connect((IPEndPoint)listener.LocalEndpoint);
        var rows = new WindowsConnectionInspector().GetConnections();
        var mine = rows.Single(r => r.ProcessId == Environment.ProcessId && r.Local.Equals(client.Client.LocalEndPoint));
        Assert.Equal(TcpState.Established, mine.State); Assert.Equal(listener.LocalEndpoint, mine.Remote);
        Assert.DoesNotContain(EndpointSelector.Rank(rows, new HashSet<int> { Environment.ProcessId }, null), c => c.Ip == "127.0.0.1");
    }

    [Fact]
    public void Tcp_table_finds_ipv6_loopback()
    {
        if (!Socket.OSSupportsIPv6) return;
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0); listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetworkV6); client.Connect((IPEndPoint)listener.LocalEndpoint);
        Assert.Contains(new WindowsConnectionInspector().GetConnections(), r => r.ProcessId == Environment.ProcessId && r.Local.Equals(client.Client.LocalEndPoint) && r.Remote.Port == ((IPEndPoint)listener.LocalEndpoint).Port);
    }

    [Fact]
    public void Best_route_matches_what_the_socket_would_choose()
    {
        var target = IPAddress.Parse("192.0.2.1"); // faixa de documentação; GetBestRoute2 não envia pacotes
        var snap = new WindowsNetworkSnapshot(Clock).Capture(target);
        if (snap.Route is null) return; // PC sem internet
        using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); udp.Connect(target, 9);
        Assert.Equal(((IPEndPoint)udp.LocalEndPoint!).Address.ToString(), snap.Route.SourceAddress);
        Assert.NotNull(snap.Effective); Assert.Contains(snap.Route.SourceAddress, snap.Effective!.Addresses); Assert.NotNull(snap.Fingerprint);
        var loop = new WindowsNetworkSnapshot(Clock).Capture(IPAddress.Loopback); Assert.Equal(InterfaceClass.Loopback, loop.Effective!.Class);
    }

    [Fact] // D04
    public async Task Probe_measures_connects_and_separates_failures()
    {
        var probe = new TcpConnectProbe(Clock);
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var target = (IPEndPoint)listener.LocalEndpoint;
        var ok = await probe.ProbeAsync(target, TimeSpan.FromSeconds(3), default);
        Assert.True(ok.IsSuccess); Assert.InRange(ok.Ms!.Value, 0, 1000);
        using (var peer = await listener.AcceptTcpClientAsync()) Assert.Equal(0, peer.GetStream().Read(new byte[16])); // nenhum byte enviado
        listener.Stop();
        var refused = await probe.ProbeAsync(target, TimeSpan.FromSeconds(5), default);
        Assert.False(refused.IsSuccess); Assert.Null(refused.Ms); Assert.Equal(ProbeOutcome.Refused, refused.Outcome);
        using var c = new CancellationTokenSource(); c.Cancel();
        Assert.Equal(ProbeOutcome.Cancelled, (await probe.ProbeAsync(target, TimeSpan.FromSeconds(1), c.Token)).Outcome);
        Assert.Equal(ProbeOutcome.Timeout, (await probe.ProbeAsync(target, TimeSpan.FromMilliseconds(1), default)).Outcome);
    }

    [Fact] // D12, contra o próprio PC
    public async Task Real_tracert_to_loopback()
    {
        var r = await new TracertService(Clock).TraceAsync(IPAddress.Loopback, "f", default);
        Assert.True(r.Complete, r.Error); Assert.True(r.ReachedDestination); Assert.Equal("127.0.0.1", Assert.Single(r.Hops).Ip);
    }

    [Fact] // L01, L02: atalho do launcher B.A.S.E.
    public void Base_shortcut_is_read_and_needs_its_launcher_installed()
    {
        using var t = new TempFolder(); var url = t.File("royalquest.url");
        File.WriteAllText(url, "[{000214A0-0000-0000-C000-000000000046}]\r\nProp3=19,0\r\nURL=http://errado/\r\n[InternetShortcut]\r\nIDList=\r\nURL=B.A.S.E.://runApp?appId=rq\r\nIconIndex=0\r\n");
        Assert.True(InternetShortcut.TryRead(url, out var address, out _)); Assert.Equal("B.A.S.E.://runApp?appId=rq", address);
        Assert.True(GameLaunchTarget.TryCreate(address, default, out var target, out _));
        Assert.True(new WindowsGameLauncher(s => s == "B.A.S.E.").Validate(target).Ok);
        var missing = new WindowsGameLauncher(_ => false); Assert.Contains("B.A.S.E. não está instalado", missing.Validate(target).Message); Assert.Equal(LaunchStatus.Failed, missing.Launch(target!).Status);
        File.WriteAllText(url, "[InternetShortcut]\r\n"); Assert.False(InternetShortcut.TryRead(url, out _, out _));
        File.WriteAllText(url, new string('x', 70_000)); Assert.False(InternetShortcut.TryRead(url, out _, out _));
        Assert.False(InternetShortcut.TryRead(t.File("não existe.url"), out _, out var error)); Assert.Contains("não existe", error);
    }

    [Fact] // D13
    public async Task Tool_runner_reports_exit_code_stderr_timeout_cancel_and_start_failure()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe"); var ping = Path.Combine(Environment.SystemDirectory, "ping.exe");
        var bad = await ToolRunner.RunAsync(cmd, ["/d", "/c", "echo saida& echo problema>&2& exit 7"], TimeSpan.FromSeconds(20), default);
        Assert.Equal((ToolStatus.Exited, 7, false), (bad.Status, bad.ExitCode, bad.Success)); Assert.Contains("saida", bad.StdOut); Assert.Contains("problema", bad.StdErr);
        string[] slow = ["-n", "60", "127.0.0.1"];
        var w = Stopwatch.StartNew();
        Assert.Equal(ToolStatus.TimedOut, (await ToolRunner.RunAsync(ping, slow, TimeSpan.FromMilliseconds(700), default)).Status);
        using var c = new CancellationTokenSource(700);
        Assert.Equal(ToolStatus.Cancelled, (await ToolRunner.RunAsync(ping, slow, TimeSpan.FromMinutes(1), c.Token)).Status);
        Assert.True(w.Elapsed < TimeSpan.FromSeconds(20));
        Assert.Equal(ToolStatus.StartFailed, (await ToolRunner.RunAsync(@"C:\nao\existe.exe", [], TimeSpan.FromSeconds(1), default)).Status);
        Assert.Throws<ArgumentException>(() => { _ = ToolRunner.RunSystemToolAsync("cmd.exe", [], TimeSpan.FromSeconds(1), default); });
    }

    [Fact] // W01
    public void WireGuard_states_come_from_file_signature_and_services()
    {
        using var t = new TempFolder(); var exe = t.File("wireguard.exe");
        Assert.Equal(WireGuardState.NotInstalled, new WireGuardInspector(exe, _ => true, () => []).Inspect(null).State);
        File.WriteAllText(exe, "falso");
        Assert.Equal(WireGuardState.UntrustedBinary, new WireGuardInspector(exe, _ => false, () => []).Inspect(null).State);
        Assert.False(Native.HasValidSignature(exe)); // binário sem assinatura é recusado de verdade
        var dotnet = Path.Combine(Env.DotnetRoot, "dotnet.exe"); Assert.True(File.Exists(dotnet), dotnet); Assert.Equal(0, Native.VerifySignature(dotnet)); Assert.Contains("Microsoft", WireGuardInspector.Signer(Path.Combine(Env.DotnetRoot, "dotnet.exe")));
        var s = new WireGuardInspector(exe, _ => true, () => [("WireGuardTunnel$casa", "Running"), ("WireGuardTunnel$RQ-1", "Stopped")]).Inspect(null, "outro");
        Assert.Equal(WireGuardState.InstalledNoActiveTunnel, s.State); Assert.Contains("outro", s.Message);
        Assert.Equal([false, true], s.Tunnels.Select(x => x.OwnedByRq));
        Assert.NotNull(new WireGuardInspector().Inspect(null).Message); // leitura real deste PC, sem exceção
    }

    [Fact]
    public void Steam_manifest_is_read_not_guessed()
    {
        Assert.Equal(("123456", "Royal Quest Online"), WindowsGameDiscovery.ParseManifest("\"AppState\"\n{\n\t\"appid\"\t\t\"123456\"\n\t\"name\"\t\t\"Royal Quest Online\"\n}"));
        Assert.Null(WindowsGameDiscovery.ParseManifest("{}"));
        Assert.NotNull(new WindowsGameDiscovery().FindLaunchers());
    }

    [Fact]
    public void Diagnostics_run_read_only_and_support_copy_is_masked()
    {
        using var t = new TempFolder(); var host = new RqHost(new AppPaths(t.Path));
        var text = DiagnosticsCollector.Collect(host);
        Assert.Contains("REDE", text); Assert.Contains("não verificado", text); Assert.Empty(Directory.EnumerateFileSystemEntries(t.Path));
        if (host.Network.Capture(IPAddress.Parse("192.0.2.1")).Route is { } r) { Assert.Contains(r.SourceAddress, text); Assert.DoesNotContain(r.SourceAddress, Sanitizer.ForSupport(text)); }
    }
}
