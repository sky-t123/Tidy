namespace Tidy.Core.Planning;

public enum OllamaStatus { Ready, NotRunning, ModelMissing }

public sealed record OllamaHealthResult(OllamaStatus Status, string Message)
{
    public bool IsReady => Status == OllamaStatus.Ready;
}

/// <summary>Is the local Ollama up, and does it have the model Tidy is set to use? Checked at startup.</summary>
public static class OllamaHealth
{
    public static async Task<OllamaHealthResult> CheckAsync(string baseUrl, string model, HttpClient? http = null, CancellationToken ct = default)
    {
        var models = await OllamaModels.ListAsync(baseUrl, http, ct);
        if (models is null)
            return new(OllamaStatus.NotRunning,
                "I can't reach Ollama, so I can't plan cleanups yet. Start Ollama, then drop a folder on me.");
        if (!models.Any(m => OllamaModels.Same(m, model)))
            return new(OllamaStatus.ModelMissing,
                $"Ollama is running, but the model \"{model}\" isn't installed. Run \"ollama pull {model}\"" +
                (models.Count > 0 ? $", or pick one of your {Words.Count(models.Count, "model")} from the tray's Model menu." : "."));
        return new(OllamaStatus.Ready, "Ollama is ready.");
    }

    /// <summary>Only an Ollama on this PC can be started for the user.</summary>
    public static bool IsLocal(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) &&
        (u.IsLoopback || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

    /// <summary>Where the Ollama Windows installer puts its tray app ("ollama app.exe"); null if it isn't there.</summary>
    public static string? FindDesktopApp(string? localAppData = null)
    {
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var path = Path.Combine(localAppData, "Programs", "Ollama", "ollama app.exe");
        return File.Exists(path) ? path : null;
    }
}
