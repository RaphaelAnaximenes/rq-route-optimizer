using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using RQ.Core;

namespace RQ.Windows;

public enum ToolStatus { Exited, StartFailed, TimedOut, Cancelled }
public sealed record ToolResult(ToolStatus Status, int? ExitCode, string StdOut, string StdErr, string? Error)
{
    public bool Success => Status == ToolStatus.Exited && ExitCode == 0;
}

/// <summary>Executa ferramentas do System32 com argumentos separados. Só encerra o processo que ele mesmo criou.</summary>
public static class ToolRunner
{
    static readonly string[] AllowedTools = ["tracert.exe", "pathping.exe"];
    static ToolRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Task<ToolResult> RunSystemToolAsync(string tool, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct) =>
        AllowedTools.Contains(tool) ? RunAsync(Path.Combine(Environment.SystemDirectory, tool), args, timeout, ct)
            : throw new ArgumentException("Ferramenta não permitida.", nameof(tool));

    internal static async Task<ToolResult> RunAsync(string fullPath, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return new(ToolStatus.Cancelled, null, "", "", null);
        var oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var info = new ProcessStartInfo(fullPath)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = oem, StandardErrorEncoding = oem, WorkingDirectory = Environment.SystemDirectory
        };
        foreach (var a in args) info.ArgumentList.Add(a);

        using var process = new Process { StartInfo = info };
        StringBuilder stdout = new(), stderr = new();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        try { process.Start(); }
        catch (Exception e) { return new(ToolStatus.StartFailed, null, "", "", Sanitizer.Describe(e)); }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return new(ToolStatus.Exited, process.ExitCode, Text(stdout), Text(stderr), null);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
            return new(ct.IsCancellationRequested ? ToolStatus.Cancelled : ToolStatus.TimedOut, null, Text(stdout), Text(stderr), null);
        }
        static string Text(StringBuilder b) { lock (b) return b.ToString(); }
    }
}

public sealed class TracertService(IClock clock) : ITraceService
{
    public async Task<RouteObservation> TraceAsync(IPAddress destination, string? networkFingerprint, CancellationToken ct)
    {
        var start = clock.UtcNow;
        var r = await ToolRunner.RunSystemToolAsync("tracert.exe", ["-d", "-h", "30", "-w", "1000", destination.ToString()], TimeSpan.FromMinutes(3), ct).ConfigureAwait(false);
        var hops = TraceParser.Parse(r.StdOut);
        var error = r.Status switch
        {
            ToolStatus.StartFailed => "O tracert não abriu: " + r.Error,
            ToolStatus.TimedOut => "Tempo limite atingido; percurso incompleto.",
            ToolStatus.Cancelled => "Cancelado; percurso incompleto.",
            _ when r.ExitCode != 0 => $"O tracert terminou com código {r.ExitCode}. {Sanitizer.CleanLine(r.StdErr)}".Trim(),
            _ when hops.Count == 0 => "O tracert não retornou saltos. " + Sanitizer.CleanLine(r.StdOut),
            _ => null
        };
        var reached = hops.Count > 0 && IPAddress.TryParse(hops[^1].Ip, out var last) && last.Equals(destination) && hops[^1].Status == HopStatus.Responded;
        return new("tracert", destination.ToString(), start, clock.UtcNow, hops, reached, r.Success, error, Sanitizer.Clean(r.StdOut), networkFingerprint);
    }

    /// <summary>Diagnóstico avançado de vários minutos. Nunca faz parte do fluxo de abertura.</summary>
    public static Task<ToolResult> PathPingAsync(IPAddress destination, CancellationToken ct) =>
        ToolRunner.RunSystemToolAsync("pathping.exe", ["-n", "-h", "30", "-q", "30", destination.ToString()], TimeSpan.FromMinutes(15), ct);
}
