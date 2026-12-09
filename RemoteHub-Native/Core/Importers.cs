using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace RemoteHub.Core;

public static class Importers
{
    /// <summary>Set for the duration of an Xshell import to decrypt passwords (master password required).</summary>
    public static XshellSecret ActiveSecret;

    /// <summary>An Xshell credential profile turned into a RemoteHub one (not saved yet).</summary>
    public sealed class ImportedProfile
    {
        public CredentialProfile Profile;
        public string Password;   // decrypted, or null = keep the current one
        public bool IsNew, Used;
    }

    /// <summary>Xshell 8 credential profiles (Common\Credential\*.xcrf) by profile name / file name, during an import.</summary>
    static Dictionary<string, ImportedProfile> ActiveCreds;

    /// <summary>Profiles referenced by the sessions of the last Xshell session import — the caller saves them.</summary>
    public static List<ImportedProfile> LastProfiles = new();

    /// <summary>Count of sessions linked to a credential profile (for the import summary).</summary>
    public static int CredApplied;

    static int _undecrypted;

    /// <summary>Name of the Xshell auth profile a session uses, or null (respecting UseAuthProfile=0).</summary>
    static string AuthProfileOf(Dictionary<string, Dictionary<string, string>> ini)
    {
        string name = null, use = null;
        if (ini.TryGetValue("CONNECTION:AUTHENTICATION", out var a))
        {
            a.TryGetValue("AuthProfile", out name);
            a.TryGetValue("UseAuthProfile", out use);
        }
        if (string.IsNullOrWhiteSpace(name)) name = FindKey(ini, "AuthProfile", "CredentialName");
        use ??= FindKey(ini, "UseAuthProfile");
        return use == "0" || string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    static string Proto(Protocol p) => p.ToString().ToLowerInvariant();

    static void AddTag(CredentialProfile p, string tag)
    {
        var have = (p.Tags ?? "").Split(new[] { ' ', '\n', '\r', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (have.Contains(tag, StringComparer.OrdinalIgnoreCase)) return;
        have.Add(tag);
        p.Tags = string.Join("\n", have);
    }

    /// <summary>Links a session to the RemoteHub profile made from its Xshell auth profile. True if changed.</summary>
    static bool LinkProfile(SessionInfo s, ImportedProfile ip, string xshellHost, Protocol xshellProto)
    {
        ip.Used = true;
        if (!string.IsNullOrWhiteSpace(xshellHost)) AddTag(ip.Profile, $"{Proto(xshellProto)}-{xshellHost.Trim()}");
        bool changed = s.CredSource != "profile" || s.CredProfileId != ip.Profile.Id || !string.IsNullOrEmpty(s.PasswordEnc);
        s.CredSource = "profile";
        s.CredProfileId = ip.Profile.Id;
        s.PasswordEnc = null;   // Xshell uses the profile's password — don't keep a copy in the session
        if (XshellSecret.LooksEncrypted((s.Username ?? "").Trim())) s.Username = "";
        return changed;
    }

    /// <summary>User names may be encrypted (Xshell 8 credential profiles): decrypt, or drop an undecryptable one.</summary>
    static string Field(XshellSecret s, string v) =>
        s != null ? s.MaybeDecrypt(v) : (v != null && XshellSecret.LooksEncrypted(v.Trim()) ? "" : v);

    static string FindKey(Dictionary<string, Dictionary<string, string>> ini, params string[] names)
    {
        foreach (var sec in ini.Values)
            foreach (var n in names)
                if (sec.TryGetValue(n, out var v) && !string.IsNullOrEmpty(v)) return v;
        return null;
    }

    /// <summary>Parses Common\Credential\*.xcrf files into credential profiles (passwords decrypted with the master password).</summary>
    static void BuildCredentials(IEnumerable<(string stem, byte[] bytes)> files, XshellSecret secret)
    {
        ActiveCreds = new Dictionary<string, ImportedProfile>(StringComparer.OrdinalIgnoreCase);
        LastProfiles = new List<ImportedProfile>();
        _undecrypted = 0;
        foreach (var (stem, bytes) in files)
        {
            Dictionary<string, Dictionary<string, string>> ini;
            try { ini = ReadIni(bytes); } catch { continue; }
            var name = (FindKey(ini, "Name", "Title", "ProfileName") ?? stem).Trim();
            if (name.Length == 0 || ActiveCreds.ContainsKey(name)) continue;
            var (user, dom) = ProfileEngine.SplitLogin(Field(secret, FindKey(ini, "UserName", "User", "Login")) ?? "");
            var enc = FindKey(ini, "Password", "Pass");
            var pwd = secret?.Decrypt(enc);
            if (!string.IsNullOrEmpty(enc) && string.IsNullOrEmpty(pwd)) _undecrypted++;
            var pass = secret?.Decrypt(FindKey(ini, "Passphrase", "KeyPassphrase"));

            var p = Store.Profiles.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            var ip = new ImportedProfile { IsNew = p == null, Password = string.IsNullOrEmpty(pwd) ? null : pwd };
            p ??= new CredentialProfile { Name = name };
            if (!string.IsNullOrEmpty(user)) p.Username = user;
            else if (XshellSecret.LooksEncrypted((p.Username ?? "").Trim())) p.Username = "";   // left over from an earlier import
            if (!string.IsNullOrEmpty(dom)) p.Domain = dom;
            if (!string.IsNullOrEmpty(pass)) p.KeyPassphrase = pass;
            ip.Profile = p;
            ActiveCreds[name] = ip;
            ActiveCreds.TryAdd(stem, ip);
            LastProfiles.Add(ip);
        }
    }

    /// <summary>Collects *.xcrf files from a folder tree and from the sibling Common\Credential folders.</summary>
    static List<(string stem, byte[] bytes)> GatherCredFiles(string sessionsDir, bool documentsFallback = true)
    {
        var list = new List<(string, byte[])>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddFrom(string dir)
        {
            if (dir == null || !Directory.Exists(dir)) return;
            foreach (var p in SafeEnum(dir))
                if (p.EndsWith(".xcrf", StringComparison.OrdinalIgnoreCase) && seen.Add(p))
                    try { list.Add((Path.GetFileNameWithoutExtension(p), File.ReadAllBytes(p))); } catch { }
        }
        // the chosen folder itself (covers pointing at the xshell root, which holds Common\Credential)
        AddFrom(sessionsDir);
        // walk up a few levels and probe Common\Credential / Credential
        var cur = sessionsDir;
        for (int i = 0; i < 5 && cur != null; i++)
        {
            AddFrom(Path.Combine(cur, "Common", "Credential"));
            AddFrom(Path.Combine(cur, "Credential"));
            cur = Path.GetDirectoryName(cur);
        }
        // standard Documents location — only when the chosen folder has none (avoid mixing in this PC's own profiles)
        if (documentsFallback && list.Count == 0) try
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            foreach (var v in new[] { "8", "7", "6" })
                AddFrom(Path.Combine(docs, "NetSarang Computer", v, "Common", "Credential"));
        }
        catch { }
        return list;
    }

    static IEnumerable<string> SafeEnum(string dir)
    {
        try { return Directory.EnumerateFiles(dir, "*.xcrf", SearchOption.AllDirectories); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>
    /// A session that uses an Xshell auth profile is linked to the matching RemoteHub profile
    /// (only by the explicit AuthProfile reference — never guessed by name or host).
    /// </summary>
    static void ApplyCredential(SessionInfo s, Dictionary<string, Dictionary<string, string>> ini)
    {
        if (ActiveCreds == null || ActiveCreds.Count == 0) return;
        var name = AuthProfileOf(ini);
        if (name == null || !ActiveCreds.TryGetValue(name, out var ip)) return;
        LinkProfile(s, ip, s.Host, s.Protocol);
        CredApplied++;
    }

    /// <summary>Keeps only the profiles the imported sessions actually use (for the caller to save).</summary>
    static void KeepUsedProfiles() => LastProfiles = LastProfiles.Where(x => x.Used).ToList();

    /// <summary>Imports an Xshell/Xftp "Sessions" folder (*.xsh / *.xfp; sub-folders become folders).</summary>
    public static FolderNode FromXshell(string dir, XshellSecret secret = null)
    {
        ActiveSecret = secret; CredApplied = 0;
        BuildCredentials(GatherCredFiles(dir), secret);
        try
        {
            var f = new FolderNode { Name = "Xshell — " + Path.GetFileName(dir.TrimEnd('\\')) };
            Walk(dir, f);
            return f;
        }
        finally { KeepUsedProfiles(); ActiveSecret = null; ActiveCreds = null; }

        static void Walk(string d, FolderNode node)
        {
            foreach (var sub in Directory.GetDirectories(d))
            {
                var child = new FolderNode { Name = Path.GetFileName(sub), Expanded = false };
                Walk(sub, child);
                if (child.CountItems() > 0) node.Folders.Add(child);
            }
            foreach (var file in Directory.GetFiles(d).Where(IsSessionFile))
            {
                try { var s = ParseXsh(Path.GetFileNameWithoutExtension(file), Path.GetExtension(file), File.ReadAllBytes(file)); if (s != null) node.Sessions.Add(s); }
                catch { }
            }
        }
    }

    static bool IsSessionFile(string path) =>
        path.EndsWith(".xsh", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xfp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Imports selected *.xsh / *.xfp files into one folder.</summary>
    public static FolderNode FromXshellFiles(IEnumerable<string> files, XshellSecret secret = null)
    {
        ActiveSecret = secret; CredApplied = 0;
        var list = files.ToList();
        var dirs = list.Select(Path.GetDirectoryName).Where(d => d != null).Distinct();
        BuildCredentials(dirs.SelectMany(d => GatherCredFiles(d)).DistinctBy(x => x.stem), secret);
        try
        {
            var f = new FolderNode { Name = "Xshell" };
            foreach (var file in list.Where(IsSessionFile))
            {
                try { var s = ParseXsh(Path.GetFileNameWithoutExtension(file), Path.GetExtension(file), File.ReadAllBytes(file)); if (s != null) f.Sessions.Add(s); }
                catch { }
            }
            return f;
        }
        finally { KeepUsedProfiles(); ActiveSecret = null; ActiveCreds = null; }
    }

    /// <summary>
    /// Imports an Xshell/Xftp export archive (*.xts / *.zip: File → Export in Xshell).
    /// Folder structure inside the archive becomes the folder tree.
    /// </summary>
    public static FolderNode FromXshellArchive(string archive, XshellSecret secret = null)
    {
        ActiveSecret = secret; CredApplied = 0;
        try { return FromXshellArchiveInner(archive, secret); }
        finally { KeepUsedProfiles(); ActiveSecret = null; ActiveCreds = null; }
    }

    /// <summary>Session / credential files are a few KB; anything bigger in an archive is not one.</summary>
    const long MaxEntry = 4 << 20;

    static FolderNode FromXshellArchiveInner(string archive, XshellSecret secret)
    {
        var root = new FolderNode { Name = "Xshell — " + Path.GetFileNameWithoutExtension(archive) };
        using var zip = System.IO.Compression.ZipFile.OpenRead(archive);
        // credentials first, so sessions can reference them
        var creds = new List<(string, byte[])>();
        foreach (var e in zip.Entries)
            if (e.FullName.EndsWith(".xcrf", StringComparison.OrdinalIgnoreCase) && e.Length <= MaxEntry)
            {
                using var ms = new MemoryStream(); using (var st = e.Open()) st.CopyTo(ms);
                creds.Add((Path.GetFileNameWithoutExtension(e.Name), ms.ToArray()));
            }
        BuildCredentials(creds, secret);
        foreach (var e in zip.Entries)
        {
            if (!IsSessionFile(e.FullName) || e.Length > MaxEntry) continue;   // a zip bomb must not eat the memory
            byte[] bytes;
            using (var ms = new MemoryStream()) { using var st = e.Open(); st.CopyTo(ms); bytes = ms.ToArray(); }
            SessionInfo s;
            try { s = ParseXsh(Path.GetFileNameWithoutExtension(e.Name), Path.GetExtension(e.Name), bytes); } catch { continue; }
            if (s == null) continue;
            var parts = e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            parts.RemoveAt(parts.Count - 1);
            // drop technical prefixes like "Xshell/Sessions"
            while (parts.Count > 0 && parts[0] is "Xshell" or "Xftp" or "Sessions" or "8" or "7" or "6" or "NetSarang Computer") parts.RemoveAt(0);
            var node = root;
            foreach (var p in parts)
            {
                var next = node.Folders.FirstOrDefault(x => string.Equals(x.Name, p, StringComparison.OrdinalIgnoreCase));
                if (next == null) { next = new FolderNode { Name = p, Expanded = false }; node.Folders.Add(next); }
                node = next;
            }
            node.Sessions.Add(s);
        }
        return root;
    }

    static SessionInfo ParseXsh(string name, string ext, byte[] bytes)
    {
        var ini = ReadIni(bytes);
        string Get(string section, string key) =>
            ini.TryGetValue(section, out var sec) && sec.TryGetValue(key, out var v) && v.Length > 0 ? v : null;
        string Any(string key) => ini.Values.Select(s => s.TryGetValue(key, out var v) ? v : null).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        int Int(string v, int def) => int.TryParse(v, out var x) ? x : def;

        bool xftp = string.Equals(ext, ".xfp", StringComparison.OrdinalIgnoreCase);
        var host = Get("CONNECTION", "Host") ?? Any("Host");
        var proto = (Get("CONNECTION", "Protocol") ?? Any("Protocol") ?? (xftp ? "SFTP" : "SSH")).Trim().ToUpperInvariant();
        var s = new SessionInfo { Name = name, Host = host ?? "" };
        s.Protocol = proto switch
        {
            "TELNET" or "RLOGIN" => Protocol.Telnet,
            "SFTP" => Protocol.SFTP,
            "FTP" or "FTPS" => Protocol.FTP,
            "SERIAL" => Protocol.Serial,
            "LOCAL" => Protocol.Local,
            "RDP" => Protocol.RDP,
            "SSH" or "SSH2" => xftp ? Protocol.SFTP : Protocol.SSH,
            _ => xftp ? Protocol.SFTP : Protocol.SSH
        };
        s.Port = Int(Get("CONNECTION", "Port") ?? Any("Port"), 0) is var port and > 0 and < 65536 ? port : ProtocolInfo.DefaultPort(s.Protocol);

        var user = Field(ActiveSecret, Get("CONNECTION:AUTHENTICATION", "UserName") ?? Any("UserName")) ?? "";
        int bs = user.IndexOf('\\');
        if (bs > 0 && s.Protocol == Protocol.RDP) { s.Domain = user[..bs]; user = user[(bs + 1)..]; }
        s.Username = user;
        var desc = Get("SessionInfo", "Description") ?? Get("CONNECTION", "Description") ?? "";
        s.Description = desc is "Xshell session file" or "Xftp session file" ? "" : desc;

        // password / key passphrase — only when a master password was supplied and the HMAC checks out
        if (ActiveSecret != null)
        {
            var encPwd = Get("CONNECTION:AUTHENTICATION", "Password") ?? Get("CONNECTION", "Password") ?? Any("Password");
            var pwd = ActiveSecret.Decrypt(encPwd);
            if (!string.IsNullOrEmpty(pwd)) s.Password = pwd;
            var encPass = Get("CONNECTION:AUTHENTICATION", "Passphrase") ?? Any("Passphrase");
            var pass = ActiveSecret.Decrypt(encPass);
            if (!string.IsNullOrEmpty(pass)) s.KeyPassphrase = pass;
        }

        // terminal
        s.Encoding = Int(Get("TERMINAL", "CodePage"), 0) switch
        {
            1251 => "windows-1251", 20866 => "koi8-r", 21866 => "koi8-u", 866 => "cp866", 28591 => "iso-8859-1", 1252 => "windows-1252",
            _ => "utf-8"
        };
        var sb = Int(Get("TERMINAL", "ScrollbackSize"), 0);
        if (sb >= 100) s.Scrollback = Math.Min(sb, 1000000);
        var term = Get("TERMINAL", "Type");
        if (!string.IsNullOrEmpty(term) && term.Length < 32) s.TerminalType = term;
        if (Int(Any("KeepAliveInterval") ?? Any("SendKeepAliveInterval"), 0) is var ka and > 0) s.KeepAliveSec = ka;

        // SSH / SFTP
        if (Get("CONNECTION:SSH", "UseAuthAgent") == "1") s.UseAgent = true;
        var remoteDir = Get("CONNECTION:SSH", "InitRemoteDirectory") ?? Get("CONNECTION:FTP", "InitRemoteDirectory");
        if (!string.IsNullOrEmpty(remoteDir)) s.RemoteStartPath = remoteDir;
        var remoteCmd = Get("CONNECTION:SSH", "RemoteCommand");
        if (!string.IsNullOrEmpty(remoteCmd) && s.Protocol == Protocol.SSH) s.StartupCommand = remoteCmd;
        if (Get("CONNECTION:FTP", "Passive") is { } pas) s.FtpPassive = pas != "0";

        // RDP
        if (s.Protocol == Protocol.RDP)
        {
            int wx = Int(Get("CONNECTION:RDP", "WindowSizeX"), 0), wy = Int(Get("CONNECTION:RDP", "WindowSizeY"), 0);
            // Xshell default is WinSizeMode=1 (fit to window); other values mean a fixed size
            var mode = Int(Get("CONNECTION:RDP", "WinSizeMode"), 1);
            s.RdpResolution = mode is not (0 or 1) && wx >= 640 && wy >= 480 ? $"{wx}x{wy}" : "fit";
            // ColorQuality is an index: 0 = 15 bit, 1 = 16, 2 = 24, 3 = 32 (default)
            var cq = Int(Get("CONNECTION:RDP", "ColorQuality"), 3);
            s.RdpColorDepth = cq switch { 0 => 15, 1 => 16, 2 => 24, 15 or 16 or 24 or 32 => cq, _ => 32 };
            s.RdpDrives = Get("CONNECTION:RDP", "ShareDrive") == "1";
            // AudioPlayback: 1 = this computer (default), 0 = remote computer, 2 = do not play
            s.RdpSound = Int(Get("CONNECTION:RDP", "AudioPlayback"), 1) switch { 0 => 1, 2 => 2, _ => 0 };
            // newer Xshell 8 options (key names vary between builds — read whichever is present)
            string Rdp(params string[] keys) => keys.Select(k => Get("CONNECTION:RDP", k)).FirstOrDefault(v => v != null);
            if (Int(Rdp("ScreenScale", "DesktopScaleFactor", "Scale"), -1) is var sc and >= 100 and <= 500) s.RdpScale = sc;
            if (Rdp("AudioRecord", "RecordAudio", "AudioCapture") is { } rec) s.RdpMicrophone = rec == "1";
            if (Rdp("ApplyKeyCombination", "ApplyWindowsKey", "KeyboardHook") is { } kh) s.RdpKeyboardHook = kh == "0" ? 2 : 1;
        }

        // serial
        if (s.Protocol == Protocol.Serial)
        {
            var com = Get("CONNECTION:SERIAL", "ComPort") ?? "1";
            s.SerialPort = int.TryParse(com, out var cn) ? $"COM{cn}" : com;
            s.BaudRate = Int(Get("CONNECTION:SERIAL", "BaudRate"), 9600);
            s.DataBits = Math.Clamp(Int(Get("CONNECTION:SERIAL", "DataBits"), 8), 5, 8);
            s.Parity = Int(Get("CONNECTION:SERIAL", "Parity"), 0) switch { 1 => "Odd", 2 => "Even", 3 => "Mark", 4 => "Space", _ => "None" };
            s.StopBits = Int(Get("CONNECTION:SERIAL", "StopBits"), 0) switch { 1 => "OnePointFive", 2 => "Two", _ => "One" };
            s.Host = "";
            s.Port = 0;
        }

        // Xshell 8: password lives in a credential profile (Common\Credential\*.xcrf), referenced by the session
        ApplyCredential(s, ini);

        if (string.IsNullOrEmpty(s.Host) && s.Protocol is not (Protocol.Local or Protocol.Serial)) return null;
        return s;
    }

    static Dictionary<string, Dictionary<string, string>> ReadIni(byte[] bytes)
    {
        string text = bytes.Length > 1 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2)
            : bytes.Length > 2 && bytes[0] == 0xEF && bytes[1] == 0xBB ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3)
            : bytes.Length > 1 && bytes[1] == 0 ? Encoding.Unicode.GetString(bytes)
            : Encoding.UTF8.GetString(bytes);
        var res = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        res[""] = cur;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[' && line.EndsWith("]"))
            {
                var name = line[1..^1];
                if (!res.TryGetValue(name, out cur)) res[name] = cur = new(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            var i = line.IndexOf('=');
            if (i > 0) cur[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        return res;
    }

    /// <summary>Result of <see cref="ImportXshellPasswords"/>.</summary>
    public sealed class XshellPasswordImport
    {
        /// <summary>Profiles to save (new or updated) with their plain password (null = keep the current one).</summary>
        public readonly List<(CredentialProfile profile, string password, bool isNew)> Profiles = new();
        public int CredFiles, XshellSessions, SessionsLinked, SessionsPasswords, SessionsRepaired, Undecrypted, Unmatched;
    }

    static bool SameProto(Protocol a, Protocol b) =>
        a == b || (a is Protocol.SSH or Protocol.SFTP && b is Protocol.SSH or Protocol.SFTP);

    /// <summary>
    /// Xshell passwords without re-importing sessions: credential profiles (Common\Credential\*.xcrf) become RemoteHub
    /// authentication profiles, sessions that use them in Xshell are linked to them (any copied password / encrypted
    /// login from older imports is removed), and passwords stored in session files are copied to the matching RemoteHub
    /// sessions (by host and protocol). Sessions are changed in place; profiles are returned for the caller to save.
    /// </summary>
    public static XshellPasswordImport ImportXshellPasswords(string dir, XshellSecret secret, IEnumerable<SessionInfo> existing)
    {
        var res = new XshellPasswordImport();
        var mine = existing.ToList();

        var files = GatherCredFiles(dir);   // falls back to Documents\NetSarang only if the folder has none
        res.CredFiles = files.Count;
        BuildCredentials(files, secret);
        res.Undecrypted = _undecrypted;

        IEnumerable<string> sessionFiles;
        try { sessionFiles = Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).Where(IsSessionFile).ToList(); }
        catch { sessionFiles = Array.Empty<string>(); }

        var creds = ActiveCreds;
        ActiveSecret = secret;
        ActiveCreds = null;            // ParseXsh must not link the parsed copies
        try
        {
            foreach (var file in sessionFiles)
            {
                SessionInfo x; Dictionary<string, Dictionary<string, string>> ini;
                try
                {
                    var bytes = File.ReadAllBytes(file);
                    ini = ReadIni(bytes);
                    x = ParseXsh(Path.GetFileNameWithoutExtension(file), Path.GetExtension(file), bytes);
                }
                catch { continue; }
                if (x == null || string.IsNullOrEmpty(x.Host)) continue;
                res.XshellSessions++;

                ImportedProfile ip = null;
                var profName = AuthProfileOf(ini);
                if (profName != null) creds.TryGetValue(profName, out ip);
                if (ip != null) { ip.Used = true; AddTag(ip.Profile, $"{Proto(x.Protocol)}-{x.Host.Trim()}"); }

                var matches = mine.Where(s => string.Equals((s.Host ?? "").Trim(), x.Host.Trim(), StringComparison.OrdinalIgnoreCase)
                                              && (SameProto(s.Protocol, x.Protocol) || string.Equals(s.Name, x.Name, StringComparison.OrdinalIgnoreCase)))
                                  .ToList();
                if (matches.Count == 0) { res.Unmatched++; continue; }

                foreach (var s in matches)
                {
                    bool repaired = false;
                    if (XshellSecret.LooksEncrypted((s.Username ?? "").Trim()))
                    {
                        s.Username = x.Username ?? "";   // decrypted login from the session file (or empty)
                        repaired = true;
                    }
                    if (s.CredSource == "bitwarden") { if (repaired) res.SessionsRepaired++; continue; }   // the user chose Bitwarden

                    if (ip != null)
                    {
                        if (LinkProfile(s, ip, null, x.Protocol)) res.SessionsLinked++;
                        else if (repaired) res.SessionsRepaired++;
                    }
                    else if (!string.IsNullOrEmpty(x.PasswordEnc) && string.IsNullOrEmpty(s.PasswordEnc) && s.CredSource != "profile")
                    {
                        s.Password = x.Password;
                        if (string.IsNullOrEmpty(s.Username)) s.Username = x.Username;
                        if (string.IsNullOrEmpty(s.KeyPassphraseEnc) && !string.IsNullOrEmpty(x.KeyPassphraseEnc)) s.KeyPassphrase = x.KeyPassphrase;
                        res.SessionsPasswords++;
                    }
                    else if (repaired) res.SessionsRepaired++;
                }
            }
        }
        finally { ActiveSecret = null; }

        // every Xshell profile is imported (this is the "passwords and profiles" import), used or not
        foreach (var p in LastProfiles) res.Profiles.Add((p.Profile, p.Password, p.IsNew));
        LastProfiles = new List<ImportedProfile>();
        return res;
    }

    public static string DefaultXshellDir()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        foreach (var v in new[] { "8", "7", "6" })
        {
            var d = Path.Combine(docs, "NetSarang Computer", v, "Xshell", "Sessions");
            if (Directory.Exists(d)) return d;
        }
        return docs;
    }

    /// <summary>Imports PuTTY sessions from HKCU\Software\SimonTatham\PuTTY\Sessions.</summary>
    public static FolderNode FromPutty()
    {
        var f = new FolderNode { Name = "PuTTY" };
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\SimonTatham\PuTTY\Sessions");
        if (key == null) return f;
        foreach (var name in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(name);
            if (k == null) continue;
            var proto = (k.GetValue("Protocol") as string ?? "ssh").ToLowerInvariant();
            var host = k.GetValue("HostName") as string ?? "";
            var s = new SessionInfo { Name = Uri.UnescapeDataString(name) };
            s.Protocol = proto switch { "telnet" => Protocol.Telnet, "serial" => Protocol.Serial, _ => Protocol.SSH };
            var at = host.IndexOf('@');
            if (at > 0) { s.Username = host[..at]; host = host[(at + 1)..]; }
            s.Host = host;
            s.Port = k.GetValue("PortNumber") is int p && p > 0 ? p : ProtocolInfo.DefaultPort(s.Protocol);
            if (k.GetValue("UserName") is string u && u.Length > 0) s.Username = u;
            if (k.GetValue("PublicKeyFile") is string kf && kf.Length > 0) { s.UseKey = true; s.KeyFile = kf; }
            if (s.Protocol == Protocol.Serial)
            {
                s.SerialPort = k.GetValue("SerialLine") as string ?? "COM1";
                if (k.GetValue("SerialSpeed") is int sp) s.BaudRate = sp;
            }
            if (s.Name == "Default Settings" && string.IsNullOrEmpty(s.Host)) continue;
            if (string.IsNullOrEmpty(s.Host) && s.Protocol != Protocol.Serial) continue;
            f.Sessions.Add(s);
        }
        return f;
    }

    /// <summary>Imports a Windows .rdp file.</summary>
    public static SessionInfo FromRdpFile(string file)
    {
        var s = new SessionInfo { Protocol = Protocol.RDP, Port = 3389, Name = Path.GetFileNameWithoutExtension(file) };
        foreach (var line in File.ReadAllLines(file))
        {
            var p = line.Split(':', 3);
            if (p.Length < 3) continue;
            var v = p[2].Trim();
            switch (p[0].Trim().ToLowerInvariant())
            {
                case "full address":
                    var i = v.LastIndexOf(':');
                    if (i > 0 && int.TryParse(v[(i + 1)..], out var port)) { s.Host = v[..i]; s.Port = port; } else s.Host = v;
                    break;
                case "username":
                    var bs = v.IndexOf('\\');
                    if (bs > 0) { s.Domain = v[..bs]; s.Username = v[(bs + 1)..]; } else s.Username = v;
                    break;
                case "domain": s.Domain = v; break;
                case "session bpp": if (int.TryParse(v, out var bpp)) s.RdpColorDepth = bpp; break;
                case "redirectclipboard": s.RdpClipboard = v == "1"; break;
                case "redirectprinters": s.RdpPrinters = v == "1"; break;
                case "drivestoredirect": s.RdpDrives = v.Length > 0; break;
                case "audiomode": if (int.TryParse(v, out var am)) s.RdpSound = am; break;
                case "administrative session": s.RdpAdmin = v == "1"; break;
            }
        }
        return s;
    }

    // ------------------------------------------------------------------ settings that are risky in a file from someone else

    static readonly HashSet<string> PlainShells = new(StringComparer.OrdinalIgnoreCase)
    { "powershell.exe", "powershell", "pwsh.exe", "pwsh", "cmd.exe", "cmd", "wsl.exe", "wsl", "bash.exe", "bash" };

    static bool UncPath(string p) => !string.IsNullOrWhiteSpace(p) && (p.TrimStart().StartsWith(@"\\") || p.TrimStart().StartsWith("//") || p.Contains('%'));

    /// <summary>What an imported session would do beyond "connect to this host" (one line per finding).</summary>
    public static List<string> Risks(SessionInfo s)
    {
        var r = new List<string>();
        if (s.Protocol == Protocol.Local && !PlainShells.Contains((s.LocalShell ?? "").Trim()))
            r.Add(L.F("запускает на этом ПК: {0}", Cut(s.LocalShell)));
        if (!string.IsNullOrWhiteSpace(s.StartupCommand))
            r.Add(L.F("после входа выполняет на сервере: {0}", Cut(s.StartupCommand)));
        if (s.CredSource == "bitwarden")
            r.Add(L.T("сам подставляет пароль из вашего Bitwarden для этого хоста"));
        if (s.UseKey && UncPath(s.KeyFile))
            r.Add(L.F("берёт SSH-ключ по сетевому пути {0} (отдаёт этому компьютеру ваш NTLM-хэш)", Cut(s.KeyFile)));
        if (s.Protocol == Protocol.RDP && (s.RdpDrives || s.RdpPrinters))
            r.Add(L.T("даёт серверу доступ к ") + (s.RdpDrives ? L.T("дискам") : "") + (s.RdpDrives && s.RdpPrinters ? L.T(" и ") : "") + (s.RdpPrinters ? L.T("принтерам") : "") + L.T(" этого ПК"));
        if (s.Forwards.Any(f => !string.IsNullOrWhiteSpace(f)))
            r.Add(L.F("открывает туннели: {0}", Cut(string.Join("; ", s.Forwards.Where(f => !string.IsNullOrWhiteSpace(f))))));
        return r;
    }

    /// <summary>Turns off everything <see cref="Risks"/> reports.</summary>
    public static void Neutralize(SessionInfo s)
    {
        if (s.Protocol == Protocol.Local && !PlainShells.Contains((s.LocalShell ?? "").Trim())) s.LocalShell = "powershell.exe";
        s.StartupCommand = "";
        if (s.CredSource == "bitwarden") { s.CredSource = ""; s.BitwardenItemId = null; s.BitwardenItemName = null; }
        if (s.UseKey && UncPath(s.KeyFile)) { s.UseKey = false; s.KeyFile = ""; }
        if (s.Protocol == Protocol.RDP) { s.RdpDrives = false; s.RdpPrinters = false; }
        s.Forwards = new List<string>();
    }

    static string Cut(string s) { s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length > 80 ? s[..80] + "…" : s; }

    public static void ExportJson(string file, FolderNode root, bool includePasswords)
    {
        var json = JsonSerializer.Serialize(root, Store.JsonOpts);
        if (!includePasswords)
        {
            var copy = JsonSerializer.Deserialize<FolderNode>(json, Store.JsonOpts);
            foreach (var s in copy.AllSessions()) { s.PasswordEnc = null; s.KeyPassphraseEnc = null; }
            json = JsonSerializer.Serialize(copy, Store.JsonOpts);
        }
        File.WriteAllText(file, json);
    }

    public static FolderNode ImportJson(string file)
    {
        var f = JsonSerializer.Deserialize<FolderNode>(File.ReadAllText(file), Store.JsonOpts);
        // regenerate ids to avoid collisions
        void Fix(FolderNode n) { n.Id = Guid.NewGuid().ToString("N"); foreach (var s in n.Sessions) s.Id = Guid.NewGuid().ToString("N"); foreach (var c in n.Folders) Fix(c); }
        Fix(f);
        f.Name = L.T("Импорт — ") + Path.GetFileNameWithoutExtension(file);
        return f;
    }
}
