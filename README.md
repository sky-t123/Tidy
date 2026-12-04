# Tidy

A Windows desktop pet that tidies folders for you. A little cat-alien in a UFO flies around your screen; drag a folder from File Explorer onto it and a chat window beams down below the saucer. Tell it what you want ("organize this by file type and remove duplicates") and a **local** AI model proposes a plan. You review and approve the plan before anything happens, and everything is undoable.

All AI runs on your own PC through [Ollama](https://ollama.com); nothing leaves your machine.

## Requirements

- **Windows 10 (version 1809 or later) or Windows 11.**
- **[Ollama](https://ollama.com/download)** with the default model, about 2.5 GB:

  ```powershell
  ollama pull qwen3:4b
  ```

  A GPU makes planning faster but isn't required.
- **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** to build Tidy. The published exe (below) includes .NET, so the PC that runs it doesn't need it.

## Install and run

Clone this repository, then from its folder either build a standalone exe (recommended for everyday use) or run it straight from source.

### Option A: standalone exe

```powershell
powershell -ExecutionPolicy Bypass -File tools\publish.ps1
```

This creates `dist\Tidy.exe`, a single precompiled file of about 90 MB, plus `dist\appsettings.json`. Double-click `dist\Tidy.exe` to start it. To have Tidy start when you sign in, right-click its tray icon and tick **Start with Windows**.

After pulling new changes, run the script again. It stops a running copy from `dist` first and keeps your edited `appsettings.json`.

### Option B: from source

```powershell
dotnet run --project Tidy.App
```

## Using Tidy

1. **Drop a folder** from File Explorer onto the UFO. Tidy scans it and the chat window beams down below the saucer, with a short summary of what's inside.
2. **Ask** for what you want, for example *"Organize this by file type and remove duplicates"*, *"Move installers older than 90 days into an Old Installers folder"* or *"How many duplicates are there?"*.
3. **Review the plan.** Each step is numbered with a checkbox. Expand a step to see every file and where it will land, including " (2)" renames when a name is already taken. Untick anything you want left alone; **all / none** select everything or nothing.
4. **Apply.** Tidy does the plan, then rescans the folder so you can ask for more.
5. **Undo** at any time:
   - the **Undo** button in the chat undoes the cleanup you just did;
   - the **clock button** in the chat's title bar lists that folder's earlier cleanups, so you can undo an older one;
   - the tray menu's **Undo last cleanup** and **Recent cleanups** work even when no chat is open.

   Cleanups of the same folder are undone newest first; Tidy greys out an older one until the newer one is undone, and tells you why.

You can drag the UFO around with the mouse. While a chat is open, dragging either the UFO or the chat moves both.

### What Tidy can and can't do

It can create folders, move files (including flattening subfolders), remove files to quarantine, remove duplicate copies (keeping the oldest or newest), and delete empty folders. It won't rename files, unzip archives, sort by date into per-year folders, pick files by being newer or smaller (only older or bigger), or delete anything permanently. When you ask for one of those, it says so instead of guessing.

When sorting, Tidy only moves the loose files at the top of the folder and leaves your existing subfolders alone (so a project folder inside it stays in one piece). Say *"including subfolders"* or *"flatten"* if you want files inside them moved too.

### Folders Tidy refuses

To keep your system safe, Tidy won't touch drive roots (`C:\`), Windows, Program Files, ProgramData, anything in AppData, your user-profile folder itself or anything above it, or any folder that is or contains a git repository. Subfolders of your profile, like Downloads or Documents, are fine.

### Tray menu

Right-click the UFO icon in the notification area:

- **Undo last cleanup** and **Recent cleanups**: undo from anywhere.
- **Open quarantine folder**: everything Tidy "removed" lives here, grouped by cleanup.
- **Send quarantine older than 30 days to Recycle Bin…** and **Send all quarantine to Recycle Bin…**: free up space. Both always ask first and use the Recycle Bin, so files can still be restored from there.
- **Model**: switch between the AI models you have installed in Ollama.
- **Start with Windows**: start Tidy when you sign in.
- **Quit**.

### Try it safely first

Generate a messy practice folder and drop that onto the UFO instead of a real one:

```powershell
powershell -ExecutionPolicy Bypass -File tools\make-sandbox.ps1
```

It's created at `%TEMP%\TidySandbox`; run the script again to reset it.

## Configuration

- **`appsettings.json`** (next to the exe, or `Tidy.App\appsettings.json` from source): the Ollama address and default model.

  ```json
  { "Ollama": { "BaseUrl": "http://localhost:11434", "Model": "qwen3:4b" } }
  ```

- **Model menu**: a model picked from the tray is remembered in `%LOCALAPPDATA%\Tidy\settings.json` and wins over `appsettings.json`. Every model goes through the same safety checks, but plans were tuned on `qwen3:4b`; larger models usually plan better.

### Where Tidy keeps its data

| What | Where |
|---|---|
| Cleanup logs (used for undo) | `%LOCALAPPDATA%\Tidy\Logs` |
| Quarantined ("removed") files | `%LOCALAPPDATA%\Tidy\Quarantine` |
| Settings from the tray | `%LOCALAPPDATA%\Tidy\settings.json` |
| Start with Windows entry | `HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run`, value `Tidy` |

To uninstall: untick **Start with Windows**, quit Tidy, delete the `dist` folder (or the clone), and delete `%LOCALAPPDATA%\Tidy` once you're sure you don't need anything in quarantine.

## Troubleshooting

- **The UFO says it can't reach Ollama.** Start Ollama (from the Start menu, or `ollama serve`). If Ollama is installed in its default location, Tidy starts it for you at launch. If you changed `BaseUrl`, check that address responds: `curl.exe http://localhost:11434/api/tags`.
- **The UFO says the model isn't installed.** Run `ollama pull qwen3:4b`, or pick an installed model from the tray's **Model** menu.
- **Planning is slow.** The first request loads the model into memory, which can take a while on CPU. Later requests are faster.
- **"I can't do that" for a reasonable request.** Rephrase it in terms of the actions above (folders, moves, quarantine, duplicates, empty folders). A larger model also helps.
- **The build fails with "file is locked".** Tidy is running; quit it from the tray first.
- **"Location is not available" when opening the quarantine.** Tidy was started by another app's packaged process, which hides its files. Current versions detect this and restart themselves; if you see it, quit Tidy and start it again from Explorer.

## Building from source

```powershell
dotnet build
dotnet run --project Tidy.App
```

Try changes on the sandbox folder (see [Try it safely first](#try-it-safely-first)), never on real folders.

## Architecture

```
drop → scan → plan → review → execute → undo
```

- **Tidy.App** (WPF): the pet (`Views/PetCanvas`, drawn in code; replaceable with sprite art), the chat window that beams down under the UFO (`Beam/`), the plan-review UI, and the tray icon.
- **Tidy.Core** (no WPF): the whole pipeline.
  - `Scanning/FolderScanner`: recursive enumeration (skips hidden/system/inaccessible items), SHA-256 duplicate detection within same-size groups, folder summary.
  - `Planning/OllamaPlanner`: sends the request, a folder summary and a compact file list (sampled per extension above ~300 files) to Ollama (`/api/chat`, structured JSON output). The model returns **rules**, not per-file actions.
  - `Planning/PlanValidator`: rejects unknown actions and destinations that are absolute, contain `..`, or resolve outside the dropped folder. Invalid plans are retried once with the errors included.
  - `Planning/RuleExpander`: C# decides which files each rule matches; earlier rules claim files first, so no two rules touch the same file.
  - `Execution/Executor`: performs operations, logging each one to `%LOCALAPPDATA%\Tidy\Logs\<sessionId>.json` **before** performing it; auto-renames on name conflicts; skips and reports locked files.
  - `Execution/UndoService`: replays the log in reverse: restores moves, pulls quarantined files back, deletes created folders if empty.

## Safety design

- **Never deletes.** "Remove" moves files to `%LOCALAPPDATA%\Tidy\Quarantine\<sessionId>\`, preserving relative paths. Clearing quarantine (tray menu, always confirmed) sends it to the Windows **Recycle Bin**, never a permanent delete; afterwards undo still restores moves and tells you which files to fetch from the bin. Only Tidy's own logs of fully undone cleanups are deleted (after 90 days).
- **Nothing happens without approval.** The AI only ever produces a plan; you see every rule, expandable to every file, before Apply.
- **One operation at a time.** Cleanups and undos share a process-wide gate, so an undo can't replay a log that's still being written.
- **Write-ahead log.** Every operation is journaled before it runs, so even a crash mid-cleanup can be undone.
- **Blocked locations** (single list in `Tidy.Core/BlockedPaths.cs`): see [Folders Tidy refuses](#folders-tidy-refuses). A junction or symlink is judged by its real target. Folders *under* `%TEMP%` are allowed, since they're disposable and the sandbox lives there.
- **Links are never followed.** The scanner doesn't enter or list junctions/directory symlinks inside the dropped folder, and the validator rejects destinations that pass through one.
- **Validator** confines every destination to the dropped folder (no absolute paths, no `..`, no invalid or reserved Windows names).

## Model guardrails

Small local models misuse the rule vocabulary in predictable ways; Tidy defends in code, not just in the prompt:

- A `move` to a folder named quarantine/trash/recycle is rejected: the model must use `remove` (real, recoverable quarantine).
- A `remove` with no match criteria (which would quarantine *every* file) is rejected, including criteria that filter nothing (`pathPrefix: "."`, `olderThanDays: 0`, `largerThanMB: 0`, wildcards).
- A request containing unzip/extract plus a plan that removes or moves the archive is rejected: the model can't unzip, and must not "clean up" the archive as a substitute.
- `remove`/`dedupe` when neither the request nor the assistant's last reply is about removing anything is rejected (seen: "organize by year" → quarantine every .txt).
- A "by year/month" request with `move` rules is rejected (match fields can't see each file's date).
- Several `move` rules where one has no criteria is rejected (it would swallow every file).
- A destination that repeats a folder name inside itself (`Source Code Files/Source Code Files (C Files)/…`) is rejected; a new folder-inside-a-folder nobody asked for (`Source Code/Code Files`) is a soft issue that earns the retry and a note if it stays.
- A destination that looks like a file name (`vacation1.jpg`) is rejected: it's a rename attempt.
- An organize-by-type (or by-extension) request whose plan puts every file into one folder is rejected: that only moves the clutter one level down.
- Sorting leaves files inside existing subfolders alone unless the request mentions subfolders (a project folder once lost 5 of its 6 files to an organize-by-type plan).
- A request for recent or small files is refused if the plan picks files by age or size: the rule fields can only mean older or bigger, and the model used them backwards.
- A new folder inside an existing one (`Pictures/Documents`) is a soft issue, like other unasked nesting.
- A new folder that means the same as one you already have (`Photos` next to `Pictures`) is a soft issue: the model is asked to reuse the existing folder, and if it doesn't, Tidy points the plan at the existing folder itself and says so.
- A new folder with the same name as the folder being tidied (`Source Code\Source Code`) is a soft issue: retried, then noted if it stays.
- **Soft issues** (safe but not what was asked) also earn the retry, but never cause a refusal: an unasked `remove_empty_folders` is stripped, loose file types an organize-by-type plan skips are named in a note, and a plan that removes files while its message says "permanent" gets a fixed quarantine caveat. If the retry breaks something the first plan got right, the first plan is offered.
- Known impossible requests (per-year folders, unzip, rename) get a specific refusal instead of a generic one.
- Every rule field is **required** in the JSON schema: under constrained decoding `qwen3:4b` emits little more than the required fields, and with `match` optional it silently dropped all criteria.
- Rejections feed a one-shot retry with the errors quoted; if the retry also fails, you get a friendly refusal and nothing is touched.

## Known limitations

- Plan quality is whatever the model produces. `qwen3:4b` occasionally substitutes something plausible for an impossible request; the plan review is the last line of defense, and nothing runs without approval.
- `remove_empty_folders` deletes folders that were empty at scan time; folders emptied by the same plan's moves are caught on the next request (the folder is rescanned after every apply).
- Undo restores files and contents exactly, but creation times of moved files may differ.
- One chat at a time; dropping a new folder closes the current chat.

## License

[MIT](LICENSE)
