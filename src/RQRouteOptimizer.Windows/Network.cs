using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using RQ.Core;

namespace RQ.Windows;

public sealed class WindowsNetworkSnapshot(IClock clock) : INetworkSnapshotProvider
{
    public NetworkSnapshot Capture(IPAddress? destination)
    {
        var adapters = NetworkInterface.GetAllNetworkInterfaces().Select(Read).ToList();
        if (destination is null) return new(clock.UtcNow, adapters, null, null, null);
        try
        {
            var route = Native.BestRoute(destination);
            var v6 = destination.AddressFamily == AddressFamily.InterNetworkV6;
            return new(clock.UtcNow, adapters, route, adapters.FirstOrDefault(a => (v6 ? a.IPv6Index : a.IPv4Index) == (int)route.InterfaceIndex), null);
        }
        catch (Exception e) { return new(clock.UtcNow, adapters, null, null, Sanitizer.Describe(e)); }
    }

    static AdapterInfo Read(NetworkInterface n)
    {
        var p = n.GetIPProperties();
        int? Index(Func<int?> f) { try { return f(); } catch (NetworkInformationException) { return null; } }
        long? speed = null;
        try { speed = n.Speed > 0 ? n.Speed : null; } catch (NetworkInformationException) { }
        var type = n.NetworkInterfaceType.ToString();
        return new(n.Id, n.Name, n.Description, type, InterfaceClassifier.Classify(type, n.Name, n.Description),
            n.OperationalStatus == OperationalStatus.Up, speed,
            Index(() => p.GetIPv4Properties()?.Index), Index(() => p.GetIPv6Properties()?.Index),
            [.. p.UnicastAddresses.Select(a => a.Address.ToString())],
            [.. p.GatewayAddresses.Select(a => a.Address.ToString())],
            [.. p.DnsAddresses.Select(a => a.ToString())]);
    }
}

public sealed class WindowsConnectionInspector : IConnectionInspector
{
    public IReadOnlyList<TcpConnectionRow> GetConnections()
    {
        var rows = Native.TcpTable(v6: false);
        if (Socket.OSSupportsIPv6) rows.AddRange(Native.TcpTable(v6: true));
        return rows;
    }
}

/// <summary>Mede o tempo de abrir uma conexão TCP e fecha em seguida. Não envia nenhum byte de protocolo do jogo.</summary>
public sealed class TcpConnectProbe(IClock clock) : ILatencyProbe
{
    public async Task<ProbeSample> ProbeAsync(IPEndPoint target, TimeSpan timeout, CancellationToken ct)
    {
        using var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var at = clock.UtcNow;
        var start = Stopwatch.GetTimestamp();
        try
        {
            await socket.ConnectAsync(target, limit.Token).ConfigureAwait(false);
            return new(at, ProbeOutcome.Success, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (OperationCanceledException) { return new(at, ct.IsCancellationRequested ? ProbeOutcome.Cancelled : ProbeOutcome.Timeout, null); }
        catch (SocketException e)
        {
            var outcome = e.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => ProbeOutcome.Refused,
                SocketError.TimedOut => ProbeOutcome.Timeout,
                SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.NetworkDown => ProbeOutcome.Unreachable,
                SocketError.OperationAborted when ct.IsCancellationRequested => ProbeOutcome.Cancelled,
                _ => ProbeOutcome.Error
            };
            return new(at, outcome, null, e.SocketErrorCode.ToString());
        }
    }
}
