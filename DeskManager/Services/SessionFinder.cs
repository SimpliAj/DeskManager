using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DeskManager.Services;

/// Pid is set while the session is open in a terminal. Without an Id it stands for a new session.
public record AiSession(string Program, string Id, string Title, string Folder, string Status, int Pid = 0, long Tokens = 0, long TokensToday = 0);

/// Finds the sessions AI assistants keep on the PC. Only title, folder, time and token counts are used.
public static class SessionFinder
{
    private const int Max = 40, Head = 256 * 1024, Tail = 256 * 1024;

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static List<AiSession> Find() => Find(Path.Combine(Home, ".claude"), Path.Combine(Home, ".codex"), DateTime.Now, IsRunning, ClaudeUsage.Default);

    public static List<AiSession> Find(string claude, string codex, DateTime now, Func<int, bool> isRunning, ClaudeUsage? usage = null)
    {
        var open = Open(Path.Combine(claude, "sessions"), isRunning);
        return Files(Path.Combine(claude, "projects"), "*.jsonl", 1).Select(f => (File: f, Read: (Func<string, AiSession?>)Claude))
            .Concat(Files(Path.Combine(codex, "sessions"), "rollout-*.jsonl", 4).Select(f => (File: f, Read: (Func<string, AiSession?>)Codex)))
            .OrderByDescending(f => f.File.LastWriteTime).Take(Max)
            .Select(f =>
            {
                try
                {
                    if (f.Read(f.File.FullName) is not { } session) return null;
                    if (session.Program == "claude" && usage?.Tokens(f.File.FullName, now) is { } tokens) session = session with { Tokens = tokens.Total, TokensToday = tokens.Today };
                    return open.TryGetValue(session.Id, out var o) ? session with { Pid = o.Pid, Status = o.Status }
                        : session with { Status = Ago(f.File.LastWriteTime, now) };
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            })
            .OfType<AiSession>().OrderBy(s => s.Pid == 0).ToList();
    }

    private static IEnumerable<FileInfo> Files(string folder, string pattern, int depth) => !Directory.Exists(folder) ? [] :
        new DirectoryInfo(folder).EnumerateFiles(pattern, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = depth, IgnoreInaccessible = true });

    private static AiSession? Claude(string file)
    {
        var id = Path.GetFileNameWithoutExtension(file);
        string? folder = null, prompt = null, title = null, ownTitle = null;
        foreach (var line in Lines(file, fromEnd: false))
        {
            if (Text(line, "entrypoint") is "sdk-cli" or "sdk-ts" or "sdk-py" or "claude-desktop") return null; // not from a terminal
            folder ??= Text(line, "cwd");
            if (prompt == null && Text(line, "type") == "user" && line.TryGetProperty("message", out var message)) prompt = Prompt(message);
            if (folder != null && prompt != null) break;
        }
        // The title is repeated while the session goes on, so the newest one is near the end.
        foreach (var line in Lines(file, fromEnd: true, "-title\""))
        {
            title = Text(line, "aiTitle") ?? title;
            ownTitle = Text(line, "customTitle") ?? ownTitle;
        }
        return Create("claude", id, ownTitle ?? title ?? prompt, folder);
    }

    private static AiSession? Codex(string file)
    {
        string? id = null, folder = null, prompt = null;
        foreach (var line in Lines(file, fromEnd: false))
        {
            if (!line.TryGetProperty("payload", out var data) || data.ValueKind != JsonValueKind.Object) continue;
            if (Text(line, "type") == "session_meta")
            {
                if (Text(data, "source") == "exec") return null;
                (id, folder) = (Text(data, "id"), Text(data, "cwd"));
            }
            else if (Text(data, "role") == "user") prompt = Prompt(data);
            if (prompt != null) break;
        }
        return Create("codex", id, prompt, folder);
    }

    /// The id ends up in a command line, so nothing but an id is let through.
    private static AiSession? Create(string program, string? id, string? title, string? folder) =>
        !Guid.TryParseExact(id, "D", out _) || folder == null ? null : new AiSession(program, id, title ?? new DirectoryInfo(folder).Name, folder, "");

    private static Dictionary<string, (int Pid, string Status)> Open(string folder, Func<int, bool> isRunning)
    {
        var open = new Dictionary<string, (int, string)>();
        foreach (var file in Files(folder, "*.json", 0))
            foreach (var line in Lines(file.FullName, fromEnd: false))
                if (Text(line, "sessionId") is { } id && line.TryGetProperty("pid", out var p) && p.TryGetInt32(out int pid) && isRunning(pid))
                    open[id] = (pid, Text(line, "status") switch { "busy" => "working", "waiting" => "needs you", _ => "open" });
        return open;
    }

    private static bool IsRunning(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.ProcessName is "claude" or "node"; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    /// Reads only the start or the end, because sessions can be very large. Cut lines are skipped.
    private static IEnumerable<JsonElement> Lines(string file, bool fromEnd, string with = "")
    {
        string text;
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fromEnd) stream.Position = Math.Max(0, stream.Length - Tail);
            var bytes = new byte[fromEnd ? Tail : Head];
            text = Encoding.UTF8.GetString(bytes, 0, stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }

        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith('{') || !line.Contains(with)) continue;
            JsonElement json;
            try { json = JsonDocument.Parse(line).RootElement; }
            catch (JsonException) { continue; }
            yield return json;
        }
    }

    private static string? Text(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// The first thing the person typed. Text the assistant added itself starts with a tag or a heading.
    private static string? Prompt(JsonElement message)
    {
        var text = Text(message, "content");
        if (text == null && message.TryGetProperty("content", out var parts) && parts.ValueKind == JsonValueKind.Array)
            text = parts.EnumerateArray().Select(p => p.ValueKind == JsonValueKind.Object ? Text(p, "text") : null).FirstOrDefault(t => t != null);
        text = text?.Trim().Split('\n')[0].Trim();
        return string.IsNullOrEmpty(text) || text[0] is '<' or '#' ? null : text.Length > 60 ? text[..60] + "…" : text;
    }

    public static string Ago(DateTime time, DateTime now) => (now - time) switch
    {
        { TotalMinutes: < 1 } => "just now",
        { TotalHours: < 1 } t => $"{(int)t.TotalMinutes} min ago",
        { TotalHours: < 12 } t => $"{(int)t.TotalHours} h ago",
        _ when time.Date == now.Date => "today",
        _ when time.Date == now.Date.AddDays(-1) => "yesterday",
        _ => time.ToString(time.Year == now.Year ? "d MMM" : "d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
    };

    // ─── Starting ───────────────────────────────────────────────────────────

    public static string? ProgramPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Append(Path.Combine(Home, @".local\bin"))
            .SelectMany(dir => new[] { ".exe", ".cmd" }.Select(end => Path.Combine(dir.Trim('"'), program + end))).FirstOrDefault(File.Exists);

    /// Opens a terminal in the session's folder. Returns an error text if that isn't possible.
    public static string? Start(AiSession session)
    {
        var name = session.Program == "codex" ? "Codex" : "Claude Code";
        if (ProgramPath(session.Program) is not { } path) return $"{name} wasn't found on this PC.";
        if (!Directory.Exists(session.Folder)) return $"The folder of this session is gone: {session.Folder}";
        var args = session.Id == "" ? "" : (session.Program == "codex" ? "resume " : "--resume ") + session.Id;
        try { Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, WorkingDirectory = session.Folder }); return null; }
        catch (Win32Exception e) { return $"Couldn't start {name}: {e.Message}"; }
    }
}
