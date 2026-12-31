using System.IO.Pipes;
using RQ.Core;
using RQ.Windows;

namespace RQ.Windows.Tests;

public class PipeTests
{
    static SessionEvent Log(Guid id, int n) => new() { SessionId = id, Seq = n, Kind = EventKind.Log, Code = "X", Message = new string('ç', n % 3000) };

    [Fact]
    public async Task Immediate_answers_are_never_lost_under_load()
    {
        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 60), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, stop) =>
        {
            var id = Guid.NewGuid(); var received = 0;
            await using var server = new SessionPipeServer(id);
            server.EventReceived += e => { Interlocked.Increment(ref received); if (e.Consent is { } c) _ = server.SendAsync(WorkerCommandType.Answer, c.Id, "ok"); };
            var run = server.RunAsync(TimeSpan.FromSeconds(20), default);
            await using (var client = new SessionPipeClient(id, _ => { }))
            {
                if (!await client.ConnectAsync(TimeSpan.FromSeconds(20))) { failures.Add($"{i}: não conectou"); return; }
                for (var q = 0; q < 10; q++)
                {
                    client.Publish(Log(id, q * 311));
                    var r = new ConsentRequest(Guid.NewGuid(), "k", "t", "b", []);
                    var answer = client.AskAsync(r, default);
                    client.Publish(new() { SessionId = id, Kind = EventKind.Consent, Consent = r });
                    try { if (await answer.WaitAsync(TimeSpan.FromSeconds(10)) != "ok") failures.Add($"{i}/{q}: resposta errada"); }
                    catch (Exception e) { failures.Add($"{i}/{q}: {e.GetType().Name} | {client.Failure}"); break; }
                }
            }
            await run.WaitAsync(TimeSpan.FromSeconds(10));
            if (received != 20) failures.Add($"{i}: {received} eventos");
        });
        Assert.True(failures.IsEmpty, string.Join("\n", failures.Take(5)));
    }

    [Fact] // regressão: uma pausa de 5 s na interface encerrava o canal e cancelava a sessão
    public async Task A_slow_interface_delays_but_never_closes_the_session()
    {
        var id = Guid.NewGuid(); var received = 0;
        await using var server = new SessionPipeServer(id);
        server.EventReceived += e => { if (Interlocked.Increment(ref received) == 1) Thread.Sleep(7000); if (e.Consent is { } c) _ = server.SendAsync(WorkerCommandType.Answer, c.Id, "ok"); };
        var run = server.RunAsync(TimeSpan.FromSeconds(10), default);
        await using (var client = new SessionPipeClient(id, _ => { }))
        {
            Assert.True(await client.ConnectAsync(TimeSpan.FromSeconds(10)));
            var w = System.Diagnostics.Stopwatch.StartNew(); for (var i = 0; i < 60; i++) client.Publish(Log(id, 2999)); Assert.True(w.Elapsed < TimeSpan.FromSeconds(2), "a sessão não pode esperar a tela");
            var r = new ConsentRequest(Guid.NewGuid(), "k", "t", "b", []); var answer = client.AskAsync(r, default); client.Publish(new() { SessionId = id, Kind = EventKind.Consent, Consent = r });
            Assert.Equal("ok", await answer.WaitAsync(TimeSpan.FromSeconds(25)));
        }
        await run.WaitAsync(TimeSpan.FromSeconds(10)); Assert.Equal(61, received);
    }

    [Fact]
    public async Task Foreign_session_and_invalid_messages_are_ignored_or_refused()
    {
        var id = Guid.NewGuid(); var seen = new List<SessionEvent>();
        await using var server = new SessionPipeServer(id); server.EventReceived += seen.Add;
        var run = server.RunAsync(TimeSpan.FromSeconds(10), default);
        await using (var client = new SessionPipeClient(id, _ => { }))
        {
            Assert.True(await client.ConnectAsync(TimeSpan.FromSeconds(10)));
            client.Publish(Log(Guid.NewGuid(), 1)); client.Publish(Log(id, 2)); client.Publish(Log(id, 3) with { V = 99 });
        }
        await run.WaitAsync(TimeSpan.FromSeconds(10)); Assert.Equal(2, Assert.Single(seen).Seq);

        await using var silent = new SessionPipeServer(Guid.NewGuid());
        await Assert.ThrowsAsync<TimeoutException>(() => silent.RunAsync(TimeSpan.FromMilliseconds(200), default));
        await using var alone = new SessionPipeClient(Guid.NewGuid(), _ => { });
        Assert.False(await alone.ConnectAsync(TimeSpan.FromMilliseconds(200)));
        await Assert.ThrowsAsync<SessionChannelClosedException>(() => alone.AskAsync(new(Guid.NewGuid(), "k", "t", "b", []), default));
    }

    [Fact]
    public async Task Oversized_line_is_refused()
    {
        var name = "rq-teste-" + Guid.NewGuid().ToString("N");
        await using var a = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var b = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(a.WaitForConnectionAsync(), b.ConnectAsync(5000));
        var write = b.WriteAsync(new byte[PipeProtocol.MaxLine + 8192]).AsTask();
        await Assert.ThrowsAsync<InvalidDataException>(() => new PipeProtocol.LineReader(a).ReadAsync(default));
        await a.DisposeAsync(); try { await write; } catch (IOException) { }
    }

    [Theory]
    [InlineData(true, false)] [InlineData(true, true)] [InlineData(false, false)]
    public void Command_line_carries_only_the_guid(bool cmd, bool keep)
    {
        using var t = new TempFolder(); File.WriteAllText(t.File(WorkerStarter.WrapperName), "");
        var id = Guid.NewGuid(); var i = WorkerStarter.Build(t.Path, id, cmd, keep);
        if (cmd) { Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), i.FileName); Assert.Equal($"/d /s {(keep ? "/k" : "/c")} \"\"{t.File(WorkerStarter.WrapperName)}\" {id}\"", i.Arguments); Assert.False(i.CreateNoWindow); }
        else { Assert.Equal(["session", "--id", id.ToString()], i.ArgumentList); Assert.True(i.CreateNoWindow); }
        Assert.NotEqual("runas", i.Verb); Assert.Throws<ArgumentException>(() => WorkerStarter.Build(t.Path, Guid.Empty, true, false));
    }
}
