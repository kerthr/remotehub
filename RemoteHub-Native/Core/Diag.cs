using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace RemoteHub.Core;

/// <summary>
/// Journal of the last events (connections, errors, Bitwarden, updates). It lives only in memory and is never written
/// to disk by itself: the user saves it in an error report. No passwords, keys, terminal contents or host names
/// go in here: every line passes <see cref="Scrub"/>, sessions are named by protocol and a short id.
/// </summary>
public static class Diag
{
    const int Max = 500;
    static readonly Queue<string> _q = new();
    static readonly object _lock = new();

    public static void Info(string area, string text) => Add("INFO", area, text);
    public static void Warn(string area, string text) => Add("WARN", area, text);
    public static void Error(string area, string text, Exception ex = null) =>
        Add("ERROR", area, ex == null ? text : $"{text}: {ex.GetType().Name}: {ex.Message}");

    static void Add(string level, string area, string text)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} [{area}] {Scrub(text)?.Replace("\r", " ").Replace("\n", " ")}";
        lock (_lock)
        {
            _q.Enqueue(line);
            while (_q.Count > Max) _q.Dequeue();
        }
    }

    public static string[] Snapshot() { lock (_lock) return _q.ToArray(); }

    /// <summary>
    /// Removes host names and addresses: the hosts of all sessions, the Bitwarden server and any IPv4 address
    /// (except 127.x) become &lt;host&gt; / &lt;ip&gt;. Used for the journal and for every log written to disk.
    /// </summary>
    public static string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var hosts = new List<string>();
        try
        {
            foreach (var s in Store.Root.AllSessions())
                if (!string.IsNullOrWhiteSpace(s.Host)) hosts.Add(s.Host.Trim());
            if (Uri.TryCreate(Store.Settings.BitwardenServer ?? "", UriKind.Absolute, out var bw)) hosts.Add(bw.Host);
        }
        catch { }
        foreach (var h in hosts.Where(h => h.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(h => h.Length))
            text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}_.-]){Regex.Escape(h)}(?![\p{{L}}\p{{N}}_-])", "<host>", RegexOptions.IgnoreCase);
        return Regex.Replace(text, @"(?<![\d.])\d{1,3}(\.\d{1,3}){3}(?![\d.])", m => m.Value.StartsWith("127.") || m.Value == "0.0.0.0" ? m.Value : "<ip>");
    }
}

/// <summary>Builds the error report: a zip with system info, the journal, logs, settings and the session list.</summary>
public static class Report
{
    public record Entry(string Name, string Text);

    public static List<Entry> Collect(string errorText, bool anonymize)
    {
        var list = new List<Entry> { new("system.txt", SystemInfo()) };
        if (!string.IsNullOrWhiteSpace(errorText)) list.Add(new("error.txt", Diag.Scrub(errorText.Trim()) + "\n"));
        var journal = Diag.Snapshot();
        list.Add(new("journal.txt", journal.Length == 0 ? "(empty)\n" : string.Join("\n", journal) + "\n"));
        foreach (var f in new[] { "error.log", "rdp.log" })
        {
            var t = Tail(Path.Combine(Store.Dir, f), 256 * 1024);
            if (t != null) list.Add(new(f, Diag.Scrub(t)));
        }
        var upd = LastUpdateDir();
        if (upd != null)
        {
            var log = Tail(Path.Combine(upd, "install.log"), 512 * 1024);
            if (log != null) list.Add(new("update-install.log", Diag.Scrub(log)));
            var cmd = Tail(Path.Combine(upd, "update.cmd"), 16 * 1024);
            if (cmd != null) list.Add(new("update.cmd.txt", cmd));
        }
        list.Add(new("settings.json", Diag.Scrub(SettingsText())));
        list.Add(new("sessions.txt", SessionsText()));
        if (anonymize)
        {
            var a = new Anonymizer();
            list = list.Select(e => e with { Text = a.Apply(e.Text) }).ToList();
        }
        return list;
    }

    public static void SaveZip(string path, List<Entry> entries)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var e in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(e.Name).Open(), new UTF8Encoding(true));
            w.Write(e.Text);
        }
    }

    static string SystemInfo()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"RemoteHub {Updater.Current}, build {Updater.BuildNumber} {Updater.Commit}".TrimEnd());
        sb.AppendLine($"Report time: {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Windows: {RuntimeInformation.OSDescription} ({Environment.OSVersion.Version}), {RuntimeInformation.OSArchitecture}");
        sb.AppendLine($".NET: {RuntimeInformation.FrameworkDescription}, process {RuntimeInformation.ProcessArchitecture}");
        sb.AppendLine($"Interface language: {L.Lang} (setting: \"{Store.Settings.Language}\"), Windows UI culture: {System.Globalization.CultureInfo.CurrentUICulture.Name}");
        string kind;
        try { kind = Updater.Installation().ToString(); } catch (Exception ex) { kind = "? " + ex.Message; }
        sb.AppendLine($"Installation: {kind}, portable: {Store.Portable}");
        sb.AppendLine($"Program folder: {AppContext.BaseDirectory}");
        sb.AppendLine($"Data folder: {Store.Dir}");
        var up = DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime;
        sb.AppendLine($"Running for: {(int)up.TotalHours} h {up.Minutes} min {up.Seconds} s");
        try
        {
            foreach (var s in Screen.AllScreens)
                sb.AppendLine($"Screen: {s.Bounds.Width}x{s.Bounds.Height} at {s.Bounds.X},{s.Bounds.Y}{(s.Primary ? " (primary)" : "")}");
        }
        catch { }
        string bw;
        try { bw = Bitwarden.FindCli() ?? "not found"; } catch (Exception ex) { bw = "? " + ex.Message; }
        sb.AppendLine($"Bitwarden CLI: {bw}");
        sb.AppendLine($"SSH agent pipe: {(SshAgent.Available ? "yes" : "no")}");
        return sb.ToString();
    }

    static string SettingsText()
    {
        try
        {
            var node = JsonNode.Parse(JsonSerializer.Serialize(Store.Settings, Store.JsonOpts))!.AsObject();
            // secrets and history never go into a report
            foreach (var k in new[] { "History", "KnownHosts", "MasterPublicKey", "MasterPrivateKey", "Bounds", "InstallId", "TelemetryLast" }) node.Remove(k);
            return node.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        }
        catch (Exception ex) { return "error: " + ex.Message + "\n"; }
    }

    static string SessionsText()
    {
        var sb = new StringBuilder();
        void Walk(FolderNode f, string path)
        {
            foreach (var s in f.Sessions)
            {
                var src = string.IsNullOrEmpty(s.CredSource) ? "local" : s.CredSource;
                // neither the host nor the name (a name is often the host): sessions are known by a short id
                var target = s.Protocol switch
                {
                    Protocol.Local => "local",
                    Protocol.Serial => $"{s.SerialPort} {s.BaudRate}",
                    _ => $"port {s.Port}, login {(string.IsNullOrEmpty(s.Username) ? "empty" : "set")}{(string.IsNullOrEmpty(s.Domain) ? "" : ", domain set")}"
                };
                sb.AppendLine($"session {s.Id[..Math.Min(6, s.Id.Length)]} | {s.Protocol} | {target} | password: {(s.PasswordEnc != null ? "saved" : "not saved")}, source: {src}" +
                              $"{(s.UseKey ? ", key file" : "")}{(s.UseAgent ? ", SSH agent" : "")}{(s.BitwardenItemId != null ? ", Bitwarden item chosen" : "")}" +
                              $"{(s.CredProfileId != null ? ", profile" : "")}{(s.Forwards.Count > 0 ? $", tunnels: {s.Forwards.Count}" : "")}");
            }
            foreach (var sub in f.Folders) Walk(sub, path + sub.Name + " / ");
        }
        try { Walk(Store.Root, ""); } catch (Exception ex) { sb.AppendLine("error: " + ex.Message); }
        return sb.Length == 0 ? "(no sessions)\n" : sb.ToString();
    }

    static string Tail(string path, int maxChars)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string t;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var r = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                t = r.ReadToEnd();
            return t.Length <= maxChars ? t : "…\n" + t[^maxChars..];
        }
        catch (Exception ex) { return "error reading the file: " + ex.Message + "\n"; }
    }

    static string LastUpdateDir()
    {
        try
        {
            return new DirectoryInfo(Path.GetTempPath()).GetDirectories("RemoteHub-update-*")
                .OrderByDescending(d => d.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }
        catch { return null; }
    }

    /// <summary>Replaces addresses, logins, session names, e-mails and the Windows user / PC name with neutral labels.</summary>
    sealed class Anonymizer
    {
        readonly List<(string from, string to)> _map = new();
        readonly Dictionary<string, string> _ips = new();

        public Anonymizer()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int h = 0, u = 0, d = 0, n = 0, fo = 0;
            void Add(string v, string label) { v = v?.Trim(); if (!string.IsNullOrEmpty(v) && v.Length >= 3 && seen.Add(v)) _map.Add((v, label)); }
            void Walk(FolderNode f, bool root)
            {
                if (!root) Add(f.Name, $"folder-{++fo}");
                foreach (var s in f.Sessions)
                {
                    if (!IPAddressLike(s.Host)) Add(s.Host, $"host-{++h}");
                    Add(s.Username, $"user-{++u}");
                    Add(s.Domain, $"domain-{++d}");
                    Add(s.Name, $"session-{++n}");
                }
                foreach (var sub in f.Folders) Walk(sub, false);
            }
            try { Walk(Store.Root, true); } catch { }
            foreach (var p in Store.Profiles ?? new()) { Add(p.Username, $"user-{++u}"); Add(p.Domain, $"domain-{++d}"); Add(p.Name, $"profile-{_map.Count}"); }
            Add(Store.Settings.BitwardenServer, "bitwarden-server");
            Add(Store.Settings.LogFolder, "%LOGFOLDER%");
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            Add(profile, "%USERPROFILE%");
            Add(ShortPath(profile), "%USERPROFILE%");   // 8.3 form, e.g. C:\Users\IVANOV~1 in the temp path
            Add(Environment.UserName, "winuser");
            Add(Environment.MachineName, "pc");
            Add(Environment.UserDomainName, "windomain");
            // longest first, so "srv-01.corp" is replaced before "corp"
            _map.Sort((a, b) => b.from.Length.CompareTo(a.from.Length));
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint GetShortPathName(string longPath, StringBuilder shortPath, uint size);

        static string ShortPath(string p)
        {
            try { var sb = new StringBuilder(1024); return GetShortPathName(p, sb, 1024) > 0 ? sb.ToString() : null; }
            catch { return null; }
        }

        static bool IPAddressLike(string s) => Regex.IsMatch(s ?? "", @"^\d{1,3}(\.\d{1,3}){3}$");

        public string Apply(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            // whole words only: a session called "files" must not turn "ProfileSync" into "Prosession-1ync"
            foreach (var (from, to) in _map)
                text = Regex.Replace(text, $@"(?<![\p{{L}}\p{{N}}_]){Regex.Escape(from)}(?![\p{{L}}\p{{N}}_])", to.Replace("$", "$$"), RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"[\w.+-]+@[\w-]+(\.[\w-]+)*\.[A-Za-z]{2,}\b", "e-mail@hidden");
            text = Regex.Replace(text, @"(?<![\d.])\d{1,3}(\.\d{1,3}){3}(?![\d.])", m =>
            {
                if (m.Value.StartsWith("127.") || m.Value == "0.0.0.0") return m.Value;
                if (!_ips.TryGetValue(m.Value, out var label)) _ips[m.Value] = label = $"ip-{_ips.Count + 1}";
                return label;
            });
            return text;
        }
    }
}
