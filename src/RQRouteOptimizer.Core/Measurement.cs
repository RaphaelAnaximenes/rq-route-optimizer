namespace RQ.Core;

public enum ProbeOutcome { Success, Refused, Timeout, Unreachable, Error, Cancelled }

/// <summary>Uma tentativa de abrir conexão TCP. Ms só existe quando a conexão foi estabelecida.</summary>
public sealed record ProbeSample(DateTimeOffset AtUtc, ProbeOutcome Outcome, double? Ms, string? Error = null)
{
    public bool IsSuccess => Outcome == ProbeOutcome.Success && Ms.HasValue;
}

/// <summary>
/// Estatísticas do tempo de conexão TCP. Sem amostras bem-sucedidas as métricas são nulas, nunca 0 ms.
/// Cancelamentos não entram no denominador das falhas.
/// </summary>
public sealed record LatencyStats(
    int Attempted, int Succeeded, int Failed, int Cancelled,
    double? AverageMs, double? MedianMs, double? P95Ms, double? MinMs, double? MaxMs, double? JitterMs,
    double? FailurePercent)
{
    public const int PreliminaryP95Threshold = 20;
    public static readonly LatencyStats Empty = From([]);

    public bool IsP95Preliminary => Succeeded < PreliminaryP95Threshold;

    public static LatencyStats From(IReadOnlyList<ProbeSample> samples) => FromWindows([samples]);

    /// <summary>Combina janelas sem calcular jitter entre o fim de uma e o começo da outra.</summary>
    public static LatencyStats FromWindows(IReadOnlyList<IReadOnlyList<ProbeSample>> windows)
    {
        var all = windows.SelectMany(w => w).ToList();
        var cancelled = all.Count(s => s.Outcome == ProbeOutcome.Cancelled);
        var attempted = all.Count - cancelled;
        var ok = all.Where(s => s.IsSuccess).Select(s => s.Ms!.Value).Order().ToArray();

        // Jitter: só pares adjacentes bem-sucedidos. Uma falha no meio quebra o par.
        var diffs = windows
            .SelectMany(w => w.Zip(w.Skip(1)))
            .Where(p => p.First.IsSuccess && p.Second.IsSuccess)
            .Select(p => Math.Abs(p.Second.Ms!.Value - p.First.Ms!.Value))
            .ToArray();

        return new LatencyStats(
            attempted, ok.Length, attempted - ok.Length, cancelled,
            ok.Length > 0 ? ok.Average() : null,
            ok.Length > 0 ? Median(ok) : null,
            ok.Length > 0 ? NearestRank(ok, 0.95) : null,
            ok.Length > 0 ? ok[0] : null,
            ok.Length > 0 ? ok[^1] : null,
            diffs.Length > 0 ? diffs.Average() : null,
            attempted > 0 ? 100.0 * (attempted - ok.Length) / attempted : null);
    }

    static double Median(double[] sorted) => sorted.Length % 2 == 1
        ? sorted[sorted.Length / 2]
        : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;

    static double NearestRank(double[] sorted, double percentile) =>
        sorted[Math.Clamp((int)Math.Ceiling(percentile * sorted.Length) - 1, 0, sorted.Length - 1)];
}
