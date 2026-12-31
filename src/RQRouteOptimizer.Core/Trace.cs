using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace RQ.Core;

public enum HopStatus { Responded, NoResponse, Unreachable }

public sealed record RouteHop(int Number, string? Ip, IReadOnlyList<double?> RttMs, HopStatus Status, AddressScope Scope)
{
    public double? BestRtt => RttMs.Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Min() is var m && double.IsNaN(m) ? null : m;
}

/// <summary>Resultado de um traceroute ICMP. Pode divergir do caminho usado pelo TCP do jogo.</summary>
public sealed record RouteObservation(
    string Method, string Destination, DateTimeOffset StartedAtUtc, DateTimeOffset EndedAtUtc,
    IReadOnlyList<RouteHop> Hops, bool ReachedDestination, bool Complete, string? Error, string RawOutput, string? NetworkFingerprint = null);

/// <summary>Lê a saída do tracert em PT-BR ou EN-US. Depende só de números, asteriscos e endereços, não do idioma.</summary>
public static partial class TraceParser
{
    [GeneratedRegex(@"^\s*(\d{1,3})\s+(\S.*)$")] private static partial Regex HopLine();
    [GeneratedRegex(@"<?\s*(\d+)\s*ms|\*", RegexOptions.IgnoreCase)] private static partial Regex Rtt();

    public static IReadOnlyList<RouteHop> Parse(string output)
    {
        var hops = new List<RouteHop>();
        foreach (var line in output.Split('\n'))
        {
            var m = HopLine().Match(line.TrimEnd());
            if (!m.Success) continue;
            var number = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (number is < 1 or > 255) continue;
            var body = m.Groups[2].Value;
            var rtts = Rtt().Matches(body)
                .Select(x => x.Value == "*" ? (double?)null : double.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
            var ip = FindAddress(body);
            if (rtts.Count == 0 && ip is null) continue;
            if (hops.Count > 0 && number <= hops[^1].Number) continue;

            // "10.0.0.1 relatório: rede inacessível" traz endereço, mas nenhum tempo.
            var status = rtts.Any(r => r.HasValue) ? HopStatus.Responded : rtts.Count == 0 ? HopStatus.Unreachable : HopStatus.NoResponse;
            hops.Add(new RouteHop(number, ip?.ToString(), rtts, status, ip is null ? AddressScope.Unknown : IpTools.Scope(ip)));
        }
        return hops;
    }

    static IPAddress? FindAddress(string body)
    {
        foreach (var token in body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            var t = token.Trim('[', ']', '(', ')', ',', ':');
            if ((t.Count(c => c == '.') == 3 || t.Count(c => c == ':') >= 2) && IPAddress.TryParse(t, out var ip)) return ip;
        }
        return null;
    }
}
