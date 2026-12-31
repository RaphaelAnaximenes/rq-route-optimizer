using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RQ.Core;
using RQ.Windows;

Console.OutputEncoding = new UTF8Encoding(false);
try { return await RqCli.RunAsync(args); }
catch (Exception e)
{
    Console.Error.WriteLine("[ERRO] " + Sanitizer.Describe(e));
    return ExitCodes.Unexpected;
}

static class RqCli
{
    const string Help = """
        RQ Route Optimizer — linha de comando

        Uso:
          RQRouteOptimizer.Cli.exe session --id <GUID>
              Executa uma sessão criada pela interface.
          RQRouteOptimizer.Cli.exe diagnostics --read-only --output <pasta> [--support]
              Grava um diagnóstico sem alterar nada. --support oculta IPs e nome de usuário.
          RQRouteOptimizer.Cli.exe recover --session <GUID> [--yes]
              Restaura alterações registradas pelo RQ nessa sessão.
          RQRouteOptimizer.Cli.exe recover --check
              Só verifica: 0 nada pendente, 4 sessão em andamento, 5 restauração pendente.
          RQRouteOptimizer.Cli.exe recover --all [--yes]
              Restaura todas as sessões com pendências.
          RQRouteOptimizer.Cli.exe --help | --version

        Códigos de saída:
          0 concluído   2 entrada inválida   3 cancelado   4 verificação falhou ou inconclusiva
          5 restauração pendente   6 autorização administrativa negada   7 erro inesperado
        """;

    public static Task<int> RunAsync(string[] a) => a switch
    {
        ["--help"] or ["-h"] or ["/?"] => Print(Help),
        ["--version"] => Print(AppInfo.Version),
        ["session", "--id", var id] => TryGuid(id, out var g) ? SessionAsync(g) : Invalid("Identificador de sessão inválido."),
        ["diagnostics", "--read-only", "--output", var folder] => Task.FromResult(Diagnostics(folder, false)),
        ["diagnostics", "--read-only", "--output", var folder, "--support"] => Task.FromResult(Diagnostics(folder, true)),
        ["recover", "--session", var id] => TryGuid(id, out var g) ? Task.FromResult(Recover(g, false)) : Invalid("Identificador de sessão inválido."),
        ["recover", "--session", var id, "--yes"] => TryGuid(id, out var g) ? Task.FromResult(Recover(g, true)) : Invalid("Identificador de sessão inválido."),
        ["recover", "--check"] => Task.FromResult(RecoverAll(checkOnly: true, false)),
        ["recover", "--all"] => Task.FromResult(RecoverAll(false, false)),
        ["recover", "--all", "--yes"] => Task.FromResult(RecoverAll(false, true)),
        _ => Invalid("Comando não reconhecido. Use --help.")
    };

    static bool TryGuid(string s, out Guid g) => Guid.TryParseExact(s, "D", out g) && g != Guid.Empty;
    static Task<int> Print(string text) { Console.WriteLine(text); return Task.FromResult(ExitCodes.Completed); }
    static Task<int> Invalid(string text) { Console.Error.WriteLine("[ERRO] " + text); return Task.FromResult(ExitCodes.InvalidInput); }

    static async Task<int> SessionAsync(Guid id)
    {
        var host = new RqHost();
        if (host.Sessions.LoadRequest(id) is not { } request || request.SessionId != id || !request.IsUsable(DateTimeOffset.UtcNow) || host.Sessions.HasStarted(id))
            return await Invalid("Essa sessão não existe, expirou ou já foi usada. Abra pelo RQ Launcher.");
        using var single = SessionLock.TryAcquire(host.Paths);
        if (single is null)
        {
            Console.Error.WriteLine("[AVISO] Já existe uma sessão ou comparação em andamento.");
            return ExitCodes.VerificationFailed;
        }

        var settings = host.Settings.Load(out var warning);
        var profile = host.Settings.LoadProfiles(out _).FirstOrDefault(p => p.Id == request.ProfileId) ?? ConnectionProfile.Current;
        var folder = host.Paths.Session(id);
        using var console = Log(Path.Combine(folder, "console.log"));
        using var events = Log(Path.Combine(folder, "events.jsonl"));
        await using var pipe = new SessionPipeClient(id, e =>
        {
            events.WriteLine(JsonSerializer.Serialize(e, RqJson.Line));
            if (e.Message.Length == 0) return;
            console.WriteLine(e.LogLine());
            Write(e);
        });
        Console.WriteLine($"[RQ] Sessão {DateTime.Now:yyyy-MM-dd} / id {id.ToString()[..8]}");
        if (warning is not null) Console.WriteLine("[AVISO] " + warning);
        if (!await pipe.ConnectAsync(TimeSpan.FromSeconds(10)))
        {
            Console.Error.WriteLine("[AVISO] A janela do RQ não respondeu. Nada foi aberto nem alterado.");
            return ExitCodes.Cancelled;
        }

        using var done = new ManualResetEventSlim();
        void StopAll() { pipe.Cancel.Cancel(); pipe.End.Cancel(); }
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; StopAll(); };
        // Fechar a janela dá poucos segundos: tenta restaurar e gravar. Se não der, o journal cobre a próxima abertura.
        using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, _ => { StopAll(); done.Wait(TimeSpan.FromSeconds(4)); });
        try
        {
            var report = await new SessionOrchestrator(host.SessionServices, pipe, request, settings, profile).RunAsync(pipe.Cancel.Token, pipe.End.Token);
            if (pipe.Failure is { } f) console.WriteLine($"{DateTimeOffset.Now:yyyy-MM-ddTHH:mm:ss.fffzzz} Canal com a interface encerrado: {Sanitizer.Describe(f)}");
            return SessionOrchestrator.ExitCode(report.Outcome ?? SessionOutcome.Faulted);
        }
        finally { done.Set(); }
    }

    static StreamWriter Log(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
    }

    static void Write(SessionEvent e)
    {
        if (!Console.IsOutputRedirected)
            Console.ForegroundColor = e.Level switch { LogLevel.Ok => ConsoleColor.Green, LogLevel.Warn => ConsoleColor.Yellow, LogLevel.Error => ConsoleColor.Red, _ => ConsoleColor.Gray };
        Console.WriteLine(e.ConsoleLine());
        if (!Console.IsOutputRedirected) Console.ResetColor();
    }

    static int Diagnostics(string folder, bool support)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            Console.Error.WriteLine("[ERRO] Informe o caminho completo de uma pasta que já existe.");
            return ExitCodes.InvalidInput;
        }
        var text = DiagnosticsCollector.Collect(new RqHost());
        if (support) text = Sanitizer.ForSupport(text);
        var path = Path.Combine(folder, $"rq-diagnostico-{DateTime.Now:yyyyMMdd-HHmmss}{(support ? "-suporte" : "")}.txt");
        AtomicFile.Write(path, text);
        Console.WriteLine("[ OK ] Diagnóstico salvo: " + path);
        return ExitCodes.Completed;
    }

    static int RecoverAll(bool checkOnly, bool yes)
    {
        var host = new RqHost();
        // Sem dados não há o que verificar, e a consulta não cria a pasta.
        if (!Directory.Exists(host.Paths.Root)) { Console.WriteLine("[ OK ] Nada pendente."); return ExitCodes.Completed; }
        if (SessionLock.IsHeld(host.Paths)) { Console.Error.WriteLine("[AVISO] Há uma sessão em andamento."); return ExitCodes.VerificationFailed; }
        var pending = host.RecoveryStore.LoadPending(out var bad);
        Console.WriteLine($"[INFO] Pendências: {pending.Count}. Registros ilegíveis, preservados: {bad.Count}.");
        if (checkOnly) return pending.Count + bad.Count > 0 ? ExitCodes.RecoveryPending : ExitCodes.Completed;
        var worst = bad.Count > 0 ? ExitCodes.RecoveryPending : ExitCodes.Completed;
        foreach (var j in pending) worst = Math.Max(worst, Recover(j.SessionId, yes));
        return worst;
    }

    static int Recover(Guid id, bool yes)
    {
        var host = new RqHost();
        using var single = SessionLock.TryAcquire(host.Paths);
        if (single is null) { Console.Error.WriteLine("[AVISO] Encerre a sessão em andamento antes de restaurar."); return ExitCodes.VerificationFailed; }
        if (host.RecoveryStore.Load(id) is not { } journal) { Console.WriteLine("[INFO] Essa sessão não registrou alterações."); return ExitCodes.Completed; }
        foreach (var e in journal.Entries) Console.WriteLine($"[INFO] {e.Description}: {e.Status}");
        if (!journal.HasPending) { Console.WriteLine("[ OK ] Nada pendente."); return ExitCodes.Completed; }
        if (!yes)
        {
            Console.Write("Restaurar os itens pendentes? (s/N) ");
            if (!string.Equals(Console.ReadLine()?.Trim(), "s", StringComparison.OrdinalIgnoreCase)) return ExitCodes.Cancelled;
        }
        var r = host.Recovery.Rollback(id);
        Console.WriteLine(r.IsClean ? "[ OK ] Restauração concluída e conferida." : $"[AVISO] Pendências: {r.Conflicts} conflito(s), {r.Failed} falha(s). Nada de terceiros foi sobrescrito.");
        return r.IsClean ? ExitCodes.Completed : ExitCodes.RecoveryPending;
    }
}
