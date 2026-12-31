using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using RQ.Core;
using RQ.Windows;

namespace RQ.App.ViewModels;

public sealed partial class MainViewModel
{
    const int MaxConsoleLines = 600;
    readonly Queue<string> console = new();
    SessionPipeServer? pipe; SessionReport? lastReport; Guid lastSession;
    bool sessionActive, preflightOk, autoScroll = true; LauncherState state = LauncherState.Idle; DialogVm? consent; SessionOutcome? outcome;

    public ICommand Primary { get; private set; } = null!;
    public ICommand PlayCurrent { get; private set; } = null!;
    public ICommand CancelSession { get; private set; } = null!;
    public ICommand Restore { get; private set; } = null!;
    public ICommand CopyConsole { get; private set; } = null!;
    public ICommand SaveReport { get; private set; } = null!;
    public ICommand OpenLogs { get; private set; } = null!;

    public event Action? CloseRequested;
    public bool SessionActive => sessionActive;
    public LauncherState State => state;
    public bool GamePhase => state is LauncherState.WaitingForGame or LauncherState.InGame;
    public bool AutoScroll { get => autoScroll; set => Set(ref autoScroll, value); }
    public string ConsoleText => string.Join('\n', console);
    public string TargetText => $"Destino: {settings.Target.StatusLabel} · processo {settings.GameProcess.Name}";
    public string PrimaryLabel => IsDemo ? "Indisponível na demonstração" : sessionActive ? (GamePhase ? "Encerrar acompanhamento" : "Preparando…") : preflightOk ? "Preparar e jogar" : "Executar pré-verificação";
    /// <summary>Explica por que uma ação está desabilitada.</summary>
    public string Hint => IsDemo ? "Feche esta janela para usar o RQ de verdade."
        : Comparing ? "Termine ou cancele a comparação para continuar."
        : sessionActive ? (GamePhase ? "Encerrar o acompanhamento não fecha o jogo." : "Você pode cancelar a qualquer momento.")
        : settings.Launcher is null ? "Escolha o launcher oficial para poder jogar."
        : preflightOk ? "Abre o launcher oficial depois da sua confirmação. Não altera o jogo." : "Só lê o estado do PC. Não abre o jogo nem altera a rede.";

    void InitSession()
    {
        Primary = new AsyncCommand(PrimaryAsync, OnError, () => IsLive && !Comparing && (!sessionActive || GamePhase));
        PlayCurrent = new AsyncCommand(async () => { if (settings.Launcher is null && !await SetupAsync()) return; SelectProfile(ConnectionProfile.CurrentId); await StartSessionAsync(SessionMode.Play, true); }, OnError, () => IsLive && !sessionActive && !Comparing);
        CancelSession = new AsyncCommand(async () => { Status = "Cancelando"; if (pipe is { } p) await p.SendAsync(WorkerCommandType.Cancel); }, OnError, () => sessionActive && !GamePhase);
        Restore = new AsyncCommand(RestoreAsync, OnError, () => IsLive && !sessionActive && !Comparing);
        CopyConsole = new RelayCommand(() => ui.Copy(ConsoleText));
        OpenLogs = new RelayCommand(() => { var f = lastSession != Guid.Empty ? host.Paths.Session(lastSession) : host.Paths.Root; Directory.CreateDirectory(f); ui.OpenFolder(f); }, () => IsLive);
        SaveReport = new AsyncCommand(() =>
        {
            var r = lastReport ?? host.Sessions.LoadHistory().FirstOrDefault()?.Report ?? throw new InvalidOperationException("Ainda não há sessão para exportar.");
            var path = host.Sessions.Export(r, settings); AppendConsole("[ OK ] Relatório salvo: " + Path.GetFileName(path)); ui.OpenFolder(Path.GetDirectoryName(path)!); return Task.CompletedTask;
        }, OnError, () => IsLive);
    }

    /// <summary>Atalho "Jogar com RQ" com o RQ já aberto. Não cria uma segunda sessão.</summary>
    public void RequestPlay()
    {
        if (sessionActive || Comparing || HasOverlay || IsDemo) { AppendConsole("[INFO] O pedido de jogar foi ignorado: já há uma ação em andamento."); return; }
        preflightOk = settings.Launcher is not null; RaiseSession(); Primary.Execute(null);
    }

    async Task PrimaryAsync()
    {
        if (sessionActive) { if (pipe is { } p) await p.SendAsync(WorkerCommandType.EndSession); return; }
        if (settings.Launcher is null && !await SetupAsync()) return;
        await StartSessionAsync(preflightOk ? SessionMode.Play : SessionMode.Preflight, false);
    }

    public void AppendConsole(string line)
    {
        console.Enqueue(Sanitizer.CleanLine(line));
        while (console.Count > MaxConsoleLines) console.Dequeue();
        Raise(nameof(ConsoleText));
    }

    void RaiseSession()
    {
        foreach (var n in new[] { nameof(SessionActive), nameof(State), nameof(GamePhase), nameof(PrimaryLabel), nameof(Hint), nameof(ModeTag) }) Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    async Task StartSessionAsync(SessionMode mode, bool preApproved)
    {
        if (sessionActive || Comparing) return;
        if (SessionLock.IsHeld(host.Paths)) { Status = "Já existe uma sessão em andamento."; return; }
        sessionActive = true; outcome = null; state = LauncherState.Checking; lastReport = null; foreach (var s in Steps) s.Reset(); RaiseSession();
        var request = new SessionRequest(AppInfo.SchemaVersion, Guid.NewGuid(), mode, SelectedProfile.Id, preApproved, host.Clock.UtcNow);
        lastSession = request.SessionId;
        Process? worker = null;
        try
        {
            host.Sessions.SaveRequest(request);
            await using var server = new SessionPipeServer(request.SessionId);
            server.EventReceived += e => ui.Post(() => OnEvent(server, e));
            pipe = server;
            AppendConsole($"[RQ] Sessão {request.SessionId.ToString()[..8]}{(settings.ShowCmd ? ", CMD aberto" : ", modo discreto")}.");
            worker = WorkerStarter.Start(appFolder, request.SessionId, settings.ShowCmd, settings.KeepCmdOpen);
            await server.RunAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            // Os eventos já lidos ainda podem estar na fila da interface.
            var drained = new TaskCompletionSource(); ui.Post(() => drained.SetResult()); await drained.Task;
        }
        catch (Exception e) when (e is not OperationCanceledException) { OnError(e); }
        finally
        {
            worker?.Dispose(); pipe = null; consent?.Dismiss(); sessionActive = false;
            if (outcome is null) { state = LauncherState.Faulted; if (!Status.StartsWith("Falhou")) Status = "A sessão foi interrompida"; AppendConsole("[AVISO] A janela da sessão fechou antes do fim. O jogo não foi encerrado pelo RQ."); }
            RaiseSession(); RebuildProfiles(); LoadHistory();
        }
        if (outcome is null) await CheckInterruptedAsync();
        await RefreshEnvironmentAsync();
    }

    void OnEvent(SessionPipeServer server, SessionEvent e)
    {
        if (e.Message.Length > 0) AppendConsole(e.ConsoleLine());
        switch (e.Kind)
        {
            case EventKind.Step when e.Step is >= 1 and <= 4 && e.StepStatus is { } st: Steps[e.Step.Value - 1].Update(st, e.Message); break;
            case EventKind.State when e.State is { } s: state = s; Status = LauncherStateMachine.Text(s); RaiseSession(); break;
            case EventKind.Metrics when e.Metrics is not null: Metrics = e.Metrics; MetricsNote = "Medição preliminar desta sessão"; break;
            case EventKind.Endpoint when e.Endpoint is { } c: AddEndpoint(c); break;
            case EventKind.Consent when e.Consent is { } c: _ = AnswerAsync(server, c); break;
            case EventKind.Completed:
                outcome = e.Outcome; Status = ReportFormatter.OutcomeText(e.Outcome);
                if (e.Outcome == SessionOutcome.PreflightReady) preflightOk = true;
                if (e.Outcome is SessionOutcome.NeedsInput or SessionOutcome.Cancelled)
                    foreach (var x in Steps.Where(x => x.Status is StepStatus.Running or StepStatus.Pending)) x.Update(StepStatus.Cancelled, null);
                break;
        }
    }

    async Task AnswerAsync(SessionPipeServer server, ConsentRequest c)
    {
        WindowRequested?.Invoke();
        var d = consent = new DialogVm(c.Title, c.Body, c.Options); Push(d);
        string answer;
        try { answer = await d.Answer; } finally { Pop(d); if (consent == d) consent = null; }
        await server.SendAsync(WorkerCommandType.Answer, c.Id, answer);
    }
    /// <summary>A janela precisa aparecer para o usuário responder.</summary>
    public event Action? WindowRequested;

    async Task CheckInterruptedAsync()
    {
        foreach (var r in host.Sessions.FindInterrupted())
        {
            host.Sessions.MarkInterrupted(r);
            AppendConsole($"[AVISO] A sessão de {r.StartedAtUtc.ToLocalTime():dd/MM HH:mm} foi interrompida antes do fim.");
        }
        var pending = host.RecoveryStore.LoadPending(out var bad);
        if (bad.Count > 0) AppendConsole($"[AVISO] {bad.Count} registro(s) de restauração ilegível(is) foram preservados. Novas alterações ficam bloqueadas.");
        if (pending.Count > 0) await RestoreAsync();
    }

    async Task RestoreAsync()
    {
        var pending = host.RecoveryStore.LoadPending(out var bad);
        if (pending.Count == 0)
        {
            Status = bad.Count > 0 ? "Há registros de restauração ilegíveis" : "Nada a restaurar: o RQ não tem alterações pendentes";
            AppendConsole(bad.Count > 0 ? "[AVISO] Registros ilegíveis foram preservados na pasta recovery." : "[ OK ] Nenhuma alteração do RQ pendente.");
            return;
        }
        var items = pending.SelectMany(j => j.Entries.Where(e => e.IsPending)).Select(e => "• " + e.Description);
        if (await AskAsync("Restaurar alterações do RQ?", "Uma sessão anterior não terminou a restauração:\n" + string.Join('\n', items) + "\nSó estes itens serão revertidos. Mudanças feitas por outros programas são mantidas.",
            new("restore", "Restaurar agora", true), new("cancel", "Deixar para depois")) != "restore") { Status = "Restauração pendente"; return; }
        var results = await Task.Run(() => pending.Select(j => host.Recovery.Rollback(j.SessionId)).ToList());
        var clean = results.All(r => r.IsClean);
        Status = clean ? "Restauração concluída e conferida" : "Restauração incompleta";
        AppendConsole(clean ? "[ OK ] Alterações do RQ restauradas e conferidas." : $"[AVISO] Restauração incompleta: {results.Sum(r => r.Conflicts)} conflito(s) e {results.Sum(r => r.Failed)} falha(s). Nada de terceiros foi sobrescrito.");
    }

    /// <summary>Retorna true se a janela pode fechar agora. Com sessão ativa, o usuário decide.</summary>
    public async Task<CloseDecision> DecideCloseAsync()
    {
        if (Comparing) { CancelCompare.Execute(null); return CloseDecision.Close; }
        if (!sessionActive) return CloseDecision.Close;
        if (!GamePhase) { if (pipe is { } p) await p.SendAsync(WorkerCommandType.Cancel); return CloseDecision.Close; }
        switch (await AskAsync("Há uma sessão em andamento", "O jogo continua aberto nos dois casos.", new("tray", "Manter na bandeja", true), new("end", "Encerrar acompanhamento e sair"), new("cancel", "Voltar")))
        {
            case "tray": return CloseDecision.HideToTray;
            case "end": if (pipe is { } p) await p.SendAsync(WorkerCommandType.EndSession); return CloseDecision.Close;
            default: return CloseDecision.Stay;
        }
    }
    public void RequestClose() => CloseRequested?.Invoke();
}

public enum CloseDecision { Close, HideToTray, Stay }
