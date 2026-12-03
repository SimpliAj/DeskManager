using System.Text.Json;

namespace DeskManager.Services;

public record ReleaseInfo(Version Version, string Notes, string PageUrl, string? SetupUrl, string? Sha256)
{
    /// Reads GitHub's release list. Drafts, previews and tags that aren't versions are left out.
    public static List<ReleaseInfo> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var releases = new List<ReleaseInfo>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.GetProperty("draft").GetBoolean() || r.GetProperty("prerelease").GetBoolean()) continue;
            if (!Version.TryParse(r.GetProperty("tag_name").GetString()?.TrimStart('v'), out var version)) continue;

            var setup = r.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == "DeskManager-Setup.exe");
            string? Asset(string key) => setup.ValueKind == JsonValueKind.Object && setup.TryGetProperty(key, out var v) ? v.GetString() : null;

            releases.Add(new ReleaseInfo(version, r.GetProperty("body").GetString() ?? "", r.GetProperty("html_url").GetString()!,
                Asset("browser_download_url"), Asset("digest")?.Replace("sha256:", "")));
        }
        return releases.OrderByDescending(r => r.Version).ToList();
    }
}
