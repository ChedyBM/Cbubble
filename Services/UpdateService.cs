using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace Cbubble.Services;

/// <summary>A newer release found on GitHub: its version and the release notes.</summary>
public sealed record UpdateInfo(Version Version, string Notes);

/// <summary>
/// Checks the project's GitHub releases for a newer version and, when the user asks, downloads the
/// MSI and upgrades in place. The installer's MajorUpgrade replaces the running version (per-user,
/// no admin). Nothing is downloaded or installed on its own — only from the card or the tray.
/// </summary>
public static class UpdateService
{
    private const string LatestApi = "https://api.github.com/repos/ChedyBM/Cbubble/releases/latest";
    private const string MsiUrl = "https://github.com/ChedyBM/Cbubble/releases/latest/download/Cbubble.msi";

    private static readonly string InstalledExe = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Cbubble", "Cbubble.exe");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    /// <summary>The running version, as Major.Minor.Build (no revision).</summary>
    public static Version Current
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>The latest release if it is newer than what is running, else null (offline, rate-limited, none).</summary>
    public static async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApi);
            req.Headers.UserAgent.ParseAdd("Cbubble-Updater");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var res = await Http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var tag = doc.RootElement.Str("tag_name").TrimStart('v', 'V');
            if (!Version.TryParse(Normalize(tag), out var latest)) return null;
            latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
            if (latest <= Current) return null;
            return new UpdateInfo(latest, doc.RootElement.Str("body"));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>"0.1.6" / "0.1" / "1" -> a 3-part string Version.TryParse accepts.</summary>
    private static string Normalize(string tag)
    {
        var core = tag.Split('-', '+')[0];
        return core.Split('.').Length switch { 1 => core + ".0.0", 2 => core + ".0", _ => core };
    }

    /// <summary>
    /// Downloads the latest MSI and hands off to a tiny helper that waits for Cbubble to exit,
    /// installs the upgrade (/qb, a small progress bar) and relaunches the new version. The caller
    /// then shuts the app down so its exe is free to be replaced. Returns false if the download
    /// failed, in which case nothing was started.
    /// </summary>
    public static async Task<bool> DownloadAndRunAsync()
    {
        try
        {
            var dir = Path.Combine(Path.GetTempPath(), "Cbubble-update");
            Directory.CreateDirectory(dir);
            var msi = Path.Combine(dir, "Cbubble.msi");

            using (var res = await Http.GetAsync(MsiUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!res.IsSuccessStatusCode) return false;
                await using var src = await res.Content.ReadAsStreamAsync();
                await using var dst = File.Create(msi);
                await src.CopyToAsync(dst);
            }

            var exe = File.Exists(InstalledExe) ? InstalledExe : Environment.ProcessPath ?? InstalledExe;
            var cmd = Path.Combine(dir, "apply.cmd");
            File.WriteAllText(cmd,
                "@echo off\r\n" +
                ":wait\r\n" +
                "tasklist /fi \"imagename eq Cbubble.exe\" | find /i \"Cbubble.exe\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
                "msiexec /i \"" + msi + "\" /qb\r\n" +
                "start \"\" \"" + exe + "\"\r\n" +
                "del \"%~f0\"\r\n");

            Process.Start(new ProcessStartInfo
            {
                FileName = cmd,
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
