using System.Net;
using RQ.Core;

namespace RQ.Core.Tests;

public class MeasurementTests
{
    static ProbeSample Cancelled => new(DateTimeOffset.UtcNow, ProbeOutcome.Cancelled, null);

    [Fact] // D06: fixture do checklist
    public void Checklist_fixture_matches()
    {
        var s = LatencyStats.From([FakeProbe.Ok(100), FakeProbe.Ok(110), FakeProbe.Fail, FakeProbe.Ok(130), FakeProbe.Ok(120), Cancelled]);
        Assert.Equal((5, 4, 1, 1), (s.Attempted, s.Succeeded, s.Failed, s.Cancelled));
        Assert.Equal(115, s.AverageMs); Assert.Equal(115, s.MedianMs);
        Assert.Equal(100, s.MinMs); Assert.Equal(130, s.MaxMs); Assert.Equal(130, s.P95Ms);
        Assert.Equal(10, s.JitterMs); Assert.Equal(20, s.FailurePercent);
        Assert.True(s.IsP95Preliminary);
    }

    [Fact] // D05
    public void Empty_failed_and_cancelled_never_become_zero_ms()
    {
        Assert.Null(LatencyStats.Empty.AverageMs); Assert.Null(LatencyStats.Empty.FailurePercent);
        var failed = LatencyStats.From([FakeProbe.Fail, FakeProbe.Fail]);
        Assert.Null(failed.AverageMs); Assert.Null(failed.P95Ms); Assert.Null(failed.JitterMs); Assert.Equal(100, failed.FailurePercent);
        var cancelled = LatencyStats.From([Cancelled]);
        Assert.Equal(0, cancelled.Attempted); Assert.Equal(1, cancelled.Cancelled); Assert.Null(cancelled.FailurePercent);
        Assert.Equal("—", ReportFormatter.Ms(failed.AverageMs));
    }

    [Fact]
    public void Jitter_does_not_cross_windows() =>
        Assert.Equal(2, LatencyStats.FromWindows([[FakeProbe.Ok(10), FakeProbe.Ok(12)], [FakeProbe.Ok(100), FakeProbe.Ok(102)]]).JitterMs);

    [Fact]
    public void P95_uses_nearest_rank() =>
        Assert.Equal(95, LatencyStats.From([.. Enumerable.Range(1, 100).Select(i => FakeProbe.Ok(i))]).P95Ms);

    static readonly ConnectionProfile Wg = new("wg", "WG", ProfileKind.WireGuardManual, "wg-casa");
    static ScenarioResult Window(ScenarioRole role, double ms, string print, double wobble = 1, int n = 30, int fails = 0, ScenarioValidity v = ScenarioValidity.Valid) =>
        new(Guid.NewGuid(), role, "p", "p", "1.2.3.4:5", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, print, "if", v,
            [.. Enumerable.Range(0, n).Select(i => FakeProbe.Ok(ms + (i % 2) * wobble)), .. Enumerable.Repeat(FakeProbe.Fail, fails)]);
    static ComparisonAssessment Eval(ScenarioResult? a1, ScenarioResult? b, ScenarioResult? a2, ConnectionProfile? p = null) => ComparisonEvaluator.Evaluate(a1, b, a2, p ?? Wg, new());

    [Fact]
    public void Clear_gain_is_reported_with_deltas()
    {
        var r = Eval(Window(ScenarioRole.BaselineStart, 200, "A"), Window(ScenarioRole.Candidate, 170, "B"), Window(ScenarioRole.BaselineEnd, 201, "A"));
        Assert.Equal(ComparisonVerdict.CandidateBetter, r.Verdict);
        Assert.Equal(-30.5, r.AverageDeltaMs!.Value, 3);
    }

    [Fact] // D09
    public void Divergent_baseline_is_inconclusive() =>
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(Window(ScenarioRole.BaselineStart, 200, "A"), Window(ScenarioRole.Candidate, 150, "B"), Window(ScenarioRole.BaselineEnd, 215, "A")).Verdict);

    [Fact] // D10
    public void Lower_average_with_worse_tail_or_failures_is_not_recommended()
    {
        var a1 = Window(ScenarioRole.BaselineStart, 200, "A"); var a2 = Window(ScenarioRole.BaselineEnd, 200, "A");
        Assert.Equal(ComparisonVerdict.KeepBaseline, Eval(a1, Window(ScenarioRole.Candidate, 170, "B", fails: 2), a2).Verdict);
        Assert.Equal(ComparisonVerdict.KeepBaseline, Eval(a1, Window(ScenarioRole.Candidate, 150, "B", wobble: 60), a2).Verdict);
        Assert.Equal(ComparisonVerdict.KeepBaseline, Eval(a1, Window(ScenarioRole.Candidate, 195, "B"), a2).Verdict);
    }

    [Fact] // D11
    public void Unverifiable_route_is_never_compared()
    {
        var a1 = Window(ScenarioRole.BaselineStart, 200, "A"); var a2 = Window(ScenarioRole.BaselineEnd, 200, "A");
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(a1, Window(ScenarioRole.Candidate, 100, "A"), a2).Verdict);
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(a1, Window(ScenarioRole.Candidate, 100, "B"), a2, new("x", "x", ProfileKind.ExternalService)).Verdict);
    }

    [Fact]
    public void Missing_small_or_invalid_windows_are_inconclusive()
    {
        var a1 = Window(ScenarioRole.BaselineStart, 200, "A"); var a2 = Window(ScenarioRole.BaselineEnd, 200, "A"); var b = Window(ScenarioRole.Candidate, 100, "B");
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(a1, b, null).Verdict);
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(a1, Window(ScenarioRole.Candidate, 100, "B", n: 10), a2).Verdict);
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(a1, b with { Validity = ScenarioValidity.NetworkChanged }, a2).Verdict);
        Assert.Equal(ComparisonVerdict.Inconclusive, Eval(a1, b, a2 with { RouteFingerprint = "C" }).Verdict);
    }

    static readonly IPEndPoint Target = IPEndPoint.Parse("192.0.2.1:4254");

    [Fact] // D07 e fluxo completo A/B/A
    public async Task Runner_keeps_scenarios_separate()
    {
        var net = new FakeNetwork(Net.Direct);
        var runner = new ComparisonRunner(new FakeProbe(_ => FakeProbe.Ok(net.Current == Net.Vpn ? 150 : 200)), net, new FakeDiscovery(), new FakeClock());
        var r = await runner.RunAsync(Target, Wg, new(), new(), new(), (role, _) => { net.Current = role == ScenarioRole.Candidate ? Net.Vpn : Net.Direct; return Task.FromResult(true); }, null, default);
        Assert.Equal(3, r.Scenarios.Select(s => s.ScenarioId).Distinct().Count());
        Assert.All(r.Scenarios, s => Assert.InRange(s.Samples.Count, 25, 60));
        Assert.Equal(ComparisonVerdict.CandidateBetter, r.Assessment.Verdict);
        var again = await runner.RunAsync(Target, Wg, new(), new(), new(), (_, _) => Task.FromResult(false), null, default);
        Assert.NotEqual(r.SessionId, again.SessionId); Assert.Empty(again.Scenarios);
        Assert.Equal(ComparisonVerdict.Inconclusive, again.Assessment.Verdict);
    }

    [Fact] // D08
    public async Task Network_change_invalidates_the_window()
    {
        var net = new FakeNetwork(Net.Direct);
        var runner = new ComparisonRunner(new FakeProbe(i => { if (i == 4) net.Current = Net.Vpn; return FakeProbe.Ok(100); }), net, new FakeDiscovery(), new FakeClock());
        var r = await runner.RunAsync(Target, Wg, new(), new(), new(), (_, _) => Task.FromResult(true), null, default);
        Assert.Equal(ScenarioValidity.NetworkChanged, Assert.Single(r.Scenarios).Validity);
        Assert.Equal(ComparisonVerdict.Inconclusive, r.Assessment.Verdict);
    }

    [Fact]
    public async Task Three_failures_stop_the_window_and_open_game_blocks_it()
    {
        var probe = new FakeProbe(_ => FakeProbe.Fail);
        var game = new FakeDiscovery();
        var runner = new ComparisonRunner(probe, new FakeNetwork(Net.Direct), game, new FakeClock());
        var r = await runner.RunAsync(Target, Wg, new(), new(), new(), (_, _) => Task.FromResult(true), null, default);
        Assert.Equal(3, probe.Calls); Assert.Equal(ScenarioValidity.TooManyFailures, r.Scenarios[0].Validity);
        game.Running.Add(new(9, 1, "rqmain.exe", null, false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(Target, Wg, new(), new(), new(), (_, _) => Task.FromResult(true), null, default));
    }

    [Fact]
    public void Consistency_needs_two_good_rounds_apart()
    {
        var good = new ComparisonAssessment(ComparisonVerdict.CandidateBetter, [], -20, -10, 0, 0, 0);
        ComparisonResult R(int h, ComparisonAssessment a) => new(1, Guid.NewGuid(), "", DateTimeOffset.UnixEpoch.AddHours(h), default, "t", Wg, new(), new(), [], a);
        Assert.False(ComparisonEvaluator.IsConsistent([R(1, good)], "wg", "t"));
        Assert.True(ComparisonEvaluator.IsConsistent([R(1, good), R(5, good)], "wg", "t"));
        Assert.False(ComparisonEvaluator.IsConsistent([R(1, good), R(5, good), R(6, good with { Verdict = ComparisonVerdict.KeepBaseline })], "wg", "t"));
    }

    [Fact]
    public void Options_are_clamped_to_conservative_limits() =>
        Assert.Equal(new CompareOptions(2, 1, 300, 60, 2), new CompareOptions(0, 0, 9999, 9999, 0).Clamp());
}
