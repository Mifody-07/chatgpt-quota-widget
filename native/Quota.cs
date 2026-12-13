using System;
using System.IO;
using System.Text.Json;

internal record Quota(double Remaining, DateTimeOffset Reset, bool Allowed)
{
    public static Quota Parse(JsonElement result)
    {
        var limits = result.GetProperty("rateLimits");
        foreach (var key in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(key, out var window) || window.ValueKind != JsonValueKind.Object ||
                !window.TryGetProperty("windowDurationMins", out var duration) ||
                duration.ValueKind != JsonValueKind.Number || duration.GetInt32() != 300) continue;
            var used = window.GetProperty("usedPercent").GetDouble();
            if (used is < 0 or > 100) throw new InvalidDataException("Некорректный процент");
            var reset = DateTimeOffset.FromUnixTimeSeconds(window.GetProperty("resetsAt").GetInt64());
            return new(100 - used, reset, !result.TryGetProperty("ordinaryUsageAllowed", out var allowed) ||
                allowed.ValueKind == JsonValueKind.True);
        }
        throw new InvalidDataException("Нет пятичасового лимита");
    }
}
