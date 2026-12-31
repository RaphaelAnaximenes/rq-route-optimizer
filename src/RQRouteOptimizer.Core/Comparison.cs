using System.Net;

namespace RQ.Core;

public sealed record ComparisonThresholds(
    int MinSuccesses = 25, double MinGainMs = 10, double MinGainPercent = 5, double P95ToleranceMs = 5,
    double JitterToleranceMs = 2, double BaselineDriftMs = 10, double BaselineDriftPercent = 10);

public enum ScenarioRole { BaselineStart, Candidate, BaselineEnd }
public enum ScenarioValidity { Valid, NetworkChanged, TooManyFailures, Cancelled, RouteUnavailable }

/// <summary>Uma janela de medição independente. Amostras nunca são reaproveitadas entre cenários.</summary>
public sealed record ScenarioResult(
    Guid ScenarioId, ScenarioRole Role, string ProfileId, string ProfileLabel, string Target,
    DateTimeOffset StartedAtUtc, DateTimeOffset EndedAtUtc, string? RouteFingerprint, string? InterfaceName,
    ScenarioValidity Validity, IReadOnlyList<ProbeSample> Samples)
{
    public LatencyStats Stats => LatencyStats.From(Samples);
    public string Method => "tcp-connect";
}

public enum ComparisonVerdict { CandidateBetter, KeepBaseline, Inconclusive }

public sealed record ComparisonAssessment(
    ComparisonVerdict Verdict, IReadOnlyList<string> Reasons,
    double? AverageDeltaMs, double? AverageDeltaPercent, double? P95DeltaMs, double? JitterDeltaMs, double? FailureDeltaPoints);

public sealed record ComparisonResult(
    int SchemaVersion, Guid SessionId, string AppVersion, DateTimeOffset StartedAtUtc, DateTimeOffset EndedAtUtc,
    string Target, ConnectionProfile Candidate, CompareOptions Options, ComparisonThresholds Thresholds,
    IReadOnlyList<ScenarioResult> Scenarios, ComparisonAssessment Assessment);

public static class ComparisonEvaluator
{
    /// <summary>Deltas são candidato menos referência: negativo significa candidato mais rápido.</summary>
    public static ComparisonAssessment Evaluate(ScenarioResult? a1, ScenarioResult? b, ScenarioResult? a2, ConnectionProfile candidate, ComparisonThresholds t)
    {
        ComparisonAssessment Inconclusive(params string[] why) => new(ComparisonVerdict.Inconclusive, why, null, null, null, null, null);

        if (a1 is null || b is null || a2 is null) return Inconclusive("A sequência referência, candidata, referência não foi concluída.");
        var all = new[] { a1, b, a2 };
        if (all.Select(s => s.Target).Distinct().Count() != 1) return Inconclusive("O destino mudou entre as janelas.");
        foreach (var s in all)
            if (s.Validity != ScenarioValidity.Valid) return Inconclusive($"Janela {RoleLabel(s.Role)} inválida: {ValidityLabel(s.Validity)}.");

        if (!candidate.ProbeSharesRoute || b.RouteFingerprint is null || b.RouteFingerprint == a1.RouteFingerprint)
            return Inconclusive("Rota de medição não verificável: a sonda do RQ usou a mesma rota local da referência.");
        if (a1.RouteFingerprint != a2.RouteFingerprint) return Inconclusive("A rede de referência não voltou ao estado inicial.");

        foreach (var s in all)
            if (s.Stats.Succeeded < t.MinSuccesses)
                return Inconclusive($"Amostra insuficiente na janela {RoleLabel(s.Role)}: {s.Stats.Succeeded} de {t.MinSuccesses} conexões.");

        double a1Avg = a1.Stats.AverageMs!.Value, a2Avg = a2.Stats.AverageMs!.Value;
        var drift = Math.Abs(a1Avg - a2Avg);
        if (drift > t.BaselineDriftMs || drift > a1Avg * t.BaselineDriftPercent / 100)
            return Inconclusive($"A referência variou {drift:F1} ms entre o início e o fim. Repita em outro momento.");

        var baseline = LatencyStats.FromWindows([a1.Samples, a2.Samples]);
        var c = b.Stats;
        var dAvg = c.AverageMs!.Value - baseline.AverageMs!.Value;
        var dPct = 100 * dAvg / baseline.AverageMs.Value;
        var dP95 = c.P95Ms!.Value - baseline.P95Ms!.Value;
        double? dJit = c.JitterMs - baseline.JitterMs;
        var dFail = c.FailurePercent!.Value - baseline.FailurePercent!.Value;

        var against = new List<string>();
        if (-dAvg < t.MinGainMs || -dPct < t.MinGainPercent) against.Add($"Ganho médio abaixo do mínimo ({t.MinGainMs:F0} ms e {t.MinGainPercent:F0}%).");
        if (dP95 > t.P95ToleranceMs) against.Add($"P95 piorou {dP95:F1} ms.");
        if (dJit is null || dJit > t.JitterToleranceMs) against.Add(dJit is null ? "Jitter indisponível." : $"Jitter piorou {dJit:F1} ms.");
        if (dFail > 0) against.Add($"Falhas TCP aumentaram {dFail:F1} pontos.");

        return against.Count > 0
            ? new(ComparisonVerdict.KeepBaseline, against, dAvg, dPct, dP95, dJit, dFail)
            : new(ComparisonVerdict.CandidateBetter,
                [$"Média {-dAvg:F1} ms menor ({-dPct:F1}%), sem piora de P95, jitter ou falhas.", "Repita em outro horário antes de adotar. Nada foi alterado."],
                dAvg, dPct, dP95, dJit, dFail);
    }

    /// <summary>Resultado consistente: pelo menos duas comparações favoráveis, separadas por uma hora ou mais, sem nenhuma desfavorável recente.</summary>
    public static bool IsConsistent(IEnumerable<ComparisonResult> history, string profileId, string target)
    {
        var valid = history.Where(r => r.Candidate.Id == profileId && r.Target == target && r.Assessment.Verdict != ComparisonVerdict.Inconclusive)
            .OrderByDescending(r => r.StartedAtUtc).Take(3).ToList();
        return valid.Count >= 2 && valid.All(r => r.Assessment.Verdict == ComparisonVerdict.CandidateBetter)
            && valid[0].StartedAtUtc - valid[^1].StartedAtUtc >= TimeSpan.FromHours(1);
    }

    public static string RoleLabel(ScenarioRole r) => r switch { ScenarioRole.BaselineStart => "A (referência inicial)", ScenarioRole.Candidate => "B (candidata)", _ => "A (referência final)" };
    public static string ValidityLabel(ScenarioValidity v) => v switch
    {
        ScenarioValidity.Valid => "válida",
        ScenarioValidity.NetworkChanged => "a rede mudou durante a medição",
        ScenarioValidity.TooManyFailures => "falhas consecutivas demais",
        ScenarioValidity.Cancelled => "cancelada",
        _ => "sem rota até o destino"
    };
}

public sealed record ComparisonProgress(ScenarioRole Role, ProbeSample? Last, LatencyStats Stats, int MaxAttempts, IReadOnlyList<ProbeSample> Samples);

/// <summary>Executa A/B/A. O usuário troca a conexão manualmente; o RQ só mede e verifica.</summary>
public sealed class ComparisonRunner(ILatencyProbe probe, INetworkSnapshotProvider network, IGameDiscovery game, IClock clock)
{
    /// <param name="confirmSwitch">Chamado antes de cada janela. Retorna false para cancelar.</param>
    public async Task<ComparisonResult> RunAsync(
        IPEndPoint target, ConnectionProfile candidate, CompareOptions options, ComparisonThresholds thresholds, GameProcessIdentity gameIdentity,
        Func<ScenarioRole, CancellationToken, Task<bool>> confirmSwitch, IProgress<ComparisonProgress>? progress, CancellationToken ct)
    {
        options = options.Clamp();
        var session = Guid.NewGuid();
        var started = clock.UtcNow;
        var scenarios = new List<ScenarioResult>();
        foreach (var role in new[] { ScenarioRole.BaselineStart, ScenarioRole.Candidate, ScenarioRole.BaselineEnd })
        {
            bool go;
            try { go = await confirmSwitch(role, ct); } catch (OperationCanceledException) { go = false; }
            if (!go) break;
            if (game.FindGameProcesses(gameIdentity).Count > 0)
                throw new InvalidOperationException("O jogo está aberto. A comparação só roda com o jogo fechado.");
            var s = await RunWindowAsync(target, role == ScenarioRole.Candidate ? candidate : ConnectionProfile.Current, role, options, progress, ct);
            scenarios.Add(s);
            if (s.Validity != ScenarioValidity.Valid) break;
        }
        ScenarioResult? Get(ScenarioRole r) => scenarios.FirstOrDefault(s => s.Role == r);
        var assessment = scenarios.FirstOrDefault(s => s.Validity != ScenarioValidity.Valid) is { } bad
            ? new ComparisonAssessment(ComparisonVerdict.Inconclusive, [$"Janela {ComparisonEvaluator.RoleLabel(bad.Role)} interrompida: {ComparisonEvaluator.ValidityLabel(bad.Validity)}."], null, null, null, null, null)
            : ComparisonEvaluator.Evaluate(Get(ScenarioRole.BaselineStart), Get(ScenarioRole.Candidate), Get(ScenarioRole.BaselineEnd), candidate, thresholds);
        return new(AppInfo.SchemaVersion, session, AppInfo.Version, started, clock.UtcNow, target.ToString(), candidate, options, thresholds, scenarios, assessment);
    }

    public async Task<ScenarioResult> RunWindowAsync(IPEndPoint target, ConnectionProfile profile, ScenarioRole role, CompareOptions options, IProgress<ComparisonProgress>? progress, CancellationToken ct)
    {
        var samples = new List<ProbeSample>();
        var start = clock.UtcNow;
        var snapshot = network.Capture(target.Address);
        var fingerprint = snapshot.Fingerprint;
        var validity = fingerprint is null ? ScenarioValidity.RouteUnavailable : ScenarioValidity.Valid;
        var consecutive = 0;
        while (validity == ScenarioValidity.Valid && samples.Count < options.MaxAttempts && clock.UtcNow - start < TimeSpan.FromSeconds(options.WindowSeconds))
        {
            var sample = await probe.ProbeAsync(target, TimeSpan.FromSeconds(options.TimeoutSeconds), ct);
            samples.Add(sample);
            progress?.Report(new(role, sample, LatencyStats.From(samples), options.MaxAttempts, samples.ToArray()));
            if (sample.Outcome == ProbeOutcome.Cancelled || ct.IsCancellationRequested) { validity = ScenarioValidity.Cancelled; break; }
            consecutive = sample.IsSuccess ? 0 : consecutive + 1;
            if (network.Capture(target.Address).Fingerprint != fingerprint) { validity = ScenarioValidity.NetworkChanged; break; }
            if (consecutive >= options.StopAfterConsecutiveFailures) { validity = ScenarioValidity.TooManyFailures; break; }
            try { await clock.Delay(TimeSpan.FromSeconds(options.IntervalSeconds), ct); }
            catch (OperationCanceledException) { validity = ScenarioValidity.Cancelled; }
        }
        return new(Guid.NewGuid(), role, profile.Id, profile.Label, target.ToString(), start, clock.UtcNow, fingerprint, snapshot.Effective?.Name, validity, samples);
    }
}
