using System;
using System.IO;
using System.Text.Json;

internal sealed record Settings(int IntervalSeconds)
{
    public bool NotifyOnReset { get; init; } = true;
    public bool ShowWeekly { get; init; } = true;
    public const int Default = 120, Min = 30, Max = 3600;
    public static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatGPTQuota");
    static readonly string FilePath = Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
            if (value is { IntervalSeconds: >= Min and <= Max }) return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(Default);
    }

    public void Save()
    {
        if (IntervalSeconds is < Min or > Max) throw new ArgumentOutOfRangeException(nameof(IntervalSeconds));
        Directory.CreateDirectory(Folder);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, FilePath, overwrite: true);
    }
}
