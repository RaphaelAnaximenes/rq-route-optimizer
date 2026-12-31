using System.Diagnostics;
using RQ.Core;

namespace RQ.Windows;

/// <summary>Inicia o mesmo worker com CMD visível ou em modo discreto. Só o GUID da sessão vai na linha de comando.</summary>
public static class WorkerStarter
{
    public const string CliName = "RQRouteOptimizer.Cli.exe";
    public const string WrapperName = "RQ-Session.cmd";

    public static ProcessStartInfo Build(string appFolder, Guid session, bool showCmd, bool keepOpen)
    {
        if (session == Guid.Empty) throw new ArgumentException("Sessão inválida.", nameof(session));
        var folder = Path.GetFullPath(appFolder);
        var cli = Path.Combine(folder, CliName);
        var wrapper = Path.Combine(folder, WrapperName);
        // O cmd.exe expande %nome% mesmo entre aspas; nesse caso raro o worker abre no próprio console.
        if (showCmd && !wrapper.Contains('%'))
        {
            if (!File.Exists(wrapper)) throw new FileNotFoundException("Arquivo do RQ ausente. Reinstale o aplicativo.", WrapperName);
            return new(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                // /d ignora AutoRun; /s torna previsível a remoção das aspas externas.
                Arguments = $"/d /s {(keepOpen ? "/k" : "/c")} \"\"{wrapper}\" {session:D}\"",
                UseShellExecute = false, CreateNoWindow = false, WorkingDirectory = folder
            };
        }
        var info = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = !showCmd, WorkingDirectory = folder };
        info.ArgumentList.Add("session"); info.ArgumentList.Add("--id"); info.ArgumentList.Add(session.ToString("D"));
        return info;
    }

    public static Process Start(string appFolder, Guid session, bool showCmd, bool keepOpen)
    {
        if (!File.Exists(Path.Combine(appFolder, CliName))) throw new FileNotFoundException("Arquivo do RQ ausente. Reinstale o aplicativo.", CliName);
        return Process.Start(Build(appFolder, session, showCmd, keepOpen)) ?? throw new InvalidOperationException("O Windows não iniciou o processo da sessão.");
    }
}
