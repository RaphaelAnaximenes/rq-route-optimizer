using System.Text;
using System.Text.Json;
using RQ.Core;

namespace RQ.Windows;

/// <summary>Pastas do RQ. RQ_DATA_ROOT isola dados em testes e na versão portátil.</summary>
public sealed class AppPaths
{
    public const string RootVariable = "RQ_DATA_ROOT";
    public string Root { get; }
    readonly bool isolated;

    public AppPaths(string? root = null)
    {
        var custom = root ?? Environment.GetEnvironmentVariable(RootVariable);
        isolated = !string.IsNullOrWhiteSpace(custom) && Path.IsPathFullyQualified(custom);
        Root = isolated ? Path.GetFullPath(custom!) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RQRouteOptimizer");
    }

    public string Settings => Path.Combine(Root, "settings.json");
    public string Profiles => Path.Combine(Root, "profiles.json");
    public string Sessions => Path.Combine(Root, "history", "sessions");
    public string Comparisons => Path.Combine(Root, "history", "comparisons");
    public string Traces => Path.Combine(Root, "history", "traces");
    public string Recovery => Path.Combine(Root, "recovery");
    public string SessionLock => Path.Combine(Root, "session.lock");
    public string Session(Guid id) => Path.Combine(Sessions, id.ToString("D"));

    /// <summary>Documentos reais do usuário, inclusive se redirecionados para o OneDrive.</summary>
    public string Reports(AppSettings s) => !string.IsNullOrWhiteSpace(s.ReportFolder) ? s.ReportFolder
        : isolated ? Path.Combine(Root, "relatorios")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RQRouteOptimizer");
}

public static class AtomicFile
{
    /// <summary>Grava em arquivo temporário, força a escrita no disco e só então substitui o original.</summary>
    public static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                f.Write(Encoding.UTF8.GetBytes(content));
                f.Flush(flushToDisk: true);
            }
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temp, path, overwrite: true); return; }
                // Antivírus ou outro leitor pode segurar o arquivo por instantes.
                catch (Exception e) when (attempt < 5 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(20 << attempt); }
            }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<T>(f, RqJson.Indented);
    }
}

public sealed class SettingsStore(AppPaths paths)
{
    /// <summary>Um arquivo corrompido é preservado como .corrompido e o app volta ao padrão, avisando.</summary>
    public AppSettings Load(out string? warning) => LoadOrDefault(paths.Settings, () => new AppSettings(), out warning).Normalize();
    public void Save(AppSettings s) => AtomicFile.Write(paths.Settings, JsonSerializer.Serialize(s.Normalize(), RqJson.Indented));

    public IReadOnlyList<ConnectionProfile> LoadProfiles(out string? warning)
    {
        var list = LoadOrDefault(paths.Profiles, () => new List<ConnectionProfile>(), out warning);
        return [ConnectionProfile.Current, .. list.Where(p => p is not null && p.Kind != ProfileKind.Current && !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Label)
            && (p.TunnelName is null || ConnectionProfile.IsValidTunnelName(p.TunnelName))).DistinctBy(p => p.Id)];
    }
    public void SaveProfiles(IEnumerable<ConnectionProfile> profiles) =>
        AtomicFile.Write(paths.Profiles, JsonSerializer.Serialize(profiles.Where(p => p.Kind != ProfileKind.Current), RqJson.Indented));

    static T LoadOrDefault<T>(string path, Func<T> fallback, out string? warning) where T : class
    {
        warning = null;
        try { return AtomicFile.Read<T>(path) ?? fallback(); }
        catch (JsonException)
        {
            var copy = $"{path}.corrompido-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Copy(path, copy, overwrite: true);
            warning = $"{Path.GetFileName(path)} estava corrompido. Uma cópia foi guardada e o padrão foi usado.";
            return fallback();
        }
    }
}

public sealed class RecoveryFileStore(AppPaths paths) : IRecoveryStore
{
    string FileFor(Guid id) => Path.Combine(paths.Recovery, id.ToString("D") + ".json");
    public RecoveryJournal? Load(Guid session) => AtomicFile.Read<RecoveryJournal>(FileFor(session));
    public void Save(RecoveryJournal j) => AtomicFile.Write(FileFor(j.SessionId), JsonSerializer.Serialize(j, RqJson.Indented));

    public IReadOnlyList<RecoveryJournal> LoadPending(out IReadOnlyList<string> unreadable)
    {
        var bad = new List<string>();
        var result = new List<RecoveryJournal>();
        if (Directory.Exists(paths.Recovery))
            foreach (var f in Directory.EnumerateFiles(paths.Recovery, "*.json"))
            {
                try
                {
                    var j = AtomicFile.Read<RecoveryJournal>(f);
                    if (j is null || j.Entries is null || j.SchemaVersion != AppInfo.SchemaVersion || FileFor(j.SessionId) != f) bad.Add(Path.GetFileName(f));
                    else if (j.HasPending) result.Add(j);
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { bad.Add(Path.GetFileName(f)); }
            }
        unreadable = bad;
        return result;
    }
}

/// <summary>Garante uma única sessão ou comparação por usuário. O Windows libera a trava se o processo cair.</summary>
public sealed class SessionLock : IDisposable
{
    readonly FileStream file;
    SessionLock(FileStream f) => file = f;
    public static SessionLock? TryAcquire(AppPaths paths)
    {
        Directory.CreateDirectory(paths.Root);
        try { return new(new FileStream(paths.SessionLock, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)); }
        catch (IOException) { return null; }
    }
    public static bool IsHeld(AppPaths paths) { using var l = TryAcquire(paths); return l is null; }
    public void Dispose() => file.Dispose();
}

public sealed record HistoryItem(string Folder, SessionReport Report);

public sealed class SessionFileStore(AppPaths paths) : ISessionStore
{
    public void SaveRequest(SessionRequest r) => AtomicFile.Write(Path.Combine(paths.Session(r.SessionId), "request.json"), JsonSerializer.Serialize(r, RqJson.Indented));
    public SessionRequest? LoadRequest(Guid id) => AtomicFile.Read<SessionRequest>(Path.Combine(paths.Session(id), "request.json"));
    public bool HasStarted(Guid id) => File.Exists(Path.Combine(paths.Session(id), "session.json"));

    public void SaveReport(SessionReport report)
    {
        var folder = paths.Session(report.SessionId);
        AtomicFile.Write(Path.Combine(folder, "session.json"), JsonSerializer.Serialize(report, RqJson.Indented));
        if (report.Scenarios.Count > 0)
            AtomicFile.Write(Path.Combine(folder, "samples.jsonl"), string.Join('\n', report.Scenarios.SelectMany(s => s.Samples.Select(p =>
                JsonSerializer.Serialize(new { scenarioId = s.Id, p.AtUtc, p.Outcome, p.Ms, p.Error }, RqJson.Line)))) + "\n");
    }

    public string Export(SessionReport report, AppSettings settings)
    {
        var folder = paths.Reports(settings);
        var safe = settings.IncludeAddressesInReport ? report : ReportFormatter.Redact(report);
        var path = Path.Combine(folder, $"rq-{report.StartedAtUtc.ToLocalTime():yyyyMMdd-HHmmss}-{report.SessionId.ToString("N")[..8]}");
        AtomicFile.Write(path + ".json", JsonSerializer.Serialize(safe, RqJson.Indented));
        AtomicFile.Write(path + ".txt", ReportFormatter.ToText(safe));
        if (report.Scenarios.Count > 0) AtomicFile.Write(path + ".csv", ReportFormatter.ToCsv(safe));
        return path + ".txt";
    }

    public IReadOnlyList<HistoryItem> LoadHistory()
    {
        var list = new List<HistoryItem>();
        if (Directory.Exists(paths.Sessions))
            foreach (var d in Directory.EnumerateDirectories(paths.Sessions))
            {
                try { if (AtomicFile.Read<SessionReport>(Path.Combine(d, "session.json")) is { } r) list.Add(new(d, r)); }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            }
        return [.. list.OrderByDescending(i => i.Report.StartedAtUtc)];
    }

    /// <summary>Sessões sem resultado e sem worker vivo: o CMD foi fechado à força ou o PC desligou.</summary>
    public IReadOnlyList<SessionReport> FindInterrupted() =>
        SessionLock.IsHeld(paths) ? [] : [.. LoadHistory().Select(h => h.Report).Where(r => r.Outcome is null)];

    public void MarkInterrupted(SessionReport r) =>
        SaveReport(r with { Outcome = SessionOutcome.Faulted, Warnings = [.. r.Warnings, "A sessão foi interrompida antes do fim (CMD fechado ou PC desligado)."] });

    public void SaveComparison(ComparisonResult r) => AtomicFile.Write(Path.Combine(paths.Comparisons, $"{r.StartedAtUtc:yyyyMMddHHmmss}-{r.SessionId:N}.json"), JsonSerializer.Serialize(r, RqJson.Indented));
    public IReadOnlyList<ComparisonResult> LoadComparisons() => LoadAll<ComparisonResult>(paths.Comparisons, r => r.StartedAtUtc);
    public void SaveTrace(RouteObservation r) => AtomicFile.Write(Path.Combine(paths.Traces, $"{r.StartedAtUtc:yyyyMMddHHmmssfff}.json"), JsonSerializer.Serialize(r, RqJson.Indented));
    public IReadOnlyList<RouteObservation> LoadTraces() => LoadAll<RouteObservation>(paths.Traces, r => r.StartedAtUtc);

    static List<T> LoadAll<T>(string folder, Func<T, DateTimeOffset> order) where T : class
    {
        var list = new List<T>();
        if (Directory.Exists(folder))
            foreach (var f in Directory.EnumerateFiles(folder, "*.json"))
            {
                try { if (AtomicFile.Read<T>(f) is { } r) list.Add(r); }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            }
        return [.. list.OrderByDescending(order)];
    }

    /// <summary>Remove só pastas de sessão com nome GUID, já encerradas e sem restauração pendente.</summary>
    public int ApplyRetention(AppSettings s, IRecoveryStore recovery, DateTimeOffset now)
    {
        var keep = recovery.LoadPending(out var bad).Select(j => j.SessionId).ToHashSet();
        if (bad.Count > 0) return 0;
        var removed = 0;
        foreach (var (item, index) in LoadHistory().Select((h, i) => (h, i)))
        {
            var id = item.Report.SessionId;
            if (item.Report.Outcome is null || keep.Contains(id) || !Guid.TryParseExact(Path.GetFileName(item.Folder), "D", out var folderId) || folderId != id) continue;
            if (index < s.RetentionSessions && now - item.Report.StartedAtUtc < TimeSpan.FromDays(s.RetentionDays)) continue;
            Directory.Delete(item.Folder, recursive: true);
            removed++;
        }
        return removed;
    }
}
