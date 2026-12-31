using System.Text.Json;
using RQ.Core;

namespace RQ.Windows;

public enum LegacyState { None, Valid, Unrecognized }
public sealed record LegacyJournalStatus(LegacyState State, int Entries, string Message);

/// <summary>
/// Lê o backup da v0.2 sem alterá-lo. Esta versão não restaura chaves do Registro: a reversão continua
/// sendo feita pela própria v0.2 ("Restaurar tudo"), que é dona dessas mudanças.
/// </summary>
public sealed class LegacyJournalReader(string? folder = null)
{
    const string Interfaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
    const string Qos = @"SOFTWARE\Policies\Microsoft\Windows\QoS\OtimizadorJogo";
    static readonly string[] Tcp = ["TcpAckFrequency", "TCPNoDelay", "TcpDelAckTicks"];
    readonly string path = Path.Combine(folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RQRouteOptimizer"), "backup.json");

    public LegacyJournalStatus Read()
    {
        if (!File.Exists(path)) return new(LegacyState.None, 0, "Nenhum backup da v0.2 neste PC.");
        LegacyJournalStatus Bad() => new(LegacyState.Unrecognized, 0, "O backup da v0.2 não foi reconhecido. Ele foi preservado e nada será restaurado automaticamente.");
        try
        {
            if (new FileInfo(path).Length > 1_000_000) return Bad();
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return Bad();
            var n = 0;
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var key = e.GetProperty("Key").GetString() ?? "";
                var name = e.GetProperty("Name").GetString() ?? "";
                var kind = e.GetProperty("Kind").GetInt32();
                var tcp = key.StartsWith(Interfaces, StringComparison.Ordinal) && Guid.TryParse(key[Interfaces.Length..], out _) && Tcp.Contains(name);
                if ((!tcp && key != Qos) || kind is not (1 or 4)) return Bad();
                n++;
            }
            return n == 0 ? new(LegacyState.None, 0, "O backup da v0.2 está vazio: nada pendente.")
                : new(LegacyState.Valid, n, $"A v0.2 deixou {n} ajuste(s) no Registro. Para desfazer, abra a v0.2 e use \"Restaurar tudo\".");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException or FormatException) { return Bad(); }
    }
}
