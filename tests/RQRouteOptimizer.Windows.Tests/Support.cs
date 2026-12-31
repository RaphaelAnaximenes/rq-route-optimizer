using RQ.Core;
using RQ.Windows;

namespace RQ.Windows.Tests;

/// <summary>Pasta temporária própria, com espaço, acento e símbolos no nome.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RQ Testes ção & (x86)", Guid.NewGuid().ToString("N")[..8]);
    public TempFolder() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        for (var i = 0; i < 20; i++)
            try { Directory.Delete(Path, true); return; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
    }
}

static class Env
{
    public static readonly string Output = AppContext.BaseDirectory;
    public static readonly string DotnetRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
    public const string Config =
#if DEBUG
        "Debug";
#else
        "Release";
#endif
    static readonly string Repo = FindRepo();
    public static string Repository => Repo;
    static string FindRepo()
    {
        var d = new DirectoryInfo(Output);
        while (d is not null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "RQRouteOptimizer.slnx"))) d = d.Parent;
        return d!.FullName;
    }
    public static string CliOutput => System.IO.Path.Combine(Repo, "src", "RQRouteOptimizer.Cli", "bin", Config, "net10.0-windows");
    public static string MockOutput => System.IO.Path.Combine(Repo, "tests", "MockGame", "bin", Config, "net10.0");

    public static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = System.IO.Path.Combine(to, System.IO.Path.GetRelativePath(from, f));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            System.IO.File.Copy(f, target, true);
        }
    }

    /// <summary>Monta "Launcher Fictício.exe" e "rqmock.exe". O nome do jogo real nunca é usado.</summary>
    public static (string Launcher, string Game) Mock(string folder, int startMs, int runMs, bool opensGame = true)
    {
        Copy(MockOutput, folder);
        var launcher = System.IO.Path.Combine(folder, "Launcher Fictício.exe"); var game = System.IO.Path.Combine(folder, "rqmock.exe");
        System.IO.File.Copy(System.IO.Path.Combine(folder, "MockGame.exe"), launcher, true);
        System.IO.File.Copy(System.IO.Path.Combine(folder, "MockGame.exe"), game, true);
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "mock.txt"), $"{startMs};{runMs};{(opensGame ? 1 : 0)}");
        return (launcher, game);
    }
    public static GameLaunchTarget Target(string path) => GameLaunchTarget.TryCreate(path, DateTimeOffset.UtcNow, out var t, out var e) ? t! : throw new Exception(e);
}
