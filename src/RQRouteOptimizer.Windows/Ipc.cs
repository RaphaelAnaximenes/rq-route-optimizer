using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using RQ.Core;

namespace RQ.Windows;

/// <summary>
/// Canal local entre a interface (servidor) e o worker (cliente), uma linha JSON por mensagem.
/// CurrentUserOnly restringe a ACL ao usuário e faz cada lado conferir o dono do outro.
/// </summary>
static class PipeProtocol
{
    public const int MaxLine = 64 * 1024;
    public static string Name(Guid session) => $"RQRouteOptimizer-{session:N}";
    static readonly UTF8Encoding Utf8 = new(false);

    public static async Task WriteAsync<T>(Stream s, T message, SemaphoreSlim gate, CancellationToken ct)
    {
        var bytes = Utf8.GetBytes(JsonSerializer.Serialize(message, RqJson.Line) + "\n");
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try { await s.WriteAsync(bytes, ct).ConfigureAwait(false); await s.FlushAsync(ct).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    /// <summary>Lê linhas com tamanho limitado. Retorna null no fim do canal.</summary>
    public sealed class LineReader(Stream stream)
    {
        readonly byte[] chunk = new byte[4096];
        readonly MemoryStream pending = new();
        int start, count;
        public async Task<string?> ReadAsync(CancellationToken ct)
        {
            while (true)
            {
                var i = Array.IndexOf(chunk, (byte)'\n', start, count);
                if (i >= 0)
                {
                    pending.Write(chunk, start, i - start);
                    count -= i - start + 1; start = i + 1;
                    var line = Utf8.GetString(pending.GetBuffer(), 0, (int)pending.Length);
                    pending.SetLength(0);
                    return line;
                }
                pending.Write(chunk, start, count);
                if (pending.Length > MaxLine) throw new InvalidDataException("Mensagem grande demais.");
                start = 0; count = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
                if (count == 0) return null;
            }
        }
    }
}

/// <summary>Lado da interface: recebe eventos e envia respostas.</summary>
public sealed class SessionPipeServer : IAsyncDisposable
{
    readonly Guid session;
    readonly NamedPipeServerStream pipe;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly CancellationTokenSource stop = new();

    public event Action<SessionEvent>? EventReceived;
    public bool IsConnected => pipe.IsConnected;

    public SessionPipeServer(Guid session)
    {
        this.session = session;
        pipe = new(PipeProtocol.Name(session), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, PipeProtocol.MaxLine, PipeProtocol.MaxLine);
    }

    /// <summary>Retorna quando o worker desconecta. Lança TimeoutException se ele nunca conectar.</summary>
    public async Task RunAsync(TimeSpan connectTimeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stop.Token);
        using (var connect = CancellationTokenSource.CreateLinkedTokenSource(linked.Token))
        {
            connect.CancelAfter(connectTimeout);
            try { await pipe.WaitForConnectionAsync(connect.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!linked.IsCancellationRequested) { throw new TimeoutException("O processo da sessão não respondeu."); }
        }
        var reader = new PipeProtocol.LineReader(pipe);
        try
        {
            while (await reader.ReadAsync(linked.Token).ConfigureAwait(false) is { } line)
            {
                var e = JsonSerializer.Deserialize<SessionEvent>(line, RqJson.Line);
                if (e is { V: 1 } && e.SessionId == session) EventReceived?.Invoke(e);
            }
        }
        catch (IOException) { }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException && stop.IsCancellationRequested) { }
    }

    public async Task SendAsync(WorkerCommandType type, Guid? consent = null, string? option = null)
    {
        try { await PipeProtocol.WriteAsync(pipe, new WorkerCommand(1, session, type, consent, option), gate, stop.Token).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync() { await stop.CancelAsync().ConfigureAwait(false); await pipe.DisposeAsync().ConfigureAwait(false); }
}

/// <summary>Lado do worker. Se a interface some antes de uma resposta, a pergunta falha em vez de assumir "sim".</summary>
public sealed class SessionPipeClient : ISessionChannel, IAsyncDisposable
{
    readonly Guid session;
    readonly NamedPipeClientStream pipe;
    readonly SemaphoreSlim gate = new(1, 1);
    readonly Action<SessionEvent> local;
    readonly Lock answers = new();
    (Guid Id, TaskCompletionSource<string> Source)? waiting;
    readonly Channel<SessionEvent> outgoing = Channel.CreateUnbounded<SessionEvent>(new() { SingleReader = true });
    Task writer = Task.CompletedTask;
    volatile bool closed;
    /// <summary>Motivo técnico do fim do canal, para diagnóstico.</summary>
    public Exception? Failure { get; private set; }

    public CancellationTokenSource Cancel { get; } = new();
    public CancellationTokenSource End { get; } = new();

    /// <param name="local">Console e arquivos de log: recebem os mesmos eventos enviados à interface.</param>
    public SessionPipeClient(Guid session, Action<SessionEvent> local)
    {
        this.session = session; this.local = local;
        pipe = new(".", PipeProtocol.Name(session), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    public async Task<bool> ConnectAsync(TimeSpan timeout)
    {
        try { await pipe.ConnectAsync((int)timeout.TotalMilliseconds).ConfigureAwait(false); }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { closed = true; return false; }
        _ = Task.Run(ReadLoopAsync); writer = Task.Run(WriteLoopAsync);
        return true;
    }

    async Task ReadLoopAsync()
    {
        try
        {
            var reader = new PipeProtocol.LineReader(pipe);
            while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
            {
                var c = JsonSerializer.Deserialize<WorkerCommand>(line, RqJson.Line);
                if (c is not { V: 1 } || c.SessionId != session) continue;
                switch (c.Type)
                {
                    case WorkerCommandType.Cancel: await Cancel.CancelAsync().ConfigureAwait(false); break;
                    case WorkerCommandType.EndSession: await End.CancelAsync().ConfigureAwait(false); break;
                    case WorkerCommandType.Answer:
                        lock (answers) if (waiting is { } w && w.Id == c.ConsentId) w.Source.TrySetResult(c.OptionId ?? "");
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidDataException or JsonException or OperationCanceledException) { Close(e); return; }
        Close(null);
    }

    public void Publish(SessionEvent e)
    {
        local(e);
        outgoing.Writer.TryWrite(e);
    }

    /// <summary>
    /// Envia em segundo plano: uma interface lenta (PC ocupado abrindo o jogo) atrasa a tela, mas não prende a sessão
    /// nem é confundida com interface fechada. Só uma desconexão real encerra o canal.
    /// </summary>
    async Task WriteLoopAsync()
    {
        try { await foreach (var e in outgoing.Reader.ReadAllAsync().ConfigureAwait(false)) await PipeProtocol.WriteAsync(pipe, e, gate, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception x) when (x is IOException or InvalidOperationException or OperationCanceledException) { Close(x); }
    }

    void Close(Exception? why)
    {
        Failure ??= why; closed = true;
        lock (answers) waiting?.Source.TrySetException(new SessionChannelClosedException());
    }

    public async Task<string> AskAsync(ConsentRequest request, CancellationToken ct)
    {
        var source = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (answers) waiting = (request.Id, source);
        if (closed) throw new SessionChannelClosedException();
        try { return await source.Task.WaitAsync(ct).ConfigureAwait(false); }
        finally { lock (answers) waiting = null; }
    }

    /// <summary>Entrega o que falta na fila, com limite, e fecha.</summary>
    public async ValueTask DisposeAsync()
    {
        outgoing.Writer.TryComplete();
        try { await writer.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false); } catch (TimeoutException) { }
        await pipe.DisposeAsync().ConfigureAwait(false);
    }
}
