using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tidy.Core.Execution;

public sealed class LogEntry
{
    [JsonPropertyName("type")]
    public required string Type { get; set; } // "create_folder" | "move" | "quarantine"

    /// <summary>Source path relative to the session root (move/quarantine).</summary>
    [JsonPropertyName("source")]
    public string? Source { get; set; }

    /// <summary>Destination: relative to root for move, absolute for quarantine, relative folder for create_folder.</summary>
    [JsonPropertyName("destination")]
    public string? Destination { get; set; }

    /// <summary>For create_folder: whether this session actually created the folder.</summary>
    [JsonPropertyName("dirCreated")]
    public bool DirCreated { get; set; }

    [JsonPropertyName("completed")]
    public bool Completed { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    /// <summary>Set once undo has reversed this entry, so a retried undo skips it.</summary>
    [JsonPropertyName("undone")]
    public bool Undone { get; set; }
}

public sealed class SessionLog
{
    [JsonPropertyName("sessionId")]
    public required string SessionId { get; set; }

    [JsonPropertyName("rootPath")]
    public required string RootPath { get; set; }

    [JsonPropertyName("startedUtc")]
    public DateTime StartedUtc { get; set; }

    [JsonPropertyName("undone")]
    public bool Undone { get; set; }

    /// <summary>When this session's quarantine was sent to the Recycle Bin (housekeeping), if ever.</summary>
    [JsonPropertyName("quarantineReleasedUtc")]
    public DateTime? QuarantineReleasedUtc { get; set; }

    [JsonPropertyName("entries")]
    public List<LogEntry> Entries { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string FilePath => Path.Combine(TidyPaths.LogsRoot, SessionId + ".json");

    public void Save()
    {
        Directory.CreateDirectory(TidyPaths.LogsRoot);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    public static SessionLog? Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<SessionLog>(File.ReadAllText(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The most recent cleanup (by when it ran) that has not been fully undone, or null.</summary>
    public static SessionLog? FindLatest() => CleanupHistory.Latest();
}
