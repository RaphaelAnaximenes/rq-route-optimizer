using System.Globalization;
using System.Net;

namespace RQ.Core;

/// <summary>
/// Projeção equirretangular da geografia Natural Earth usada no protótipo:
/// longitude −103° a 62° em 1000 unidades, latitude 75° a −58° em 580 unidades.
/// </summary>
public static class MapProjection
{
    public const double Width = 1000, Height = 580;
    const double West = -103, East = 62, North = 75, South = -58;
    public static (double X, double Y) Project(double lat, double lon) => ((lon - West) / (East - West) * Width, (North - lat) / (North - South) * Height);
    public static bool Contains(double lat, double lon) => lat is <= North and >= South && lon is >= West and <= East;
}

public enum GeoEvidence { InformedByUser, EstimatedFromDatabase }
public sealed record GeoLocation(string Label, double Latitude, double Longitude, string Source, string Date, string Confidence);

/// <summary>Base local fornecida pelo usuário (CSV com ';'). Nenhuma consulta externa é feita.</summary>
public sealed class GeoDatabase
{
    readonly List<(IPNetwork Network, GeoLocation Location)> rows = [];
    public static readonly GeoDatabase Empty = new();
    public int Count => rows.Count;

    /// <summary>Colunas: rede;rótulo;latitude;longitude;fonte;data;confiança.</summary>
    public static GeoDatabase Parse(string csv, out IReadOnlyList<string> errors)
    {
        var db = new GeoDatabase();
        var bad = new List<string>();
        var n = 0;
        foreach (var raw in csv.Split('\n'))
        {
            n++;
            var line = raw.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || (n == 1 && line.StartsWith("rede;", StringComparison.OrdinalIgnoreCase))) continue;
            var c = line.Split(';');
            var net = c[0].Trim();
            if (!net.Contains('/')) net += net.Contains(':') ? "/128" : "/32";
            if (c.Length < 7 || !IPNetwork.TryParse(net, out var network)
                || !double.TryParse(c[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) || lat is < -90 or > 90
                || !double.TryParse(c[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) || lon is < -180 or > 180
                || string.IsNullOrWhiteSpace(c[4]))
            { bad.Add($"Linha {n} ignorada: formato inválido ou sem fonte."); continue; }
            db.rows.Add((network, new GeoLocation(c[1].Trim(), lat, lon, c[4].Trim(), c[5].Trim(), c[6].Trim())));
        }
        errors = bad;
        return db;
    }

    public GeoLocation? Find(string? ip)
    {
        if (!IPAddress.TryParse(ip, out var a) || IpTools.Scope(a) != AddressScope.Public) return null;
        return rows.Where(r => r.Network.Contains(a)).OrderByDescending(r => r.Network.PrefixLength).Select(r => r.Location).FirstOrDefault();
    }
}

public enum TopologyState { Known, Unverified, Unknown }
public sealed record TopologyNode(string Title, string Detail, TopologyState State);
public sealed record MapPoint(string Label, string Tooltip, double Latitude, double Longitude, GeoEvidence Evidence, bool IsDestination);
/// <param name="HasGap">Há saltos sem localização ou sem resposta entre os dois pontos.</param>
public sealed record MapSegment(MapPoint From, MapPoint To, bool HasGap);
public sealed record MapModel(
    IReadOnlyList<TopologyNode> Topology, IReadOnlyList<MapPoint> Points,
    IReadOnlyList<MapSegment> Selected, IReadOnlyList<MapSegment> Reference, string Caption, bool IsDemo = false);

public static class MapResolver
{
    public static MapModel Build(NetworkSnapshot? snapshot, GameTarget target, RouteObservation? route, RouteObservation? reference, RegionHint? origin, GeoDatabase geo)
    {
        var responding = route?.Hops.Count(h => h.Status == HopStatus.Responded) ?? 0;
        var topology = new List<TopologyNode>
        {
            new("Seu PC", snapshot?.Effective?.Name ?? "interface não lida", snapshot?.Effective is null ? TopologyState.Unknown : TopologyState.Known),
            new("Próximo salto", snapshot?.Route is { } r ? (snapshot.EffectiveIsVpn ? "túnel VPN" : r.NextHop is "0.0.0.0" or "::" ? "na própria rede" : r.NextHop) : "não lido", snapshot?.Route is null ? TopologyState.Unknown : TopologyState.Known),
            new("Caminho", route is null ? "não medido" : $"{responding} de {route.Hops.Count} saltos responderam", route is null ? TopologyState.Unknown : TopologyState.Known),
            new("Destino", target.Endpoint, target.Confirmed ? TopologyState.Known : TopologyState.Unverified)
        };
        var points = new List<MapPoint>();
        var selected = Trace(route, target, origin, geo, points);
        var refs = Trace(reference, target, origin, geo, points);
        var caption = route is null ? "Nenhum percurso medido"
            : selected.Count == 0 ? $"{route.Hops.Count} saltos medidos, sem localização conhecida. Use \"Ver saltos\"."
            : "Localização estimada. As linhas não mostram cabos nem o caminho físico.";
        return new(topology, points.DistinctBy(p => (p.Latitude, p.Longitude)).ToList(), selected, refs, caption);
    }

    static List<MapSegment> Trace(RouteObservation? route, GameTarget target, RegionHint? origin, GeoDatabase geo, List<MapPoint> points)
    {
        var path = new List<(MapPoint Point, bool GapBefore)>();
        if (origin is not null && MapProjection.Contains(origin.Latitude, origin.Longitude))
            path.Add((new(origin.Label, "Região informada por você", origin.Latitude, origin.Longitude, GeoEvidence.InformedByUser, false), false));
        var gap = false;
        foreach (var h in route?.Hops ?? [])
        {
            var loc = geo.Find(h.Ip);
            if (loc is null || !MapProjection.Contains(loc.Latitude, loc.Longitude)) { gap |= h.Scope is not (AddressScope.Private or AddressScope.Loopback); continue; }
            if (h.Ip == target.Ip) break;
            if (path.Count > 0 && path[^1].Point.Latitude == loc.Latitude && path[^1].Point.Longitude == loc.Longitude) continue;
            path.Add((Point(loc, $"Salto {h.Number}", false), gap));
            gap = false;
        }
        if (geo.Find(target.Ip) is { } dest && MapProjection.Contains(dest.Latitude, dest.Longitude))
            path.Add((Point(dest, "Destino", true), gap || route is null || !route.ReachedDestination));
        points.AddRange(path.Select(p => p.Point));
        // Sem percurso medido não há linha: pontos conhecidos não provam um caminho.
        if (route is null) return [];
        return [.. path.Zip(path.Skip(1), (a, b) => new MapSegment(a.Point, b.Point, b.GapBefore))];
    }

    static MapPoint Point(GeoLocation l, string what, bool dest) =>
        new(l.Label, $"{what}: localização estimada\nFonte: {l.Source} ({l.Date})\nConfiança: {l.Confidence}", l.Latitude, l.Longitude, GeoEvidence.EstimatedFromDatabase, dest);
}
