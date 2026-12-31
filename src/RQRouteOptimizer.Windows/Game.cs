using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using RQ.Core;

namespace RQ.Windows;

/// <param name="protocolRegistered">Só para testes; por padrão consulta o Registro, em leitura.</param>
public sealed class WindowsGameLauncher(Func<string, bool>? protocolRegistered = null) : IGameLauncher
{
    readonly Func<string, bool> registered = protocolRegistered ?? (scheme => { using var key = Registry.ClassesRoot.OpenSubKey(scheme); return key is not null; });
    public bool IsElevated => Environment.IsPrivilegedProcess;

    public LaunchValidation Validate(GameLaunchTarget? target)
    {
        if (target is null) return new(false, "Launcher oficial não configurado. Abra Configurações e escolha o arquivo.");
        if (!GameLaunchTarget.TryCreate(target.Location, target.ConfirmedAtUtc, out var checkedTarget, out var error)) return new(false, error);
        if (checkedTarget!.Kind == LaunchTargetKind.SteamUri)
            return registered("steam") ? new(true, "Abertura oficial pela Steam configurada.") : new(false, "A Steam não está instalada neste usuário do Windows.");
        if (checkedTarget.Kind == LaunchTargetKind.BaseUri)
            return registered("B.A.S.E.") ? new(true, "Abertura oficial pelo B.A.S.E. configurada.") : new(false, "O launcher B.A.S.E. não está instalado neste usuário do Windows.");
        if (!File.Exists(checkedTarget.Location)) return new(false, "O launcher oficial não está mais nesse caminho. Escolha o arquivo de novo em Configurações.");
        if (Path.GetFileName(checkedTarget.Location).StartsWith("RQRouteOptimizer", StringComparison.OrdinalIgnoreCase))
            return new(false, "Esse arquivo é o próprio RQ. Escolha o launcher oficial do jogo.");
        var version = checkedTarget.Kind == LaunchTargetKind.Executable ? FileVersionInfo.GetVersionInfo(checkedTarget.Location) : null;
        return new(true, $"Launcher oficial localizado: {Path.GetFileName(checkedTarget.Location)}.", version?.FileVersion, version?.CompanyName);
    }

    public LaunchResult Launch(GameLaunchTarget target)
    {
        if (IsElevated) return new(LaunchStatus.Failed, "O RQ está como administrador; o jogo não será aberto com esse privilégio.");
        var v = Validate(target);
        if (!v.Ok) return new(LaunchStatus.Failed, v.Message);
        try
        {
            // Shell do Windows: respeita atalhos, a Steam e o UAC próprio do launcher. Sem argumentos.
            var info = new ProcessStartInfo(target.Location) { UseShellExecute = true };
            if (target.Kind == LaunchTargetKind.Executable) info.WorkingDirectory = Path.GetDirectoryName(target.Location)!;
            using var p = Process.Start(info);
            return new(LaunchStatus.Started, target.IsUri ? $"Pedido de abertura entregue: {target.Label}. Entre no jogo normalmente." : "Launcher oficial aberto. Entre no jogo normalmente.");
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return new(LaunchStatus.CancelledByUser, "Você cancelou a permissão pedida pelo Windows. O launcher não abriu."); }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException) { return new(LaunchStatus.Failed, "O launcher oficial não abriu: " + Sanitizer.Describe(e)); }
    }
}

public sealed partial class WindowsGameDiscovery : IGameDiscovery
{
    const string GameName = "Royal Quest";

    public IReadOnlyList<GameProcessInfo> FindGameProcesses(GameProcessIdentity identity)
    {
        if (!GameProcessIdentity.IsValidName(identity.Name)) return [];
        var result = new List<GameProcessInfo>();
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(identity.Name)))
        {
            using (p)
            {
                var (path, start) = Native.ProcessIdentity(p.Id);
                if (identity.FullPath is { Length: > 0 } expected && path is not null && !SamePath(path, expected)) continue;
                result.Add(new(p.Id, start ?? 0, identity.Name, path, identity.FullPath is { Length: > 0 } && path is not null && start is not null));
            }
        }
        return [.. result.OrderBy(p => p.StartTicksUtc)];
    }

    internal static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Consulta só entradas de desinstalação e bibliotecas da Steam. Não varre o disco. O usuário confirma o resultado.</summary>
    public IReadOnlyList<LauncherCandidate> FindLaunchers()
    {
        var result = new List<LauncherCandidate>();
        try { FromUninstall(result); } catch (Exception e) when (IsAccess(e)) { }
        try { FromSteam(result); } catch (Exception e) when (IsAccess(e)) { }
        return [.. result.DistinctBy(c => c.Location.ToLowerInvariant())];
    }
    static bool IsAccess(Exception e) => e is System.Security.SecurityException or UnauthorizedAccessException or IOException;

    static void FromUninstall(List<LauncherCandidate> found)
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(path);
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                using var key = list!.OpenSubKey(name);
                if (key?.GetValue("DisplayName") is not string display || !display.Contains(GameName, StringComparison.OrdinalIgnoreCase)) continue;
                if (key.GetValue("InstallLocation") is not string folder || !Directory.Exists(folder)) continue;
                foreach (var exe in Directory.EnumerateFiles(folder, "*launcher*.exe", SearchOption.TopDirectoryOnly).Take(5))
                    found.Add(new($"{display} — {Path.GetFileName(exe)}", exe, "Programas instalados"));
            }
        }
    }

    static void FromSteam(List<LauncherCandidate> found)
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        if (key?.GetValue("SteamPath") is not string steam) return;
        var index = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        var libraries = new List<string> { steam };
        if (File.Exists(index)) libraries.AddRange(VdfPath().Matches(File.ReadAllText(index)).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")));
        foreach (var apps in libraries.Select(l => Path.Combine(l, "steamapps")).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var manifest in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
                if (ParseManifest(File.ReadAllText(manifest)) is { } app && app.Name.Contains(GameName, StringComparison.OrdinalIgnoreCase))
                    found.Add(new($"{app.Name} (Steam)", $"steam://rungameid/{app.Id}", "Biblioteca da Steam"));
    }

    internal static (string Id, string Name)? ParseManifest(string text) =>
        AppId().Match(text) is { Success: true } id && AppName().Match(text) is { Success: true } name ? (id.Groups[1].Value, name.Groups[1].Value) : null;

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")] private static partial Regex VdfPath();
    [GeneratedRegex("\"appid\"\\s+\"(\\d{1,20})\"")] private static partial Regex AppId();
    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"")] private static partial Regex AppName();
}

/// <summary>Prioridade do processo real do jogo. Nunca usa Realtime e só aceita a identidade PID + início.</summary>
public sealed class PriorityResourceHandler : IRecoverableResource
{
    static readonly Dictionary<string, uint> Values = new()
    { ["Idle"] = 0x40, ["BelowNormal"] = 0x4000, ["Normal"] = 0x20, ["AboveNormal"] = 0x8000, ["High"] = 0x80, ["RealTime"] = 0x100 };

    public string Type => PriorityResource.Type;
    public string? Read(string id)
    {
        var (pid, start) = Parse(id);
        return Native.ReadPriority(pid, start) is { } v ? Values.FirstOrDefault(p => p.Value == v).Key ?? "Desconhecida" : null;
    }
    public void Write(string id, string value)
    {
        if (value is not ("Normal" or "AboveNormal" or "High" or "BelowNormal" or "Idle")) throw new InvalidOperationException("Prioridade não permitida.");
        var (pid, start) = Parse(id);
        Native.WritePriority(pid, start, Values[value]);
    }
    static (int, long) Parse(string id)
    {
        var p = id.Split(':');
        return p.Length == 2 && int.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) && pid > 4
            && long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var start) && start > 0
            ? (pid, start) : throw new InvalidDataException("Identidade de processo inválida.");
    }
}
