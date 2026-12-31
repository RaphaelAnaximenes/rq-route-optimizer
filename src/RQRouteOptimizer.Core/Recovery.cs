namespace RQ.Core;

public enum ChangeStatus { Prepared, Applied, Restored, Failed, Conflict, ResourceGone }

/// <summary>Uma alteração reversível feita pelo RQ. Nunca guarda segredos.</summary>
public sealed record RecoveryEntry(
    Guid Id, string ResourceType, string ResourceId, string Description, string Before, string Expected,
    ChangeStatus Status, DateTimeOffset PreparedAtUtc, DateTimeOffset UpdatedAtUtc, string? Error = null)
{
    public bool IsPending => Status is ChangeStatus.Prepared or ChangeStatus.Applied or ChangeStatus.Failed or ChangeStatus.Conflict;
}

public sealed record RecoveryJournal(int SchemaVersion, Guid SessionId, DateTimeOffset CreatedAtUtc, IReadOnlyList<RecoveryEntry> Entries)
{
    public bool HasPending => Entries.Any(e => e.IsPending);
}

public interface IRecoveryStore
{
    RecoveryJournal? Load(Guid session);
    void Save(RecoveryJournal journal); // deve ser durável antes de retornar
    IReadOnlyList<RecoveryJournal> LoadPending(out IReadOnlyList<string> unreadable);
}

/// <summary>Sabe ler, aplicar e reverter um tipo de recurso.</summary>
public interface IRecoverableResource
{
    string Type { get; }
    /// <summary>Valor atual, ou null se o recurso original não existe mais.</summary>
    string? Read(string resourceId);
    void Write(string resourceId, string value);
}

public sealed record RollbackResult(int Restored, int Conflicts, int Failed, int Gone)
{
    public bool IsClean => Conflicts == 0 && Failed == 0;
}

/// <summary>Grava a intenção antes de alterar, reverte em ordem inversa e nunca sobrescreve mudança feita por outra pessoa.</summary>
public sealed class RecoveryManager(IRecoveryStore store, IEnumerable<IRecoverableResource> resources, IClock clock)
{
    readonly Dictionary<string, IRecoverableResource> handlers = resources.ToDictionary(r => r.Type);
    readonly Lock gate = new();

    public RecoveryEntry Apply(Guid session, string type, string id, string value, string description)
    {
        lock (gate)
        {
            var handler = handlers.TryGetValue(type, out var h) ? h : throw new InvalidOperationException("Tipo de recurso não permitido.");
            var before = handler.Read(id) ?? throw new InvalidOperationException("O recurso não existe mais.");
            var journal = store.Load(session) ?? new RecoveryJournal(AppInfo.SchemaVersion, session, clock.UtcNow, []);
            var entry = new RecoveryEntry(Guid.NewGuid(), type, id, description, before, value, ChangeStatus.Prepared, clock.UtcNow, clock.UtcNow);
            journal = journal with { Entries = [.. journal.Entries, entry] };
            store.Save(journal);
            try
            {
                handler.Write(id, value);
                if (handler.Read(id) != value) throw new InvalidOperationException("O Windows não confirmou a alteração.");
                entry = entry with { Status = ChangeStatus.Applied, UpdatedAtUtc = clock.UtcNow };
            }
            catch (Exception e)
            {
                // Se nada mudou, não há o que restaurar.
                var now = SafeRead(handler, id);
                entry = entry with
                {
                    Status = now == before ? ChangeStatus.Restored : now is null ? ChangeStatus.ResourceGone : ChangeStatus.Failed,
                    Error = Sanitizer.Describe(e), UpdatedAtUtc = clock.UtcNow
                };
            }
            store.Save(Replace(journal, entry));
            return entry;
        }
    }

    /// <summary>Idempotente: entradas já restauradas são ignoradas.</summary>
    public RollbackResult Rollback(Guid session)
    {
        lock (gate)
        {
            var journal = store.Load(session);
            if (journal is null) return new(0, 0, 0, 0);
            int restored = 0, conflicts = 0, failed = 0, gone = 0;
            foreach (var original in journal.Entries.Reverse())
            {
                if (!original.IsPending) continue;
                var e = original;
                try
                {
                    if (!handlers.TryGetValue(e.ResourceType, out var h)) throw new InvalidOperationException("Tipo de recurso não reconhecido.");
                    var current = h.Read(e.ResourceId);
                    if (current is null) { e = e with { Status = ChangeStatus.ResourceGone, Error = null }; gone++; }
                    else if (current == e.Before) { e = e with { Status = ChangeStatus.Restored, Error = null }; restored++; }
                    else if (current != e.Expected)
                    { e = e with { Status = ChangeStatus.Conflict, Error = "O valor foi alterado depois do RQ. Nada foi sobrescrito." }; conflicts++; }
                    else
                    {
                        h.Write(e.ResourceId, e.Before);
                        if (h.Read(e.ResourceId) is { } after && after != e.Before) throw new InvalidOperationException("O valor anterior não foi confirmado.");
                        e = e with { Status = ChangeStatus.Restored, Error = null }; restored++;
                    }
                }
                catch (Exception ex) { e = e with { Status = ChangeStatus.Failed, Error = Sanitizer.Describe(ex) }; failed++; }
                journal = Replace(journal, e with { UpdatedAtUtc = clock.UtcNow });
                store.Save(journal);
            }
            return new(restored, conflicts, failed, gone);
        }
    }

    static string? SafeRead(IRecoverableResource h, string id) { try { return h.Read(id); } catch { return "?"; } }
    static RecoveryJournal Replace(RecoveryJournal j, RecoveryEntry e) => j with { Entries = [.. j.Entries.Select(x => x.Id == e.Id ? e : x)] };
}
