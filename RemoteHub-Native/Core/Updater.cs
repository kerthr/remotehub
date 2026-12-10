using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RemoteHub.Core;

/// <summary>
/// Updates from GitHub releases: the latest release of the repository is compared with this build's version,
/// its MSI is downloaded, checked against the SHA-256 digest GitHub publishes for the file, and installed
/// over the current installation (same per-user / per-machine scope and folder).
/// </summary>
public static class Updater
{
    public const string Repo = "kerthr/remotehub";
    public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";
    const string UpgradeCode = "{6B7C2E41-9D3A-4F0B-8E21-5A4C3D2B1F70}";

    public sealed record Release(Version Version, string Tag, string Notes, string PageUrl, string MsiName, string MsiUrl, long MsiSize, string Sha256);

    public static Version Current
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>Internal build number (4th part of the file version; grows with every changed build).</summary>
    public static int BuildNumber => Math.Max(0, typeof(Updater).Assembly.GetName().Version?.Revision ?? 0);

    /// <summary>Short git commit the build was made from ("" when unknown); the working tree may have had edits on top.</summary>
    public static string Commit
    {
        get
        {
            var iv = typeof(Updater).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "";
            var dot = iv.LastIndexOf('.');
            var hash = iv.Contains('+') && dot > iv.IndexOf('+') ? iv[(dot + 1)..] : "";
            return hash.Length >= 7 && hash.All(Uri.IsHexDigit) ? hash[..7] : "";
        }
    }

    /// <summary>Version for people: "2.7.0 (сборка 158, 230ad5d)".</summary>
    public static string Display => BuildNumber > 0
        ? L.F("{0} (сборка {1})", Current, Commit.Length > 0 ? $"{BuildNumber}, {Commit}" : BuildNumber.ToString())
        : Current.ToString();

    static HttpClient NewClient(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RemoteHub", Current.ToString()));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    /// <summary>The latest published release (drafts and pre-releases are not returned by GitHub here).</summary>
    public static async Task<Release> GetLatestAsync(CancellationToken ct = default)
    {
        using var http = NewClient(TimeSpan.FromSeconds(20));
        using var resp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;
        var tag = r.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
        string name = null, url = null, sha = null; long size = 0;
        foreach (var a in r.GetProperty("assets").EnumerateArray())
        {
            var n = a.GetProperty("name").GetString() ?? "";
            if (!n.EndsWith("-x64.msi", StringComparison.OrdinalIgnoreCase)) continue;
            name = n;
            url = a.GetProperty("browser_download_url").GetString();
            size = a.GetProperty("size").GetInt64();
            if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { } ds && ds.StartsWith("sha256:"))
                sha = ds[7..].ToLowerInvariant();
            break;
        }
        return new Release(ver, tag, r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            r.TryGetProperty("html_url", out var h) ? h.GetString() : ReleasesUrl, name, url, size, sha);
    }

    public static bool IsNewer(Release r) => r != null && r.Version > Current;

    /// <summary>Downloads the MSI to a fresh temp folder and checks its SHA-256. Returns the file path.</summary>
    public static async Task<string> DownloadAsync(Release r, IProgress<double> progress, CancellationToken ct)
    {
        if (r.MsiUrl == null) throw new InvalidOperationException(L.T("В релизе нет файла установщика (MSI)."));
        if (r.Sha256 == null) throw new InvalidOperationException(L.T("GitHub не сообщил контрольную сумму файла, установка без проверки отменена."));
        var uri = new Uri(r.MsiUrl);
        if (uri.Scheme != "https" || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.T("Неожиданный адрес загрузки: ") + uri.Host);

        var dir = Path.Combine(Path.GetTempPath(), "RemoteHub-update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Path.GetFileName(r.MsiName));
        using var http = NewClient(TimeSpan.FromMinutes(30));
        using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? r.MsiSize;
        using var sha = SHA256.Create();
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(path))
        {
            var buf = new byte[81920];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                sha.TransformBlock(buf, 0, n, null, 0);
                done += n;
                if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        }
        var got = Convert.ToHexString(sha.Hash).ToLowerInvariant();
        if (got != r.Sha256)
        {
            try { Directory.Delete(dir, true); } catch { }
            throw new InvalidOperationException(L.T("Контрольная сумма скачанного файла не совпала с опубликованной. Файл повреждён или подменён, установка отменена."));
        }
        return path;
    }

    // ------------------------------------------------------------------ how this copy was installed

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder productCode);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern uint MsiGetProductInfo(string product, string property, StringBuilder value, ref uint len);

    static string ProductInfo(string code, string prop)
    {
        uint len = 512; var sb = new StringBuilder((int)len);
        return MsiGetProductInfo(code, prop, sb, ref len) == 0 ? sb.ToString() : null;
    }

    public enum InstallKind { NotInstalled, PerUser, PerMachine }

    /// <summary>Whether the running exe belongs to an MSI installation (and which scope). Portable copies and dev builds: NotInstalled.</summary>
    public static InstallKind Installation()
    {
        if (Environment.GetEnvironmentVariable("RH_UPDATE_DRYRUN") == "1" && Enum.TryParse<InstallKind>(Environment.GetEnvironmentVariable("RH_UPDATE_KIND"), out var forced)) return forced;   // test hook
        if (Store.Portable) return InstallKind.NotInstalled;
        var here = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        try
        {
            for (uint i = 0; ; i++)
            {
                var sb = new StringBuilder(39);
                if (MsiEnumRelatedProducts(UpgradeCode, 0, i, sb) != 0) break;
                var loc = ProductInfo(sb.ToString(), "InstallLocation");
                var type = ProductInfo(sb.ToString(), "AssignmentType");   // 0 = per-user, 1 = per-machine
                // InstallLocation is not always recorded; then trust the exe sitting in the default folders
                bool same = !string.IsNullOrEmpty(loc) ? Path.GetFullPath(loc).TrimEnd('\\').Equals(here, StringComparison.OrdinalIgnoreCase) : LooksInstalled(here);
                if (same) return type == "1" ? InstallKind.PerMachine : InstallKind.PerUser;
            }
        }
        catch { }
        return InstallKind.NotInstalled;
    }

    static bool LooksInstalled(string dir) =>
        dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
        || dir.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), StringComparison.OrdinalIgnoreCase)
        || dir.StartsWith(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Apps"), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Starts the installer and the restart of the program after it; the caller then closes the program.
    /// A per-machine installation asks for administrator rights (UAC); the program is restarted without them.
    /// </summary>
    public static void StartInstall(string msi, InstallKind kind)
    {
        var dir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\');
        var exe = Path.Combine(dir, "RemoteHubNative.exe");
        var log = Path.Combine(Path.GetDirectoryName(msi)!, "install.log");
        var scope = kind == InstallKind.PerMachine ? "ALLUSERS=1" : "MSIINSTALLPERUSER=1 ALLUSERS=2";
        var cmd = Path.Combine(Path.GetDirectoryName(msi)!, "update.cmd");
        // explorer.exe starts the program as the signed-in user even from an elevated script
        // UTF-8 script (paths may contain non-Latin letters); the program is restarted in any case, the log is shown on failure
        var lines = new[]
        {
            "@echo off",
            "chcp 65001 >nul",
            $"msiexec /i \"{msi}\" /passive /norestart {scope} APPLICATIONFOLDER=\"{dir}\" /l*v \"{log}\"",
            "set rc=%errorlevel%",
            $"start \"\" explorer.exe \"{exe}\"",
            $"if not \"%rc%\"==\"0\" if not \"%rc%\"==\"3010\" if not \"%rc%\"==\"1602\" start \"\" notepad.exe \"{log}\"",
        };
        File.WriteAllText(cmd, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
        var psi = new ProcessStartInfo("cmd.exe", $"/c \"{cmd}\"") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden };
        if (kind == InstallKind.PerMachine) psi.Verb = "runas";
        // test hook: RH_UPDATE_DRYRUN=1 prepares everything but does not run the installer
        if (Environment.GetEnvironmentVariable("RH_UPDATE_DRYRUN") == "1") { Process.Start(new ProcessStartInfo("notepad.exe", $"\"{cmd}\"") { UseShellExecute = true }); throw new OperationCanceledException("dry run"); }
        Process.Start(psi);
    }
}
