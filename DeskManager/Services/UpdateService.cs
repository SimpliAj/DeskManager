using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;

namespace DeskManager.Services;

public static class UpdateService
{
    private const string ReleasesUrl = "https://api.github.com/repos/SimpliAj/DeskManager/releases";
    private static readonly HttpClient Client = CreateClient();

    public static Version Current { get; } = new(typeof(UpdateService).Assembly.GetName().Version!.ToString(3));

    /// All published versions, newest first. null = GitHub can't be reached.
    public static async Task<List<ReleaseInfo>?> GetReleasesAsync()
    {
        try { return ReleaseInfo.Parse(await Client.GetStringAsync(ReleasesUrl)); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return null; }
    }

    /// Downloads the installer, checks it against GitHub's checksum and starts it. The installer closes and reopens DeskManager.
    /// Returns an error message, or null if the installer is running.
    public static async Task<string?> InstallAsync(ReleaseInfo release, Action<int> progress)
    {
        if (release.SetupUrl == null || release.Sha256 == null) return "This version has no installer to check. Get it from the download page.";
        var file = Path.Combine(Path.GetTempPath(), $"DeskManager-Setup-{release.Version}.exe");
        try
        {
            using var response = await Client.GetAsync(release.SetupUrl, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? 0, done = 0;
            await using (var source = await response.Content.ReadAsStreamAsync())
            await using (var target = File.Create(file))
            {
                var buffer = new byte[81920];
                for (int n; (n = await source.ReadAsync(buffer)) > 0;)
                {
                    await target.WriteAsync(buffer.AsMemory(0, n));
                    done += n;
                    if (total > 0) progress((int)(done * 100 / total));
                }
            }

            await using (var check = File.OpenRead(file))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(check)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    check.Close();
                    File.Delete(file);
                    return "The download was damaged. Try again.";
                }

            Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true });
            return null;
        }
        catch (Win32Exception) { return "The update needs permission to install. Try again and choose Yes."; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { return "The download failed. Check your connection and try again."; }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.Add("User-Agent", "DeskManager");
        return client;
    }
}
