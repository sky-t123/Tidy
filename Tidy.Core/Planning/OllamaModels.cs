using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tidy.Core.Planning;

/// <summary>Asks the local Ollama which chat models are installed.</summary>
public static class OllamaModels
{
    /// <summary>The model the guardrails and probe battery were tuned on.</summary>
    public const string Tested = "qwen3:4b";

    /// <summary>Installed models that can chat (embedding-only models are left out), sorted by name; null if Ollama can't be reached.</summary>
    public static async Task<IReadOnlyList<string>?> ListAsync(string baseUrl, HttpClient? http = null, CancellationToken ct = default)
    {
        var client = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try
        {
            var root = await client.GetFromJsonAsync<JsonObject>($"{baseUrl.TrimEnd('/')}/api/tags", ct);
            return Parse(root);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (http is null) client.Dispose();
        }
    }

    /// <summary>"llama3.2" and "llama3.2:latest" are the same model to Ollama.</summary>
    public static bool Same(string? a, string? b) =>
        string.Equals(StripLatest(a), StripLatest(b), StringComparison.OrdinalIgnoreCase);

    private static string? StripLatest(string? name) =>
        name is not null && name.EndsWith(":latest", StringComparison.OrdinalIgnoreCase) ? name[..^":latest".Length] : name;

    public static IReadOnlyList<string> Parse(JsonObject? root)
    {
        var names = new List<string>();
        if (root?["models"] is not JsonArray models) return names;
        foreach (var m in models.OfType<JsonObject>())
        {
            var name = (m["name"] ?? m["model"])?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var family = m["details"]?["family"]?.GetValue<string>() ?? "";
            if (name.Contains("embed", StringComparison.OrdinalIgnoreCase) ||
                family.Contains("bert", StringComparison.OrdinalIgnoreCase))
                continue; // embedding models can't plan
            names.Add(name);
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>Choices the user made in the app (e.g. from the tray), stored in %LOCALAPPDATA%\Tidy\settings.json. They win over appsettings.json.</summary>
public sealed class UserSettings
{
    public string? Model { get; set; }

    private static string FilePath => Path.Combine(TidyPaths.DataRoot, "settings.json");

    public static UserSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception)
        {
            return new(); // a damaged settings file must never stop the app
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(TidyPaths.DataRoot);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
