using System.Net;

namespace RQ.Core;

public sealed record SessionServices(
    IGameLauncher Launcher, IGameDiscovery Discovery, INetworkSnapshotProvider Network, IConnectionInspector Connections,
    ILatencyProbe Probe, IWireGuardInspector WireGuard, RecoveryManager Recovery, IRecoveryStore RecoveryStore, ISessionStore Store, IClock Clock);

/// <summary>Resource id de prioridade: "pid:inícioEmTicks". Impede tocar em um PID reciclado.</summary>
public static class PriorityResource
{
    public const string Type = "process-priority";
    public static string Id(GameProcessInfo p) => $"{p.ProcessId}:{p.StartTicksUtc}";
}

/// <summary>
/// Dono único da sessão: verifica, pede confirmação, abre o launcher oficial, observa e restaura.
/// Não troca a conexão, não altera rede e não encerra processos do jogo.
/// </summary>
public sealed class SessionOrchestrator(SessionServices s, ISessionChannel channel, SessionRequest request, AppSettings settings, ConnectionProfile profile)
{
    static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    const int QuickProbeCount = 5, NetworkCheckEvery = 5, PollsToConfirmExit = 2;

    readonly LauncherStateMachine machine = new();
    readonly List<string> warnings = [];
    readonly List<EndpointCandidate> endpoints = [];
    SessionReport report = new() { SessionId = request.SessionId, Mode = request.Mode };
    CancellationToken cancel, end;
    bool changesMade;

    public LauncherState State => machine.State;

    /// <param name="cancelToken">Cancela a preparação.</param>
    /// <param name="endToken">Encerra o acompanhamento depois que o launcher foi aberto. O jogo continua aberto.</param>
    public async Task<SessionReport> RunAsync(CancellationToken cancelToken, CancellationToken endToken)
    {
        cancel = cancelToken; end = endToken;
        var t = settings.Target;
        report = report with
        {
            StartedAtUtc = s.Clock.UtcNow,
            Target = new(t.Ip, t.Port, "TCP", t.Source, t.Confirmed),
            Game = new(settings.Launcher?.Kind.ToString() ?? "não configurado", "não verificado", settings.GameProcess.Name, false, null, null)
        };
        s.Store.SaveReport(report); // sem Outcome: se o worker cair, a próxima abertura percebe
        Log(LogLevel.Info, "SESSION_START", $"Sessão {request.SessionId.ToString()[..8]} iniciada. Versão {AppInfo.Version}.");

        SessionOutcome outcome;
        try { outcome = await RunCoreAsync(); }
        catch (OperationCanceledException)
        {
            Move(LauncherState.Cancelling);
            Log(LogLevel.Warn, "CANCELLED", "Preparação cancelada. Nada foi aberto pelo RQ depois do cancelamento.");
            outcome = SessionOutcome.Cancelled;
        }
        catch (SessionChannelClosedException e)
        {
            Move(LauncherState.Cancelling);
            Log(LogLevel.Warn, "UI_GONE", e.Message + " O launcher oficial não será aberto.");
            outcome = SessionOutcome.Cancelled;
        }
        catch (Exception e)
        {
            Move(LauncherState.Faulted);
            Log(LogLevel.Error, "FAULT", "Erro inesperado: " + Sanitizer.Describe(e));
            outcome = SessionOutcome.Faulted;
        }
        return Finish(outcome);
    }

    async Task<SessionOutcome> RunCoreAsync()
    {
        Move(LauncherState.Checking);

        // 01 — jogo e destino
        Step(1, StepStatus.Running, "GAME_CHECK", "Verificando o launcher oficial e o destino...");
        if (s.Launcher.IsElevated)
        {
            Step(1, StepStatus.Failed, "ELEVATED", "O RQ está aberto como administrador. Feche e abra normalmente, para o jogo não herdar esse privilégio.", LogLevel.Error);
            return Stop(LauncherState.Blocked, SessionOutcome.Blocked);
        }
        var running = s.Discovery.FindGameProcesses(settings.GameProcess);
        var launch = s.Launcher.Validate(settings.Launcher);
        if (running.Count > 0)
        {
            Step(1, StepStatus.Warning, "GAME_ALREADY_OPEN", "O jogo já está aberto. O RQ não vai reabrir o jogo nem mudar a conexão.", LogLevel.Warn);
            if (request.Mode == SessionMode.Play)
            {
                CheckNetwork(out _);
                Step(3, StepStatus.NotApplicable, "PROFILE_SKIPPED", "Perfil não alterado: o jogo já está aberto.");
                Step(4, StepStatus.NotApplicable, "RESTORE_SKIPPED", "Nada a restaurar: somente acompanhamento.");
                Move(LauncherState.InGame);
                await ObserveAsync(running, allowChanges: false);
                Move(LauncherState.Ending);
                return SessionOutcome.ObservedOnly;
            }
        }
        if (!launch.Ok)
        {
            Step(1, StepStatus.Failed, "LAUNCHER_INVALID", launch.Message, LogLevel.Error);
            if (request.Mode == SessionMode.Play) return Stop(LauncherState.NeedsInput, SessionOutcome.NeedsInput);
        }
        else
        {
            Log(LogLevel.Ok, "LAUNCHER_FOUND", launch.Message);
            if (running.Count == 0)
            {
                if (settings.Target.Confirmed) Step(1, StepStatus.Verified, "TARGET_CONFIRMED", $"Destino confirmado: {settings.Target.Endpoint}.", LogLevel.Ok);
                else Step(1, StepStatus.Warning, "TARGET_UNVERIFIED", $"Destino {settings.Target.Endpoint} é o padrão do código e ainda não foi confirmado. Nenhuma sonda será enviada.", LogLevel.Warn);
            }
        }
        cancel.ThrowIfCancellationRequested();

        // 02 — rede (somente leitura)
        CheckNetwork(out var snapshot);
        cancel.ThrowIfCancellationRequested();

        // 03 — perfil escolhido
        var active = await CheckProfileAsync(snapshot);
        await QuickProbeAsync(active);

        // 04 — restauração
        var pending = s.RecoveryStore.LoadPending(out var unreadable).Where(j => j.SessionId != request.SessionId).ToList();
        var canChange = pending.Count == 0 && unreadable.Count == 0;
        if (!canChange) Step(4, StepStatus.Warning, "RECOVERY_PENDING", "Há restauração pendente de uma sessão anterior. Nenhuma alteração nova será feita.", LogLevel.Warn);
        else if (settings.Priority != GamePriority.Normal) Step(4, StepStatus.Verified, "RESTORE_READY", $"Prioridade {PriorityText()} será registrada antes de aplicar e restaurada no fim.", LogLevel.Ok);
        else Step(4, StepStatus.NotApplicable, "NO_CHANGES", "Nenhuma alteração prevista. Não há o que restaurar.");

        if (!launch.Ok) return Stop(LauncherState.NeedsInput, SessionOutcome.NeedsInput);
        Move(LauncherState.Ready);
        Log(LogLevel.Ok, "PREFLIGHT_DONE", "Verificação concluída.");
        if (request.Mode == SessionMode.Preflight) return SessionOutcome.PreflightReady;

        // Abertura do launcher oficial
        var changes = canChange && settings.Priority != GamePriority.Normal;
        if (!request.LaunchPreApproved || changes)
        {
            Move(LauncherState.AwaitingConsent);
            var body = $"Launcher: {settings.Launcher!.Label ?? settings.Launcher.Location}\nConexão: {active}\n"
                + (changes ? $"Alteração: prioridade do jogo {PriorityText()}. Pode prejudicar áudio e outros programas; não reduz o ping." : "Alterações no PC: nenhuma.");
            if (await AskAsync("launch", "Abrir o launcher oficial?", body, new("launch", "Abrir launcher oficial", true), new("cancel", "Cancelar")) != "launch")
                throw new OperationCanceledException();
        }
        cancel.ThrowIfCancellationRequested();
        Move(LauncherState.ReadyToLaunch);

        running = s.Discovery.FindGameProcesses(settings.GameProcess);
        if (running.Count > 0)
        {
            Log(LogLevel.Warn, "GAME_OPENED_MEANWHILE", "O jogo foi aberto por fora durante a preparação. O RQ só vai acompanhar.");
            Move(LauncherState.InGame);
            await ObserveAsync(running, allowChanges: false);
            Move(LauncherState.Ending);
            return SessionOutcome.ObservedOnly;
        }

        Move(LauncherState.LaunchingOfficial);
        Log(LogLevel.Info, "LAUNCHING", "Abrindo o launcher oficial...");
        var result = s.Launcher.Launch(settings.Launcher!);
        if (result.Status != LaunchStatus.Started)
        {
            Log(LogLevel.Error, "LAUNCH_FAILED", result.Message);
            Move(LauncherState.WaitingForGame); Move(LauncherState.Ending);
            return result.Status == LaunchStatus.CancelledByUser ? SessionOutcome.Cancelled : SessionOutcome.LaunchFailed;
        }
        Log(LogLevel.Ok, "LAUNCHED", result.Message);
        Move(LauncherState.WaitingForGame);
        Log(LogLevel.Info, "WAIT_GAME", $"Aguardando {settings.GameProcess.Name} por até {settings.GameWaitTimeoutSeconds / 60.0:0.#} min.");

        var found = await WaitForGameAsync();
        if (found.Count == 0)
        {
            Move(LauncherState.Ending);
            if (end.IsCancellationRequested || cancel.IsCancellationRequested)
            {
                Log(LogLevel.Info, "WATCH_ENDED", "Acompanhamento encerrado. O launcher oficial continua aberto.");
                return SessionOutcome.Cancelled;
            }
            Log(LogLevel.Warn, "GAME_NOT_DETECTED", "O launcher foi aberto, mas o jogo não foi detectado no tempo esperado.");
            return SessionOutcome.GameNotDetected;
        }
        Move(LauncherState.InGame);
        await ObserveAsync(found, changes);
        Move(LauncherState.Ending);
        return SessionOutcome.Played;
    }

    SessionOutcome Stop(LauncherState state, SessionOutcome outcome) { Move(state); return outcome; }

    void CheckNetwork(out NetworkSnapshot snapshot)
    {
        Step(2, StepStatus.Running, "NET_CHECK", "Consultando a interface e a rota escolhida pelo Windows...");
        snapshot = s.Network.Capture(IPAddress.Parse(settings.Target.Ip));
        report = report with
        {
            Network = new(snapshot.ConnectionLabel, snapshot.Effective?.Name, snapshot.Effective?.Class.ToString(), snapshot.Route?.Prefix,
                snapshot.Route?.NextHop, snapshot.Route?.SourceAddress, profile.Label, null)
        };
        var wg = s.WireGuard.Inspect(snapshot, profile.TunnelName);
        Log(LogLevel.Info, "WIREGUARD", wg.Message);
        if (snapshot.Route is null) Step(2, StepStatus.Failed, "NO_ROUTE", "O Windows não tem rota até o destino. Verifique a internet.", LogLevel.Error);
        else if (snapshot.Effective?.Class == InterfaceClass.Physical && !snapshot.ActiveVpns.Any())
            Step(2, StepStatus.Verified, "ROUTE_OK", $"{snapshot.ConnectionLabel}: {snapshot.Effective.Name}.", LogLevel.Ok);
        else Step(2, StepStatus.Warning, "ROUTE_NOT_DIRECT", $"{snapshot.ConnectionLabel}: {snapshot.Effective?.Name ?? "interface não identificada"}. O RQ não altera VPN de terceiros.", LogLevel.Warn);
    }

    /// <summary>Confere se a conexão escolhida está em uso. Retorna o rótulo do que está em uso de fato.</summary>
    async Task<string> CheckProfileAsync(NetworkSnapshot snapshot)
    {
        Step(3, StepStatus.Running, "PROFILE_CHECK", $"Conferindo o perfil: {profile.Label}.");
        while (true)
        {
            switch (profile.Kind)
            {
                case ProfileKind.Current:
                    Step(3, StepStatus.Verified, "PROFILE_CURRENT", $"{snapshot.ConnectionLabel}. Nenhuma mudança de rede.", LogLevel.Ok);
                    return snapshot.ConnectionLabel;
                case ProfileKind.OtherNetwork:
                    Step(3, StepStatus.Warning, "PROFILE_OTHER_NET", $"Rede em uso: {snapshot.Effective?.Name ?? "não identificada"}. Confira se é a rede de \"{profile.Label}\".", LogLevel.Warn);
                    return $"{profile.Label} ({snapshot.Effective?.Name ?? "não identificada"})";
                case ProfileKind.ExternalService:
                    Step(3, StepStatus.Warning, "PROFILE_EXTERNAL", "Rota não verificável por esta sonda: o serviço externo pode desviar só o jogo.", LogLevel.Warn);
                    return $"{profile.Label} (não verificável)";
            }
            var wg = s.WireGuard.Inspect(snapshot, profile.TunnelName);
            if (wg.State == WireGuardState.Verified)
            {
                Step(3, StepStatus.Verified, "PROFILE_VERIFIED", $"O túnel \"{profile.TunnelName}\" está na rota do destino.", LogLevel.Ok);
                report = report with { Network = report.Network! with { ProfileState = wg.State.ToString() } };
                return profile.Label;
            }
            Step(3, StepStatus.Warning, "PROFILE_NOT_ACTIVE", wg.Message, LogLevel.Warn);
            Move(LauncherState.NeedsInput);
            var answer = await AskAsync("profile", $"\"{profile.Label}\" não está em uso",
                $"{wg.Message}\nAtive o túnel no cliente oficial do WireGuard e verifique de novo, ou siga com a conexão atual. O RQ não ativa a VPN por você.",
                new("recheck", "Verificar de novo", true), new("current", "Usar conexão atual"), new("cancel", "Cancelar"));
            if (answer == "cancel") throw new OperationCanceledException();
            Move(LauncherState.Checking);
            snapshot = s.Network.Capture(IPAddress.Parse(settings.Target.Ip));
            if (answer == "current")
            {
                Step(3, StepStatus.Warning, "PROFILE_FALLBACK", $"Você escolheu seguir com: {snapshot.ConnectionLabel}.", LogLevel.Warn);
                report = report with { Network = report.Network! with { Label = snapshot.ConnectionLabel, Profile = snapshot.ConnectionLabel } };
                return snapshot.ConnectionLabel;
            }
        }
    }

    async Task QuickProbeAsync(string label)
    {
        if (!settings.Target.Confirmed || !settings.ActiveProbesAllowed)
        {
            Log(LogLevel.Info, "PROBE_SKIPPED", settings.Target.Confirmed ? "Medição TCP desativada nas configurações." : "Medição indisponível até você confirmar o destino.");
            return;
        }
        if (!IpTools.TryParseTarget(settings.Target.Ip, settings.Target.Port, out var target)) return;
        Log(LogLevel.Info, "PROBE_START", $"Medição rápida: {QuickProbeCount} conexões TCP a {settings.Target.Endpoint}.");
        var started = s.Clock.UtcNow;
        var samples = new List<ProbeSample>();
        for (var i = 0; i < QuickProbeCount; i++)
        {
            samples.Add(await s.Probe.ProbeAsync(target, TimeSpan.FromSeconds(settings.Compare.TimeoutSeconds), cancel));
            cancel.ThrowIfCancellationRequested();
            Emit(new() { Kind = EventKind.Metrics, Code = "METRICS", Metrics = LatencyStats.From(samples) });
            if (samples.Count >= 3 && samples.TakeLast(3).All(x => !x.IsSuccess)) break;
            if (i < QuickProbeCount - 1) await s.Clock.Delay(PollInterval, cancel);
        }
        var m = LatencyStats.From(samples);
        report = report with { Scenarios = [.. report.Scenarios, new(Guid.NewGuid(), "Pré-verificação", "tcp-connect", label, started, s.Clock.UtcNow, true, m, samples)] };
        if (m.Succeeded == 0) Log(LogLevel.Warn, "PROBE_FAILED", "O destino não aceitou conexão TCP. O jogo ainda pode funcionar.");
        else Log(LogLevel.Ok, "PROBE_DONE", $"Conexão TCP: média {ReportFormatter.Ms(m.AverageMs)}, falhas {ReportFormatter.Percent(m.FailurePercent)} (preliminar, {m.Attempted} tentativas).");
    }

    async Task<IReadOnlyList<GameProcessInfo>> WaitForGameAsync()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, end);
        var deadline = s.Clock.UtcNow.AddSeconds(settings.GameWaitTimeoutSeconds);
        while (s.Clock.UtcNow < deadline && !stop.IsCancellationRequested)
        {
            var found = s.Discovery.FindGameProcesses(settings.GameProcess);
            if (found.Count > 0) return found;
            try { await s.Clock.Delay(PollInterval, stop.Token); } catch (OperationCanceledException) { break; }
        }
        return [];
    }

    /// <summary>Acompanhamento passivo: lê processos, rota e conexões. Não envia nada ao servidor.</summary>
    async Task ObserveAsync(IReadOnlyList<GameProcessInfo> found, bool allowChanges)
    {
        var first = found[0];
        Log(LogLevel.Ok, "GAME_DETECTED", $"{first.Name} detectado (PID {first.ProcessId}). Acompanhando em modo somente leitura.");
        if (!first.PathVerified) Log(LogLevel.Info, "PATH_UNVERIFIED", "O caminho do processo não foi conferido. Informe o executável do jogo nas configurações para identificá-lo com certeza.");
        report = report with { Game = report.Game! with { State = "detectado", PathVerified = first.PathVerified, DetectedAtUtc = s.Clock.UtcNow } };
        s.Store.SaveReport(report);
        if (allowChanges) ApplyPriority(first);

        var destination = IPAddress.Parse(settings.Target.Ip);
        var fingerprint = s.Network.Capture(destination).Fingerprint;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel, end);
        var missing = 0;
        for (var tick = 0; ; tick++)
        {
            var now = s.Discovery.FindGameProcesses(settings.GameProcess);
            missing = now.Count == 0 ? missing + 1 : 0;
            if (missing >= PollsToConfirmExit)
            {
                Log(LogLevel.Ok, "GAME_EXITED", "O jogo foi fechado.");
                report = report with { Game = report.Game! with { State = "encerrado", EndedAtUtc = s.Clock.UtcNow } };
                return;
            }
            if (tick % NetworkCheckEvery == 0 && now.Count > 0)
            {
                foreach (var c in EndpointSelector.Rank(s.Connections.GetConnections(), now.Select(p => p.ProcessId).ToHashSet(), settings.Target))
                {
                    if (endpoints.Any(e => e.Ip == c.Ip && e.Port == c.Port)) continue;
                    endpoints.Add(c);
                    Emit(new() { Kind = EventKind.Endpoint, Code = "ENDPOINT_SEEN", Endpoint = c, Message = $"Conexão observada: {c.Text}. {c.Reason}." });
                }
                var current = s.Network.Capture(destination).Fingerprint;
                if (current != fingerprint)
                {
                    fingerprint = current;
                    Log(LogLevel.Warn, "NETWORK_CHANGED", "A rota da rede mudou durante o jogo. O RQ não troca de conexão com o jogo aberto.");
                }
            }
            try { await s.Clock.Delay(PollInterval, stop.Token); }
            catch (OperationCanceledException)
            {
                Log(LogLevel.Info, "WATCH_ENDED", "Acompanhamento encerrado a seu pedido. O jogo continua aberto.");
                report = report with { Game = report.Game! with { State = "em execução ao encerrar o acompanhamento" } };
                return;
            }
        }
    }

    void ApplyPriority(GameProcessInfo p)
    {
        if (!p.PathVerified)
        {
            Log(LogLevel.Warn, "PRIORITY_SKIPPED", "Prioridade não alterada: o caminho do processo do jogo não foi confirmado.");
            return;
        }
        try
        {
            changesMade = true;
            var e = s.Recovery.Apply(request.SessionId, PriorityResource.Type, PriorityResource.Id(p), settings.Priority.ToString(), $"Prioridade de {p.Name}: {PriorityText()}");
            if (e.Status == ChangeStatus.Applied) Log(LogLevel.Ok, "PRIORITY_APPLIED", $"Prioridade do jogo: {PriorityText()}.");
            else Log(LogLevel.Warn, "PRIORITY_DENIED", "O Windows não permitiu mudar a prioridade. O jogo segue normal. " + e.Error);
        }
        catch (Exception e) { Log(LogLevel.Warn, "PRIORITY_DENIED", "Prioridade não alterada: " + Sanitizer.Describe(e)); }
    }

    SessionReport Finish(SessionOutcome outcome)
    {
        if (changesMade)
        {
            Move(LauncherState.Restoring);
            var r = s.Recovery.Rollback(request.SessionId);
            var journal = s.RecoveryStore.Load(request.SessionId);
            report = report with { Changes = [.. (journal?.Entries ?? []).Select(e => new ReportChange(e.Description, e.Status, e.Error))] };
            if (r.IsClean) Log(LogLevel.Ok, "RESTORED", r.Gone > 0 && r.Restored == 0 ? "O jogo já fechou; a prioridade deixou de existir com ele." : "Alterações do RQ restauradas e conferidas.");
            else
            {
                Log(LogLevel.Error, "RESTORE_PENDING", "A restauração não foi confirmada. Use \"Restaurar alterações do RQ\".");
                outcome = SessionOutcome.RecoveryPending;
            }
        }
        report = report with { EndedAtUtc = s.Clock.UtcNow, Outcome = outcome, Warnings = [.. warnings], ObservedEndpoints = [.. endpoints] };
        string? path = null;
        try
        {
            s.Store.SaveReport(report);
            if (settings.AutoExportReport && request.Mode == SessionMode.Play && outcome is SessionOutcome.Played or SessionOutcome.ObservedOnly)
            {
                path = s.Store.Export(report, settings);
                Log(LogLevel.Ok, "REPORT_SAVED", "Relatório salvo na pasta de relatórios.");
            }
        }
        catch (Exception e) { Log(LogLevel.Error, "REPORT_FAILED", "O relatório não foi salvo: " + Sanitizer.Describe(e)); }
        Move(outcome == SessionOutcome.RecoveryPending ? LauncherState.RecoveryRequired : LauncherState.Completed);
        Emit(new()
        {
            Kind = EventKind.Completed, Code = "SESSION_END", Outcome = outcome, ReportPath = path, Message = ReportFormatter.OutcomeText(outcome) + ".",
            Level = ExitCode(outcome) == ExitCodes.Completed ? LogLevel.Ok : LogLevel.Warn
        });
        return report;
    }

    public static int ExitCode(SessionOutcome o) => o switch
    {
        SessionOutcome.PreflightReady or SessionOutcome.Played or SessionOutcome.ObservedOnly => ExitCodes.Completed,
        SessionOutcome.Cancelled => ExitCodes.Cancelled,
        SessionOutcome.RecoveryPending => ExitCodes.RecoveryPending,
        SessionOutcome.Faulted => ExitCodes.Unexpected,
        _ => ExitCodes.VerificationFailed
    };

    string PriorityText() => settings.Priority == GamePriority.High ? "Alta (experimental)" : "Acima do normal";

    async Task<string> AskAsync(string kind, string title, string body, params ConsentOption[] options)
    {
        var r = new ConsentRequest(Guid.NewGuid(), kind, title, body, options);
        var pending = channel.AskAsync(r, cancel); // espera registrada antes de perguntar: a resposta pode ser imediata
        Emit(new() { Kind = EventKind.Consent, Code = "CONSENT", Consent = r, Message = $"Aguardando sua resposta na janela do RQ: {title}" });
        var answer = await pending;
        if (options.All(o => o.Id != answer)) answer = "cancel"; // resposta desconhecida nunca autoriza
        Log(LogLevel.Info, "CONSENT_ANSWER", $"Resposta: {options.FirstOrDefault(o => o.Id == answer)?.Label ?? "Cancelar"}.");
        return answer;
    }

    void Move(LauncherState next)
    {
        if (machine.State == next) return;
        machine.Move(next);
        Emit(new() { Kind = EventKind.State, Code = "STATE", State = next });
    }
    void Step(int n, StepStatus status, string code, string message, LogLevel level = LogLevel.Info)
    {
        if (level is LogLevel.Warn or LogLevel.Error) warnings.Add(message);
        Emit(new() { Kind = EventKind.Step, Step = n, StepStatus = status, Code = code, Message = message, Level = level });
    }
    void Log(LogLevel level, string code, string message)
    {
        if (level is LogLevel.Warn or LogLevel.Error) warnings.Add(message);
        Emit(new() { Kind = EventKind.Log, Code = code, Message = message, Level = level });
    }
    long seq;
    void Emit(SessionEvent e) => channel.Publish(e with { Seq = ++seq, SessionId = request.SessionId, AtUtc = s.Clock.UtcNow, Message = Sanitizer.CleanLine(e.Message) });
}
