using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal record Quota(double Remaining, DateTimeOffset Reset, bool Allowed)
{
    public static async Task<Quota> ReadAsync(CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Programs\OpenAI\Codex\bin\codex.exe");
        var start = new ProcessStartInfo(File.Exists(exe) ? exe : "codex.exe", "app-server --listen stdio://")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using var server = Process.Start(start) ?? throw new IOException("Не удалось запустить Codex");
        try
        {
            server.StandardInput.AutoFlush = true;
            var version = typeof(Quota).Assembly.GetName().Version!.ToString(3);
            await server.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
            {
                id = 1, method = "initialize",
                @params = new { clientInfo = new { name = "chatgpt_quota", version } }
            }));
            await Reply(1);
            await server.StandardInput.WriteLineAsync("""{"method":"initialized","params":{}}""");
            await server.StandardInput.WriteLineAsync("""{"id":2,"method":"account/rateLimits/read"}""");
            var result = await Reply(2);
            var limits = result.GetProperty("rateLimits");
            foreach (var key in new[] { "primary", "secondary" })
            {
                if (!limits.TryGetProperty(key, out var window) || window.ValueKind != JsonValueKind.Object ||
                    !window.TryGetProperty("windowDurationMins", out var duration) || duration.GetInt32() != 300) continue;
                var used = window.GetProperty("usedPercent").GetDouble();
                if (used is < 0 or > 100) throw new InvalidDataException("Некорректный процент");
                var reset = DateTimeOffset.FromUnixTimeSeconds(window.GetProperty("resetsAt").GetInt64());
                return new(100 - used, reset, !result.TryGetProperty("ordinaryUsageAllowed", out var allowed) ||
                    allowed.ValueKind == JsonValueKind.True);
            }
            throw new InvalidDataException("Нет пятичасового лимита");
        }
        finally
        {
            server.StandardInput.Close();
            if (!server.WaitForExit(1500)) server.Kill(entireProcessTree: true);
        }

        async Task<JsonElement> Reply(int id)
        {
            while (await server.StandardOutput.ReadLineAsync(token) is { } line)
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("id", out var value) || value.GetInt32() != id) continue;
                if (root.TryGetProperty("error", out _)) throw new IOException("Проверь подключение и вход в Codex");
                return root.GetProperty("result").Clone();
            }
            throw new IOException("Codex завершился без ответа");
        }
    }
}
