using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskManager.Services;

public record UsageLimit(string Name, double Percent, DateTime Resets)
{
    public string Used => $"{Name} {Percent:0}%";
    public string Until => "resets " + Resets.ToString(Resets.Date == DateTime.Today ? "HH:mm" : "ddd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
}

/// Tokens come from the session files. Claude Code tells the limits only to its status line, so a copy of that is kept in a file.
public class ClaudeUsage(string claude)
{
    private const string FileName = "deskmanager-status.json", Copy = $"tee \"$HOME/.claude/{FileName}\"", Only = Copy + " > /dev/null", Before = Copy + " | (", After = ")";

    public static readonly ClaudeUsage Default = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"));

    private readonly Dictionary<string, FileTokens> _files = [];
    private readonly Dictionary<string, UsageLimit> _limits = [];

    private class FileTokens
    {
        public long Read, Total, LastTokens;
        public string? LastId;
        public Dictionary<DateTime, long> Days = [];
    }

    // ─── Tokens ─────────────────────────────────────────────────────────────

    /// What Claude wrote in this session, including its helpers.
    public (long Total, long Today) Tokens(string sessionFile, DateTime today)
    {
        lock (_files)
        {
            var helpers = Path.ChangeExtension(sessionFile, null);
            var files = (Directory.Exists(helpers) ? Directory.EnumerateFiles(helpers, "*.jsonl", SearchOption.AllDirectories) : []).Append(sessionFile).Select(Update).ToList();
            return (files.Sum(f => f.Total), files.Sum(f => f.Days.GetValueOrDefault(today.Date)));
        }
    }

    /// Session files only grow, so only the new part is read.
    private FileTokens Update(string file)
    {
        if (!_files.TryGetValue(file, out var tokens)) _files[file] = tokens = new();
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length < tokens.Read) _files[file] = tokens = new();
            if (length == tokens.Read) return tokens;
            stream.Position = tokens.Read;
            using var reader = new StreamReader(stream, Encoding.UTF8, false);
            while (reader.ReadLine() is { } line)
            {
                long end = tokens.Read + Encoding.UTF8.GetByteCount(line) + 1;
                if (end > length) break; // still being written
                tokens.Read = end;
                if (line.Contains("\"output_tokens\"")) Add(tokens, line);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return tokens;
    }

    private static void Add(FileTokens tokens, string line)
    {
        try
        {
            var json = JsonNode.Parse(line) as JsonObject;
            if (json?["message"] is not JsonObject message || message["usage"] is not JsonObject usage || (string?)json["timestamp"] is not { } time) return;
            // An answer is stored in several lines, each with the count of the whole answer.
            long count = (long?)usage["output_tokens"] ?? 0;
            var id = (string?)message["id"];
            long added = id != null && id == tokens.LastId ? count - tokens.LastTokens : count;
            (tokens.LastId, tokens.LastTokens) = (id, count);
            var day = DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture).Date;
            tokens.Total += added;
            tokens.Days[day] = tokens.Days.GetValueOrDefault(day) + added;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
    }

    public static string Short(long count) => count switch
    {
        >= 999_950 => (count / 1e6).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "M",
        >= 1000 => $"{count / 1000}k",
        _ => count.ToString()
    };

    // ─── Limits ─────────────────────────────────────────────────────────────

    public List<UsageLimit> Limits(DateTime now)
    {
        lock (_limits)
        {
            try
            {
                if (Connected && JsonNode.Parse(File.ReadAllText(Path.Combine(claude, FileName)))?["rate_limits"] is JsonObject limits)
                    foreach (var (key, name) in new[] { ("five_hour", "5 hours"), ("seven_day", "Week") })
                        if (limits[key] is JsonObject limit && (double?)limit["used_percentage"] is { } used && (long?)limit["resets_at"] is { } resets)
                        {
                            var found = new UsageLimit(name, used, DateTimeOffset.FromUnixTimeSeconds(resets).LocalDateTime);
                            // Several open sessions write here, and an idle one still has old numbers.
                            if (!_limits.TryGetValue(key, out var known) || found.Resets > known.Resets || found.Resets == known.Resets && found.Percent > known.Percent) _limits[key] = found;
                        }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
            return _limits.Values.Where(l => l.Resets > now).OrderBy(l => l.Name).ToList();
        }
    }

    private static bool HasBash =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(dir => dir.Trim('"'))
            .Where(dir => File.Exists(Path.Combine(dir, "git.exe"))).Select(dir => Path.Combine(dir, @"..\bin\bash.exe"))
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Git\bin\bash.exe")).Any(File.Exists);

    private string Settings => Path.Combine(claude, "settings.json");

    public bool Connected
    {
        get
        {
            try { return File.Exists(Settings) && File.ReadAllText(Settings).Contains(FileName); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// Puts the copy in front of the person's own status line, which keeps working, or takes it out again. Returns an error text if that isn't possible.
    public string? Connect(bool on)
    {
        if (on == Connected) return null;
        if (on && !HasBash) return "This needs Git for Windows, because Claude Code runs its status line with it.";
        try
        {
            var settings = File.Exists(Settings) ? JsonNode.Parse(File.ReadAllText(Settings)) as JsonObject : [];
            if (settings == null) return "Claude Code's settings couldn't be read.";
            var line = settings["statusLine"] as JsonObject;
            var command = (string?)line?["command"] ?? "";
            if (on)
            {
                line ??= new JsonObject { ["type"] = "command" };
                line["command"] = command == "" ? Only : Before + command + After;
                if (line.Parent == null) settings["statusLine"] = line;
            }
            else if (command == Only) settings.Remove("statusLine");
            else if (command.StartsWith(Before) && command.EndsWith(After)) line!["command"] = command[Before.Length..^After.Length];
            else return "The status line was changed by hand. Remove the DeskManager part in Claude Code's settings.json.";

            Directory.CreateDirectory(claude);
            var temp = Settings + ".deskmanager";
            File.WriteAllText(temp, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            File.Move(temp, Settings, true);
            if (!on) { File.Delete(Path.Combine(claude, FileName)); lock (_limits) _limits.Clear(); }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return "Claude Code's settings couldn't be changed: " + e.Message; }
    }
}
