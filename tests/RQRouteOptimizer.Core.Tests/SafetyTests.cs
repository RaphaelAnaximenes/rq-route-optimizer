using System.Text.Json;
using RQ.Core;

namespace RQ.Core.Tests;

public class SafetyTests
{
    static readonly string Key = Convert.ToBase64String(Enumerable.Range(0, 32).Select(i => (byte)(i * 7)).ToArray());
    static string Conf(string iface = "", string peer = "", string allowed = "203.0.113.5/32") =>
        $"[Interface]\nPrivateKey = {Key}\nAddress = 10.2.0.2/32\n{iface}\n[Peer]\nPublicKey = {Key}\nAllowedIPs = {allowed}\nEndpoint = vpn.example.net:51820\n{peer}";

    [Fact]
    public void Simple_profile_is_selective() => Assert.Equal(ConfigSuitability.Selective, WireGuardConfigValidator.Analyze(Conf()).Suitability);

    [Fact] // W05
    public void Full_tunnel_and_dns_stay_manual()
    {
        var r = WireGuardConfigValidator.Analyze(Conf("DNS = 10.2.0.1", allowed: "0.0.0.0/0, ::/0"));
        Assert.Equal((ConfigSuitability.ManualOnly, true, true), (r.Suitability, r.HasDns, r.IsFullTunnel));
        Assert.True(WireGuardConfigValidator.Analyze(Conf(allowed: "0.0.0.0/1, 128.0.0.0/1")).IsFullTunnel);
    }

    [Theory] // W02
    [InlineData("PostUp = calc.exe", "")] [InlineData("preup=cmd /c x", "")] [InlineData("Campo = 1", "")] [InlineData("MTU = 9", "")]
    [InlineData("", "[Peer]\nPublicKey = x")] [InlineData("", "PersistentKeepalive = abc")] [InlineData("[Outra]", "")] [InlineData("sem igual", "")]
    public void Unsafe_profiles_are_rejected(string iface, string peer) => Assert.Equal(ConfigSuitability.Rejected, WireGuardConfigValidator.Analyze(Conf(iface, peer)).Suitability);

    [Theory]
    [InlineData("")] [InlineData("[Interface]\nPrivateKey = curta\nAddress = 10.0.0.1\n[Peer]")] [InlineData("[Peer]\nPublicKey = a")]
    public void Malformed_profiles_are_rejected(string text) => Assert.Equal(ConfigSuitability.Rejected, WireGuardConfigValidator.Analyze(text).Suitability);

    [Fact] // W13
    public void Analysis_never_repeats_file_content()
    {
        foreach (var text in new[] { Conf(), Conf("DNS = 1.1.1.1"), Conf("SegredoXyz = abc123"), Conf($"PostUp = echo {Key}") })
        {
            var json = JsonSerializer.Serialize(WireGuardConfigValidator.Analyze(text), RqJson.Indented);
            Assert.DoesNotContain(Key, json); Assert.DoesNotContain("example.net", json); Assert.DoesNotContain("abc123", json); Assert.DoesNotContain("SegredoXyz", json);
        }
        Assert.Equal(ConfigSuitability.Rejected, WireGuardConfigValidator.Analyze(new string('a', 70_000)).Suitability);
    }

    [Fact] // W13
    public void Sanitizer_removes_secrets_and_log_forgery()
    {
        var s = Sanitizer.CleanLine($"PrivateKey = {Key}\r\n[ OK ] falso; chave solta {Key} fim; senha: abc");
        Assert.DoesNotContain(Key, s); Assert.DoesNotContain("abc", s); Assert.DoesNotContain("\n", s);
        var support = Sanitizer.ForSupport(@"C:\Users\Fulano\x 203.0.113.77 fe80::1234:5678:9abc:def0 versão 1.2.3 às 12:30:45");
        Assert.DoesNotContain("Fulano", support); Assert.DoesNotContain("113.77", support); Assert.DoesNotContain("9abc", support);
        Assert.Contains("1.2.3", support); Assert.Contains("12:30:45", support);
    }

    [Theory]
    [InlineData(@"C:\Jogos\Ação e Aventura\Launcher.exe", LaunchTargetKind.Executable)] [InlineData(@"C:\a\b.lnk", LaunchTargetKind.Shortcut)] [InlineData("steam://rungameid/123", LaunchTargetKind.SteamUri)]
    [InlineData("B.A.S.E.://runApp?appId=rq", LaunchTargetKind.BaseUri)] [InlineData("b.a.s.e.://runapp/?appId=rq", LaunchTargetKind.BaseUri)]
    public void Accepts_official_launch_forms(string t, LaunchTargetKind k)
    {
        Assert.True(GameLaunchTarget.TryCreate(t, default, out var r, out _));
        Assert.Equal(k, r!.Kind);
    }

    [Theory]
    [InlineData("")] [InlineData("launcher.exe")] [InlineData(@"C:\a\b.bat")] [InlineData(@"C:\a\b.exe --flag")] [InlineData(@"\\servidor\x\a.exe")]
    [InlineData("http://site/x.exe")] [InlineData("steam://rungameid/1//-arg")] [InlineData("steam://uninstall/1")] [InlineData("file://c/x.exe")]
    [InlineData("B.A.S.E.://runApp?appId=rq&x=1")] [InlineData("B.A.S.E.://runApp?appId=")] [InlineData("B.A.S.E.://uninstall?appId=rq")] [InlineData("B.A.S.E.://runApp?appId=rq --flag")] [InlineData("BxAxSxE.://runApp?appId=rq")] [InlineData(@"C:\a\jogo.url")]
    public void Refuses_everything_else(string t) => Assert.False(GameLaunchTarget.TryCreate(t, default, out _, out _));

    [Fact]
    public void Tampered_settings_fall_back_to_safe_values()
    {
        var s = (new AppSettings { GameProcess = new(@"..\x.exe"), Target = new("999.1.1.1", 1, TargetSource.Manual, true, null), GameWaitTimeoutSeconds = -1, Launcher = new(LaunchTargetKind.Executable, "cmd /c x", default) }).Normalize();
        Assert.Equal("rqmain.exe", s.GameProcess.Name); Assert.False(s.Target.Confirmed); Assert.Null(s.Launcher); Assert.Equal(30, s.GameWaitTimeoutSeconds);
        Assert.False(s.ActiveProbesAllowed); Assert.True(s.ShowCmd); Assert.Equal(GamePriority.Normal, s.Priority);
    }

    [Fact]
    public void Settings_round_trip_as_json()
    {
        var s = new AppSettings { Target = new("203.0.113.5", 4254, TargetSource.Observed, true, DateTimeOffset.UnixEpoch), Priority = GamePriority.AboveNormal };
        Assert.Equal(s, JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s, RqJson.Indented), RqJson.Indented));
    }

    // ---- journal e rollback ----
    static readonly Guid Id = Guid.NewGuid();
    static (RecoveryManager M, MemoryRecoveryStore S, FakeResource R) Setup()
    {
        var s = new MemoryRecoveryStore(); var r = new FakeResource { Values = { ["1:1"] = "Normal", ["2:2"] = "Normal" } };
        return (new(s, [r], new FakeClock()), s, r);
    }

    [Fact] // W09
    public void Intent_is_saved_before_the_change()
    {
        var (m, s, r) = Setup();
        r.BeforeWrite = _ => Assert.Equal(ChangeStatus.Prepared, Assert.Single(s.Writes).Entries.Single().Status);
        Assert.Equal(ChangeStatus.Applied, m.Apply(Id, PriorityResource.Type, "1:1", "High", "x").Status);
    }

    [Fact] // W11, W14
    public void Rollback_is_idempotent_and_covers_crash_after_prepare()
    {
        var (m, s, r) = Setup();
        m.Apply(Id, PriorityResource.Type, "1:1", "High", "x");
        s.Items[Id] = s.Items[Id] with { Entries = [s.Items[Id].Entries[0] with { Status = ChangeStatus.Prepared }] };
        Assert.Equal(new(1, 0, 0, 0), m.Rollback(Id)); Assert.Equal("Normal", r.Values["1:1"]);
        Assert.Equal(new(0, 0, 0, 0), m.Rollback(Id));
        Assert.Equal(new(0, 0, 0, 0), m.Rollback(Guid.NewGuid()));
    }

    [Fact] // W12
    public void Third_party_change_becomes_a_conflict()
    {
        var (m, s, r) = Setup();
        m.Apply(Id, PriorityResource.Type, "1:1", "High", "x");
        r.Values["1:1"] = "BelowNormal";
        Assert.Equal(1, m.Rollback(Id).Conflicts); Assert.Equal("BelowNormal", r.Values["1:1"]); Assert.True(s.Items[Id].HasPending);
    }

    [Fact] // E02, E03
    public void Denied_change_and_missing_resource_are_handled()
    {
        var (m, s, r) = Setup();
        r.Deny = true;
        var denied = m.Apply(Id, PriorityResource.Type, "1:1", "High", "x");
        Assert.Equal(ChangeStatus.Restored, denied.Status); Assert.NotNull(denied.Error); Assert.False(s.Items[Id].HasPending);
        r.Deny = false;
        m.Apply(Id, PriorityResource.Type, "2:2", "High", "x"); r.Values.Remove("2:2");
        Assert.Equal(1, m.Rollback(Id).Gone);
        Assert.Throws<InvalidOperationException>(() => m.Apply(Id, "registry", "HKLM", "x", "x"));
    }

    [Fact]
    public void Rollback_runs_in_reverse_order_and_reports_failure()
    {
        var (m, _, r) = Setup();
        m.Apply(Id, PriorityResource.Type, "1:1", "AboveNormal", "a"); m.Apply(Id, PriorityResource.Type, "1:1", "High", "b");
        var order = new List<string>(); r.BeforeWrite = order.Add;
        Assert.True(m.Rollback(Id).IsClean); Assert.Equal(["AboveNormal", "Normal"], order);
        m.Apply(Id, PriorityResource.Type, "2:2", "High", "c"); r.Deny = true;
        Assert.Equal(1, m.Rollback(Id).Failed);
    }

    [Fact]
    public void Reports_hide_addresses_unless_allowed()
    {
        var hop = new RouteHop(1, "192.168.0.1", [1], HopStatus.Responded, AddressScope.Private);
        var r = new SessionReport { SessionId = Id, Network = new("x", "Ethernet", "Physical", "0.0.0.0/0", "192.168.0.1", "192.168.0.10", "p", null), RouteObservations = [new("tracert", "d", default, default, [hop], true, true, null, "192.168.0.1")] };
        var json = JsonSerializer.Serialize(ReportFormatter.Redact(r), RqJson.Indented);
        Assert.DoesNotContain("192.168.0.1", json); Assert.Contains("192.168.x.x", json);
        Assert.Contains("Nenhuma medição", ReportFormatter.ToText(r));
        var csv = ReportFormatter.ToCsv(r with { Scenarios = [new(Guid.Empty, "A", "tcp", "=cmd()", default, default, true, LatencyStats.Empty, [FakeProbe.Ok(1.5)])] });
        Assert.Contains("\"'=cmd()\"", csv); Assert.Contains(";1.5", csv);
    }
}
