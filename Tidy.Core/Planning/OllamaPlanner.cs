using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tidy.Core.Scanning;

namespace Tidy.Core.Planning;

public sealed class OllamaOptions
{
    public string BaseUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "qwen3:4b";
}

public sealed class OllamaPlanner : IPlanner
{
    private readonly HttpClient _http;
    private readonly OllamaOptions _options;

    private const int MaxFullFileList = 300;
    private const int SamplePerExtension = 8;

    public OllamaPlanner(OllamaOptions options, HttpClient? http = null)
    {
        _options = options;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public async Task<CleanupPlan> PlanAsync(
        string userRequest, ScanResult scan, IReadOnlyList<ChatTurn>? history = null, CancellationToken ct = default)
    {
        var prompt = BuildPrompt(userRequest, scan);
        // The assistant's last real reply (not a "(Plan applied…)" note), so "yes, do it"
        // can confirm a removal the assistant proposed a turn earlier.
        var recentContext = (history ?? []).TakeLast(3).LastOrDefault(t => t.Role == "assistant" && !t.Content.StartsWith('('))?.Content;

        List<string> HardErrors(CleanupPlan p) =>
            [.. PlanValidator.Validate(p, scan.RootPath), .. PlanValidator.CheckAgainstRequest(userRequest, p, recentContext)];

        var (plan, parseError) = await TryOnceAsync(prompt, history, ct);
        List<string> errors = parseError is not null ? [parseError] : HardErrors(plan!);
        // Soft issues (plan is safe but not quite what was asked) also earn the retry.
        List<string> soft = errors.Count == 0 ? PlanAdvisor.SoftIssues(userRequest, plan!, scan, recentContext) : [];

        if (errors.Count == 0 && soft.Count == 0)
            return PlanAdvisor.Finalize(userRequest, plan!, scan, recentContext);

        // Retry once, telling the model what was wrong.
        var retryPrompt = prompt +
            "\n\nYour previous plan was rejected for these reasons, produce a corrected plan:\n- " +
            string.Join("\n- ", errors.Concat(soft));
        var firstPlan = errors.Count == 0 ? plan : null; // safe, if imperfect

        (plan, parseError) = await TryOnceAsync(retryPrompt, history, ct);
        errors = parseError is not null ? [parseError] : HardErrors(plan!);

        if (errors.Count == 0)
            return PlanAdvisor.Finalize(userRequest, plan!, scan, recentContext);
        // The retry broke something the first plan got right: offer the first one.
        if (firstPlan is not null)
            return PlanAdvisor.Finalize(userRequest, firstPlan, scan, recentContext);

        throw new PlannerException(PlanValidator.FriendlyRefusal(errors, userRequest) ??
            "I couldn't come up with a valid plan for that, sorry! Maybe try rephrasing your request.");
    }

    private async Task<(CleanupPlan? Plan, string? Error)> TryOnceAsync(
        string prompt, IReadOnlyList<ChatTurn>? history, CancellationToken ct)
    {
        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = SystemPrompt },
        };
        // Recent conversation, so follow-ups like "now sort them" refer to the right things.
        foreach (var turn in (history ?? []).TakeLast(10))
            messages.Add(new JsonObject { ["role"] = turn.Role, ["content"] = turn.Content });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = prompt });

        var payload = new JsonObject
        {
            ["model"] = _options.Model,
            ["stream"] = false,
            ["think"] = false,
            ["format"] = PlanSchema(),
            ["options"] = new JsonObject { ["temperature"] = 0.2 },
            ["messages"] = messages,
        };

        HttpResponseMessage response;
        try
        {
            response = await _http.PostAsJsonAsync($"{_options.BaseUrl.TrimEnd('/')}/api/chat", payload, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PlannerException(
                $"I can't reach my brain! Start Ollama and run: ollama pull {_options.Model}", ex);
        }

        var body = await response.Content.ReadAsStringAsync(ct);

        // A model picked from the tray may not know the "think" switch at all; ask again without it.
        if (!response.IsSuccessStatusCode && body.Contains("think", StringComparison.OrdinalIgnoreCase))
        {
            payload.Remove("think");
            try
            {
                response = await _http.PostAsJsonAsync($"{_options.BaseUrl.TrimEnd('/')}/api/chat", payload, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new PlannerException(
                    $"I can't reach my brain! Start Ollama and run: ollama pull {_options.Model}", ex);
            }
            body = await response.Content.ReadAsStringAsync(ct);
        }

        if (!response.IsSuccessStatusCode)
        {
            if (body.Contains("not found", StringComparison.OrdinalIgnoreCase))
                throw new PlannerException(
                    $"The model '{_options.Model}' isn't installed. Run: ollama pull {_options.Model}");
            throw new PlannerException($"Ollama returned an error ({(int)response.StatusCode}). Is it running correctly?");
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            var content = doc.RootElement.GetProperty("message").GetProperty("content").GetString() ?? "";
            var plan = JsonSerializer.Deserialize<CleanupPlan>(content);
            if (plan is null)
                return (null, "The response was empty.");
            return (plan.Normalized(), null);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (null, $"The response was not valid JSON: {ex.Message}");
        }
    }

    private const string SystemPrompt =
        "You are Tidy, a friendly desktop pet that helps organize folders. " +
        "You receive a summary of a folder and the user's request. " +
        "Respond ONLY with JSON matching the schema: a list of RULES (not per-file actions) plus a short friendly message. " +
        "Actions: 'move' moves matching files into 'destination' (a relative folder path, created if needed); " +
        "'remove' sends matching files to a recoverable quarantine (never permanent deletion); " +
        "'dedupe' removes duplicate copies, keeping one per group: the oldest by default, or the newest when you set \"keep\":\"newest\" (use 'match' to limit which files, or omit most match fields to dedupe everything); " +
        "'create_folder' just creates 'destination'; " +
        "'remove_empty_folders' deletes the folder's empty subfolders (no match or destination needed). " +
        "Match fields combine with AND: extensions (like ['.jpg','.png']), nameContains, olderThanDays, largerThanMB, pathPrefix (a subfolder: matches files inside that folder, like 'Downloads/Old'). Omit fields you don't need. " +
        "'remove' rules MUST have at least one match criterion naming exactly what to remove (usually extensions); a remove with an empty match is rejected. " +
        "Destinations must be relative paths inside the folder (no absolute paths, no '..'). " +
        "When organizing by file type, use one 'move' rule per category with clear folder names like Images, Documents, Videos, Music, Archives, Programs, and give EVERY file type in the folder a category (e.g. .exe/.msi → Programs, .log/.txt → Documents). " +
        "Only use 'remove_empty_folders' when the user mentions empty folders. " +
        "Reuse the existing folders listed in the summary as destinations when they fit the request; do not create a second folder with a similar name. " +
        "Put 'dedupe' rules before 'move' rules so duplicates are removed first. " +
        "Do the WHOLE job in one plan: if the user asks to create folders and sort files, include both the create_folder and the move rules now — never leave the moving for later. " +
        "A 'move' rule's destination is created automatically, so create_folder alone is almost never the right plan. " +
        "A destination is normally ONE folder name, like 'Images' or 'Source Code'. Only use a path like 'Documents/Work' " +
        "when that folder already exists or the user asks for subfolders, and never repeat a folder name inside its own path. " +
        "The plan runs only after the user approves it, so write 'message' as a proposal of what WILL happen, never as if it is already done. " +
        "If the user is asking a question or chatting rather than requesting changes, answer it in 'message' and return an empty rules list. " +
        "When the user says to get rid of, delete, trash, or clean out files, use action 'remove' — never a 'move' rule to a folder named quarantine, trash, or similar. " +
        "ONLY do what the user asked, nothing more. A follow-up request is about the files it mentions and no others: never add extra rules to re-sort or touch files the request did not mention, especially files that are already organized. " +
        "You CANNOT rename files, open or unzip archives, read file contents, edit files, permanently delete anything (removal always goes to a recoverable quarantine — never claim otherwise), or group files by their individual dates (per-year or per-month folders are impossible: match fields cannot see each file's year). " +
        "If the request needs something you cannot do, say so plainly in 'message' and return \"rules\": [] — an empty list. Never pretend, never approximate with a wrong action, and never silently substitute a different organization than the one asked for. When your message says you cannot do the request, the rules list MUST be empty. " +
        "Examples: asked to unzip an archive → rules: [], message says you cannot unzip (do NOT remove or move the archive). Asked for per-year or per-month folders → rules: [], message says you cannot group by date (do NOT lump the files into one folder instead). " +
        "To move every file into the folder's top level (flatten), use destination \".\". " +
        "Every rule has all fields: put the criteria in 'match' (use {} only for create_folder and remove_empty_folders), " +
        "use destination \"\" for remove, dedupe and remove_empty_folders, and keep \"oldest\" unless a dedupe should keep the newest. " +
        "Prefer a few broad rules over many narrow ones. Keep 'reason' under 12 words.";

    private static string BuildPrompt(string userRequest, ScanResult scan)
    {
        var s = scan.Summary;
        var sb = new StringBuilder();
        sb.AppendLine($"User request: {userRequest}");
        sb.AppendLine();
        sb.AppendLine("Folder summary:");
        sb.AppendLine($"- {s.TotalCount} files, {FormatSize(s.TotalSizeBytes)} total");
        if (s.OldestModifiedUtc is { } oldest && s.NewestModifiedUtc is { } newest)
            sb.AppendLine($"- modified dates range {oldest:yyyy-MM-dd} to {newest:yyyy-MM-dd} (today is {DateTime.UtcNow:yyyy-MM-dd})");
        sb.AppendLine($"- {s.DuplicateGroups.Count} duplicate groups ({s.DuplicateGroups.Sum(g => g.Files.Count - 1)} redundant files)");
        sb.AppendLine($"- {s.EmptyFolders.Count} empty folders");
        sb.AppendLine("- by extension: " + string.Join(", ",
            s.ByExtension.Select(x => $"{x.Extension} x{x.Count} ({FormatSize(x.SizeBytes)})")));
        sb.AppendLine(s.Folders.Count > 0
            ? "- existing folders: " + string.Join(", ", s.Folders.Take(50).Select(f => $"\"{f}\""))
            : "- no subfolders yet");
        sb.AppendLine();

        if (scan.Files.Count <= MaxFullFileList)
        {
            sb.AppendLine("Files (relativePath | ext | size | modified):");
            foreach (var f in scan.Files)
                sb.AppendLine($"{f.RelativePath} | {f.Extension} | {FormatSize(f.SizeBytes)} | {f.ModifiedUtc:yyyy-MM-dd}");
        }
        else
        {
            sb.AppendLine($"The folder has too many files to list; a sample of up to {SamplePerExtension} per extension (relativePath | ext | size | modified):");
            foreach (var group in scan.Files.GroupBy(f => f.Extension))
                foreach (var f in group.Take(SamplePerExtension))
                    sb.AppendLine($"{f.RelativePath} | {f.Extension} | {FormatSize(f.SizeBytes)} | {f.ModifiedUtc:yyyy-MM-dd}");
        }

        return sb.ToString();
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        >= 1024L => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B",
    };

    private static JsonObject PlanSchema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["rules"] = new JsonObject
            {
                ["type"] = "array",
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["action"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("create_folder", "move", "remove", "dedupe", "remove_empty_folders"),
                        },
                        ["match"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["extensions"] = new JsonObject
                                {
                                    ["type"] = "array",
                                    ["items"] = new JsonObject { ["type"] = "string" },
                                },
                                ["nameContains"] = new JsonObject { ["type"] = "string" },
                                ["olderThanDays"] = new JsonObject { ["type"] = "integer" },
                                ["largerThanMB"] = new JsonObject { ["type"] = "number" },
                                ["pathPrefix"] = new JsonObject { ["type"] = "string" },
                            },
                        },
                        ["destination"] = new JsonObject { ["type"] = "string" },
                        ["keep"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray("oldest", "newest"),
                        },
                        ["reason"] = new JsonObject { ["type"] = "string" },
                    },
                    // Every field is required: under constrained decoding qwen3:4b emits little more
                    // than the required fields. With only action+reason required it skipped "match"
                    // (organize-by-type became catch-all moves); with match required it skipped
                    // "destination". Unused fields are filled with "" / {} / "oldest".
                    ["required"] = new JsonArray("action", "match", "destination", "keep", "reason"),
                },
            },
            ["message"] = new JsonObject { ["type"] = "string" },
        },
        ["required"] = new JsonArray("rules", "message"),
    };
}
