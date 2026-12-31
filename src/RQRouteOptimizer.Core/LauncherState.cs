namespace RQ.Core;

public enum LauncherState
{
    Idle, Checking, Ready, NeedsInput, Blocked, AwaitingConsent, ReadyToLaunch, LaunchingOfficial, WaitingForGame,
    InGame, Ending, Restoring, Completed, Cancelling, Faulted, RecoveryRequired
}

public enum StepStatus { Pending, Running, Verified, Warning, Failed, Cancelled, NotApplicable }

public static class StepLabels
{
    public static string Text(StepStatus s) => s switch
    {
        StepStatus.Pending => "Pendente",
        StepStatus.Running => "Em andamento",
        StepStatus.Verified => "OK verificado",
        StepStatus.Warning => "Atenção",
        StepStatus.Failed => "Falhou",
        StepStatus.Cancelled => "Cancelado",
        _ => "Não aplicável"
    };
}

public sealed class LauncherStateMachine
{
    static readonly Dictionary<LauncherState, LauncherState[]> Allowed = new()
    {
        [LauncherState.Idle] = [LauncherState.Checking],
        [LauncherState.Checking] = [LauncherState.Ready, LauncherState.NeedsInput, LauncherState.Blocked, LauncherState.InGame],
        [LauncherState.NeedsInput] = [LauncherState.Checking, LauncherState.Ready, LauncherState.Completed],
        [LauncherState.Blocked] = [LauncherState.Completed],
        [LauncherState.Ready] = [LauncherState.AwaitingConsent, LauncherState.ReadyToLaunch, LauncherState.Completed],
        [LauncherState.AwaitingConsent] = [LauncherState.ReadyToLaunch, LauncherState.Completed],
        [LauncherState.ReadyToLaunch] = [LauncherState.LaunchingOfficial, LauncherState.InGame],
        [LauncherState.LaunchingOfficial] = [LauncherState.WaitingForGame],
        [LauncherState.WaitingForGame] = [LauncherState.InGame, LauncherState.Ending],
        [LauncherState.InGame] = [LauncherState.Ending],
        [LauncherState.Ending] = [LauncherState.Restoring, LauncherState.Completed],
        [LauncherState.Restoring] = [LauncherState.Completed, LauncherState.RecoveryRequired],
        [LauncherState.Cancelling] = [LauncherState.Restoring, LauncherState.Completed],
        [LauncherState.Faulted] = [LauncherState.Restoring, LauncherState.Completed, LauncherState.RecoveryRequired],
        [LauncherState.Completed] = [LauncherState.Idle],
        [LauncherState.RecoveryRequired] = [LauncherState.Restoring, LauncherState.Idle]
    };
    static readonly LauncherState[] Terminal = [LauncherState.Completed, LauncherState.RecoveryRequired, LauncherState.Idle];

    public LauncherState State { get; private set; } = LauncherState.Idle;

    public bool CanMove(LauncherState next) => Allowed[State].Contains(next)
        || (next is LauncherState.Cancelling or LauncherState.Faulted && !Terminal.Contains(State) && State != next);

    public void Move(LauncherState next)
    {
        if (!CanMove(next)) throw new InvalidOperationException($"Transição inválida: {State} → {next}.");
        State = next;
    }

    public static string Text(LauncherState s) => s switch
    {
        LauncherState.Idle => "Aguardando pré-verificação",
        LauncherState.Checking => "Verificando jogo, destino e rede",
        LauncherState.Ready => "Pré-verificação concluída",
        LauncherState.NeedsInput => "Falta uma informação sua",
        LauncherState.Blocked => "Não é possível continuar",
        LauncherState.AwaitingConsent => "Aguardando sua confirmação",
        LauncherState.ReadyToLaunch => "Pronto para abrir o launcher oficial",
        LauncherState.LaunchingOfficial => "Abrindo o launcher oficial",
        LauncherState.WaitingForGame => "Launcher aberto; aguardando o jogo",
        LauncherState.InGame => "Jogo em execução; acompanhamento somente leitura",
        LauncherState.Ending => "Encerrando a sessão",
        LauncherState.Restoring => "Restaurando alterações do RQ",
        LauncherState.Completed => "Sessão encerrada",
        LauncherState.Cancelling => "Cancelando",
        LauncherState.Faulted => "Ocorreu um erro",
        _ => "Restauração pendente"
    };
}
