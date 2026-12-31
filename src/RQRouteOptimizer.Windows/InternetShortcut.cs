using System.Text;

namespace RQ.Windows;

/// <summary>
/// Lê o endereço de um atalho .url. O arquivo não é executado nem guardado: só o endereço segue adiante,
/// e ele ainda precisa passar pela lista de formatos aceitos.
/// </summary>
public static class InternetShortcut
{
    const int MaxBytes = 64 * 1024;
    public static bool IsShortcut(string path) => path.Trim().Trim('"').EndsWith(".url", StringComparison.OrdinalIgnoreCase);

    public static bool TryRead(string path, out string address, out string error)
    {
        address = ""; error = "";
        path = path.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) { error = "Use o caminho completo de um arquivo neste computador."; return false; }
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) { error = "O atalho .url não existe nesse caminho."; return false; }
            if (file.Length > MaxBytes) { error = "Esse arquivo é grande demais para ser um atalho .url."; return false; }
            var inside = false;
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) inside = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                else if (inside && line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase)) { address = line[4..].Trim(); break; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = "Não foi possível ler o atalho .url."; return false; }
        if (address.Length > 0) return true;
        error = "Esse atalho .url não tem endereço."; return false;
    }
}
