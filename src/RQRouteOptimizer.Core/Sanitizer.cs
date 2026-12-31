using System.Text.RegularExpressions;

namespace RQ.Core;

/// <summary>Remove material secreto antes de qualquer mensagem chegar ao log, à interface ou ao relatório.</summary>
public static partial class Sanitizer
{
    [GeneratedRegex(@"(?im)\b(private\s*key|preshared\s*key|psk|password|senha|passwd|token|secret|segredo|authorization)\b(\s*[=:]\s*)(""[^""\r\n]*""|[^\r\n]+)")]
    private static partial Regex NamedSecret();
    [GeneratedRegex(@"(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{42}[AEIMQUYcgkosw048]=(?![A-Za-z0-9+/=])")]
    private static partial Regex WireGuardKey();
    [GeneratedRegex(@"(?i)([a-z]:\\users\\)[^\\\r\n""]+")]
    private static partial Regex UserFolder();
    [GeneratedRegex(@"(?<![\d.])(?:\d{1,3}\.){3}\d{1,3}(?![\d.])")]
    private static partial Regex IPv4();
    [GeneratedRegex(@"(?<![\w:])(?:[0-9a-fA-F]{0,4}:){2,7}[0-9a-fA-F]{0,4}(?:%\w+)?(?![\w:])")]
    private static partial Regex IPv6();

    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        text = NamedSecret().Replace(text, "$1$2[removido]");
        text = WireGuardKey().Replace(text, "[chave removida]");
        // Um valor vindo de fora não pode forjar linhas de log.
        return new string(text.Select(c => char.IsControl(c) && c is not ('\n' or '\t') ? ' ' : c).ToArray());
    }

    public static string CleanLine(string? text) => Clean(text).Replace('\n', ' ').Trim();

    /// <summary>Versão para compartilhar com suporte: também oculta IPs e o nome da pasta do usuário.</summary>
    public static string ForSupport(string? text)
    {
        text = Clean(text);
        text = UserFolder().Replace(text, "$1[usuario]");
        text = IPv4().Replace(text, m => System.Net.IPAddress.TryParse(m.Value, out _) ? IpTools.Mask(m.Value) : m.Value);
        return IPv6().Replace(text, m => System.Net.IPAddress.TryParse(m.Value.Split('%')[0], out _) ? IpTools.Mask(m.Value) : m.Value);
    }

    /// <summary>Descreve um erro com tipo e mensagem já limpos.</summary>
    public static string Describe(Exception e) => CleanLine($"{e.GetType().Name}: {e.Message}");
}
