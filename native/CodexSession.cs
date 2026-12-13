using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

// One stdio connection, one reader and at most one outstanding request.
internal sealed class CodexSession : IDisposable
{
    internal record Update(Quota? Data, string? Error, bool IsReply);
    readonly ConcurrentQueue<Update> updates = new();
    readonly SemaphoreSlim request = new(0, 1);
    readonly CancellationTokenSource stop = new();
    readonly Task worker;

    public CodexSession() => worker = Task.Run(RunAsync);
    public bool Finished => worker.IsCompleted;
    public bool TryRead(out Update? update) => updates.TryDequeue(out update);
    public void Request() => request.Release();

    async Task RunAsync()
    {
        try
        {
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Programs\OpenAI\Codex\bin\codex.exe");
            var start = new ProcessStartInfo(File.Exists(exe) ? exe : "codex.exe", "app-server --listen stdio://")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            using var server = Process.Start(start) ?? throw new IOException("Не удалось запустить Codex");
            try { await Communicate(server, stop.Token); }
            finally
            {
                try { server.StandardInput.Close(); } catch (IOException) { }
                if (!server.WaitForExit(1500)) server.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            string message = ex is TimeoutException ? "Codex не ответил за 35 секунд" : ex.Message;
            updates.Enqueue(new(null, message, true));
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
    }

    async Task Communicate(Process server, CancellationToken token)
    {
        var input = server.StandardInput;
        input.AutoFlush = true;
        var version = typeof(Quota).Assembly.GetName().Version!.ToString(3);
        int id = 1;
        await input.WriteLineAsync(JsonSerializer.Serialize(new
        {
            id, method = "initialize",
            @params = new { clientInfo = new { name = "chatgpt_quota", version } }
        }));

        // Keep draining stdout between polls. A notification must neither consume
        // the pending reply nor extend its deadline.
        Task<string?> line = server.StandardOutput.ReadLineAsync();
        Task? wake = null;
        var deadline = Stopwatch.StartNew();
        while (!token.IsCancellationRequested)
        {
            if (wake != null && await Task.WhenAny(wake, line).WaitAsync(token) == wake)
            {
                token.ThrowIfCancellationRequested();
                wake = null;
                deadline.Restart();
                await input.WriteLineAsync(JsonSerializer.Serialize(new { id = ++id, method = "account/rateLimits/read" }));
                continue;
            }
            var remaining = TimeSpan.FromSeconds(35) - deadline.Elapsed;
            if (wake == null && remaining <= TimeSpan.Zero) throw new TimeoutException();
            string? text = wake == null ? await line.WaitAsync(remaining, token) : await line;
            if (text == null) throw new EndOfStreamException("Codex завершился");
            line = server.StandardOutput.ReadLineAsync();
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("method", out var method))
            {
                if (method.GetString() == "account/rateLimits/updated" && root.TryGetProperty("params", out var data))
                    Publish(data, false);
                continue;
            }
            if (wake != null || !root.TryGetProperty("id", out var value) ||
                value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int reply) || reply != id) continue;
            if (id == 1)
            {
                if (root.TryGetProperty("error", out _)) throw new IOException("Ошибка запуска Codex App Server");
                await input.WriteLineAsync("""{"method":"initialized","params":{}}""");
            }
            else if (root.TryGetProperty("result", out var result)) Publish(result, true);
            else updates.Enqueue(new(null, "Проверь подключение и вход в Codex", true));
            wake = request.WaitAsync(token);
        }
    }

    void Publish(JsonElement data, bool reply)
    {
        try { updates.Enqueue(new(Quota.Parse(data), null, reply)); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or
                                   System.Collections.Generic.KeyNotFoundException or FormatException or ArgumentException)
        {
            if (reply) updates.Enqueue(new(null, "Нет данных о пятичасовом лимите", true));
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        worker.GetAwaiter().GetResult();
        request.Dispose();
        stop.Dispose();
    }
}
