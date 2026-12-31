using RQ.Core;

namespace RQ.App;

/// <summary>Valores fictícios do protótipo. Nunca são gravados nem misturados com uma sessão real.</summary>
public static class DemoData
{
    public static LatencyStats Stats(double avg, double p95, double jitter, double fail) => new(40, 40, 0, 0, avg, avg - 1, p95, avg - 9, p95 + 6, jitter, fail);
    public static readonly (ConnectionProfile Profile, LatencyStats Stats)[] Profiles =
    [
        (ConnectionProfile.Current, Stats(218, 233, 7, 0)),
        (new("demo-wg", "WireGuard · exemplo", ProfileKind.WireGuardManual, "demo"), Stats(196, 209, 4, 0)),
        (new("demo-alt", "Rede alternativa", ProfileKind.OtherNetwork), Stats(246, 274, 12, 2))
    ];
    public static MapModel Map()
    {
        MapPoint P(string label, double lat, double lon, bool dest = false) => new(label, "Ponto fictício de demonstração", lat, lon, GeoEvidence.EstimatedFromDatabase, dest);
        var a = P("Origem de exemplo", -23.55, -46.63); var r = P("Relay de exemplo", 50.11, 8.68); var d = P("Destino de exemplo", 52.23, 21.01, true);
        return new([new("Seu PC", "exemplo", TopologyState.Known), new("Próximo salto", "exemplo", TopologyState.Known), new("Caminho", "exemplo", TopologyState.Unknown), new("Destino", "exemplo", TopologyState.Unverified)],
            [a, r, d], [new(a, r, false), new(r, d, false)], [new(a, d, true)], "Cidades, percurso e números simulados. Não representam uma sessão real.", IsDemo: true);
    }
    public static readonly string[] Console =
        ["[DEMO] Sessão de exemplo carregada.", "[DEMO] Todos os números e lugares desta janela são fictícios.", "[DEMO] Nenhuma ação real está disponível aqui."];
}
