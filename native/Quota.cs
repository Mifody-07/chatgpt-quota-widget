using System;
using System.IO;
using System.Text.Json;

internal record QuotaWindow(double Remaining, DateTimeOffset Reset);

internal record Quota(double Remaining, DateTimeOffset Reset, bool Allowed)
{
    public QuotaWindow? Weekly { get; init; }

    public static Quota Parse(JsonElement result)
    {
        var limits = result.GetProperty("rateLimits");
        QuotaWindow? fiveHour = null;
        QuotaWindow? weekly = null;

        foreach (var key in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(key, out var window) || window.ValueKind != JsonValueKind.Object ||
                !window.TryGetProperty("windowDurationMins", out var duration) ||
                duration.ValueKind != JsonValueKind.Number || !duration.TryGetInt32(out var minutes) ||
                minutes is not (300 or 10080)) continue;

            var parsed = ReadWindow(window);
            if (minutes == 300)
                fiveHour ??= parsed;
            else
                weekly ??= parsed;
        }

        if (fiveHour == null) throw new InvalidDataException("Нет данных о пятичасовом лимите");

        bool allowed = !result.TryGetProperty("ordinaryUsageAllowed", out var value) ||
            value.ValueKind == JsonValueKind.True;
        return new Quota(fiveHour.Remaining, fiveHour.Reset, allowed) { Weekly = weekly };
    }

    static QuotaWindow? ReadWindow(JsonElement window)
    {
        if (!window.TryGetProperty("usedPercent", out var used) || used.ValueKind != JsonValueKind.Number ||
            !used.TryGetDouble(out var percent) || percent is < 0 or > 100 ||
            !window.TryGetProperty("resetsAt", out var reset) || reset.ValueKind != JsonValueKind.Number ||
            !reset.TryGetInt64(out var seconds)) return null;

        try
        {
            return new QuotaWindow(100 - percent, DateTimeOffset.FromUnixTimeSeconds(seconds));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
