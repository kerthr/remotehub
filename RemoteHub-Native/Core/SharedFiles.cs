using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RemoteHub.Core;

/// <summary>
/// Password-encrypted files (team session files, backups): AES-256-GCM, key from PBKDF2-SHA256 (600 000 rounds).
/// The file kind is bound into the tag, so a backup can't be passed off as a team file and back.
/// </summary>
public static class PassBox
{
    const int Rounds = 600_000;

    public static string Seal(string kind, byte[] plain, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Rounds, HashAlgorithmName.SHA256, 32);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var g = new AesGcm(key, 16)) g.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(kind));
        CryptographicOperations.ZeroMemory(key);
        var o = new JsonObject
        {
            ["format"] = "RemoteHub " + kind, ["v"] = 1, ["kdf"] = "pbkdf2-sha256", ["rounds"] = Rounds,
            ["salt"] = Convert.ToBase64String(salt), ["nonce"] = Convert.ToBase64String(nonce),
            ["data"] = Convert.ToBase64String(cipher.Concat(tag).ToArray()),
        };
        return o.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Decrypts; throws <see cref="CryptographicException"/> for a wrong password, <see cref="InvalidDataException"/> for another file.</summary>
    public static byte[] Open(string kind, string text, string password)
    {
        JsonNode o;
        try { o = JsonNode.Parse(text); } catch { throw new InvalidDataException(L.T("Это не файл RemoteHub.")); }
        if ((string)o?["format"] != "RemoteHub " + kind) throw new InvalidDataException(L.T("Файл другого типа или не от RemoteHub."));
        int rounds = (int?)o["rounds"] ?? Rounds;
        if (rounds < 100_000 || rounds > 10_000_000) throw new InvalidDataException("rounds");
        var salt = Convert.FromBase64String((string)o["salt"]);
        var nonce = Convert.FromBase64String((string)o["nonce"]);
        var all = Convert.FromBase64String((string)o["data"]);
        if (all.Length < 16) throw new InvalidDataException("data");
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, HashAlgorithmName.SHA256, 32);
        var plain = new byte[all.Length - 16];
        try
        {
            using var g = new AesGcm(key, 16);
            g.Decrypt(nonce, all.AsSpan(0, all.Length - 16), all.AsSpan(all.Length - 16), plain, Encoding.UTF8.GetBytes(kind));
        }
        catch (AuthenticationTagMismatchException) { throw new CryptographicException(L.T("Неверный пароль (или файл повреждён).")); }
        finally { CryptographicOperations.ZeroMemory(key); }
        return plain;
    }
}

/// <summary>A shared session file this PC has attached (Tools → Team sessions).</summary>
public class TeamFile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>The file password, encrypted for this Windows user (DPAPI).</summary>
    public string KeyEnc { get; set; }
}

/// <summary>
/// Team sessions: a folder of the tree kept in an encrypted file in a shared place (Nextcloud, a network share…).
/// Every PC with the file and its password sees the same folder; changes are written back and picked up by the others.
/// Saved passwords never go into the file (use Bitwarden or each PC's own login).
/// </summary>
public static class Team
{
    const string Kind = "team sessions";

    sealed class Mount
    {
        public TeamFile File;
        public FolderNode Node;
        public string Json;          // what the file holds now (decrypted), to skip writes without changes
        public FileSystemWatcher Watcher;
        public DateTime Ignore;      // our own write: the watcher event that follows is skipped
    }

    static readonly Dictionary<string, Mount> Mounts = new();
    static SynchronizationContext _ui;
    /// <summary>A team file changed on disk (another PC saved it) and the folder was reloaded. Raised on the UI thread.</summary>
    public static event Action Changed;
    /// <summary>Why a team file could not be opened at startup, by id.</summary>
    public static readonly Dictionary<string, string> Errors = new();

    public static bool IsTeamRoot(FolderNode f) => f?.TeamId != null;
    public static FolderNode RootOf(SessionInfo s) => Store.Root.Folders.FirstOrDefault(f => f.TeamId != null && (f.Sessions.Contains(s) || f.AllSessions().Contains(s)));

    static string Pass(TeamFile tf) =>
        string.IsNullOrEmpty(tf.KeyEnc) ? null : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(tf.KeyEnc), null, DataProtectionScope.CurrentUser));

    static string Wrap(string pass) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(pass), null, DataProtectionScope.CurrentUser));

    /// <summary>Copy without the parts that must not leave this PC.</summary>
    static string Serialize(FolderNode node)
    {
        var copy = JsonSerializer.Deserialize<FolderNode>(JsonSerializer.Serialize(node, Store.JsonOpts), Store.JsonOpts);
        foreach (var s in copy.AllSessions()) { s.PasswordEnc = null; s.KeyPassphraseEnc = null; s.LastConnected = null; }
        copy.Name = ""; copy.Expanded = true;
        return JsonSerializer.Serialize(copy, Store.JsonOpts);
    }

    static FolderNode Read(TeamFile tf, string pass, out string json)
    {
        var bytes = PassBox.Open(Kind, System.IO.File.ReadAllText(tf.Path), pass);
        json = Encoding.UTF8.GetString(bytes);
        var node = JsonSerializer.Deserialize<FolderNode>(json, Store.JsonOpts) ?? new FolderNode();
        node.Name = tf.Name; node.TeamId = tf.Id; node.Expanded = true;
        return node;
    }

    static void Write(Mount m, string json)
    {
        var pass = Pass(m.File);
        var tmp = m.File.Path + ".tmp-" + Environment.MachineName;
        System.IO.File.WriteAllText(tmp, PassBox.Seal(Kind, Encoding.UTF8.GetBytes(json), pass));
        m.Ignore = DateTime.UtcNow;
        System.IO.File.Move(tmp, m.File.Path, true);
        m.Json = json;
    }

    /// <summary>Attaches every team file from the settings to the tree (call after Store.Load, on the UI thread).</summary>
    public static void MountAll()
    {
        _ui ??= SynchronizationContext.Current;
        foreach (var tf in Store.Settings.TeamFiles.ToList())
        {
            try { Attach(tf, Read(tf, Pass(tf), out var json), json); Errors.Remove(tf.Id); }
            catch (Exception ex) { Errors[tf.Id] = ex.Message; Diag.Warn("team", $"{tf.Name}: {ex.Message}"); }
        }
    }

    static void Attach(TeamFile tf, FolderNode node, string json)
    {
        Detach(tf.Id, false);
        Store.Root.Folders.Add(node);
        var m = new Mount { File = tf, Node = node, Json = json };
        try
        {
            var w = new FileSystemWatcher(System.IO.Path.GetDirectoryName(tf.Path)!, System.IO.Path.GetFileName(tf.Path))
            { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName, EnableRaisingEvents = true };
            FileSystemEventHandler on = (_, _) => OnDisk(m);
            w.Changed += on; w.Created += on; w.Renamed += (_, _) => OnDisk(m);
            m.Watcher = w;
        }
        catch { }
        Mounts[tf.Id] = m;
    }

    static void OnDisk(Mount m)
    {
        if ((DateTime.UtcNow - m.Ignore).TotalSeconds < 3) return;
        // let the writer finish, then reload on the UI thread
        Task.Delay(800).ContinueWith(_ => (_ui ?? new SynchronizationContext()).Post(__ =>
        {
            try
            {
                if (!Mounts.ContainsValue(m)) return;
                var fresh = Read(m.File, Pass(m.File), out var json);
                if (json == m.Json) return;
                m.Json = json;
                m.Node.Folders = fresh.Folders; m.Node.Sessions = fresh.Sessions;
                Changed?.Invoke();
            }
            catch (Exception ex) { Diag.Warn("team", $"{m.File.Name}: reload: {ex.Message}"); }
        }, null));
    }

    /// <summary>Writes the team folders that changed (called from Store.SaveSessions).</summary>
    public static void SaveAll()
    {
        foreach (var m in Mounts.Values)
        {
            try
            {
                var json = Serialize(m.Node);
                if (json != m.Json) Write(m, json);
            }
            catch (Exception ex) { Diag.Warn("team", $"{m.File.Name}: save: {ex.Message}"); }
        }
    }

    /// <summary>A new team file with an empty folder (or the given folder's content, moved into it).</summary>
    public static TeamFile Create(string path, string name, string pass, FolderNode moveFrom = null)
    {
        var tf = new TeamFile { Name = name, Path = path, KeyEnc = Wrap(pass) };
        var node = new FolderNode { Name = name, TeamId = tf.Id };
        if (moveFrom != null)
        {
            node.Folders.AddRange(moveFrom.Folders); node.Sessions.AddRange(moveFrom.Sessions);
            Store.Root.FindParentOf(moveFrom)?.Folders.Remove(moveFrom);
        }
        var m = new Mount { File = tf, Node = node };
        Write(m, Serialize(node));
        Store.Settings.TeamFiles.Add(tf);
        Store.SaveSettings();
        Attach(tf, node, m.Json);
        Store.SaveSessions();
        return tf;
    }

    /// <summary>Attaches an existing team file. Throws on a wrong password.</summary>
    public static TeamFile Open(string path, string pass)
    {
        if (Store.Settings.TeamFiles.Any(t => string.Equals(System.IO.Path.GetFullPath(t.Path), System.IO.Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(L.T("Этот файл уже подключён."));
        var tf = new TeamFile { Name = System.IO.Path.GetFileNameWithoutExtension(path), Path = path, KeyEnc = Wrap(pass) };
        var node = Read(tf, pass, out var json);
        Store.Settings.TeamFiles.Add(tf);
        Store.SaveSettings();
        Attach(tf, node, json);
        return tf;
    }

    /// <summary>Retries a file that failed at startup (the password may have changed).</summary>
    public static void Reconnect(TeamFile tf, string newPass = null)
    {
        if (newPass != null) { Read(tf, newPass, out _); tf.KeyEnc = Wrap(newPass); Store.SaveSettings(); }
        var node = Read(tf, Pass(tf), out var json);
        Attach(tf, node, json);
        Errors.Remove(tf.Id);
    }

    public static bool IsMounted(string id) => Mounts.ContainsKey(id);

    /// <summary>Removes the folder from the tree (the file itself stays where it is).</summary>
    public static void Detach(string id, bool forget = true)
    {
        if (Mounts.Remove(id, out var m))
        {
            try { m.Watcher?.Dispose(); } catch { }
            Store.Root.Folders.Remove(m.Node);
        }
        if (forget)
        {
            Store.Settings.TeamFiles.RemoveAll(t => t.Id == id);
            Errors.Remove(id);
            Store.SaveSettings();
        }
    }

    public static void Rename(string id, string name)
    {
        var tf = Store.Settings.TeamFiles.FirstOrDefault(t => t.Id == id);
        if (tf == null) return;
        tf.Name = name;
        if (Mounts.TryGetValue(id, out var m)) m.Node.Name = name;
        Store.SaveSettings();
    }

    public static void ChangePassword(string id, string newPass)
    {
        if (!Mounts.TryGetValue(id, out var m)) throw new InvalidOperationException(L.T("Файл не подключён."));
        m.File.KeyEnc = Wrap(newPass);
        Write(m, m.Json ?? Serialize(m.Node));
        Store.SaveSettings();
    }
}

/// <summary>One-file backup of everything: sessions with their passwords, profiles, settings. Encrypted with a password.</summary>
public static class Backup
{
    const string Kind = "backup";

    internal sealed class Payload
    {
        public int V { get; set; } = 1;
        public DateTime Made { get; set; } = DateTime.Now;
        public string Machine { get; set; } = Environment.MachineName;
        public FolderNode Sessions { get; set; }
        public Dictionary<string, string> SessionPasswords { get; set; } = new();     // session id → password
        public Dictionary<string, string> SessionKeyPasses { get; set; } = new();
        public List<CredentialProfile> Profiles { get; set; } = new();
        public Dictionary<string, string> ProfilePasswords { get; set; } = new();
        public Dictionary<string, string> ProfileKeyPasses { get; set; } = new();
        public JsonObject Settings { get; set; }
    }

    // settings that only make sense on this PC (or are secrets of this PC) are not carried over
    static readonly string[] LocalOnly = { "MasterPublicKey", "MasterPrivateKey", "InstallId", "TelemetryLast", "Bounds", "Maximized", "TeamFiles", "BitwardenCli", "ProfileSyncedAt" };

    /// <summary>Saves the backup. The master password (if any) must be unlocked by the caller.</summary>
    public static (int sessions, int profiles) Save(string file, string password)
    {
        var p = new Payload();
        // the team folders live in their own files
        var root = new FolderNode { Name = Store.Root.Name, Sessions = Store.Root.Sessions, Folders = Store.Root.Folders.Where(f => f.TeamId == null).ToList() };
        p.Sessions = JsonSerializer.Deserialize<FolderNode>(JsonSerializer.Serialize(root, Store.JsonOpts), Store.JsonOpts);
        foreach (var s in root.AllSessions())
        {
            var pw = s.Password; if (!string.IsNullOrEmpty(pw)) p.SessionPasswords[s.Id] = pw;
            var kp = s.KeyPassphrase; if (!string.IsNullOrEmpty(kp)) p.SessionKeyPasses[s.Id] = kp;
        }
        foreach (var s in p.Sessions.AllSessions()) { s.PasswordEnc = null; s.KeyPassphraseEnc = null; }
        foreach (var pr in Store.Profiles)
        {
            var pw = pr.Password; if (!string.IsNullOrEmpty(pw)) p.ProfilePasswords[pr.Id] = pw;
            var kp = pr.KeyPassphrase; if (!string.IsNullOrEmpty(kp)) p.ProfileKeyPasses[pr.Id] = kp;
            var c = JsonSerializer.Deserialize<CredentialProfile>(JsonSerializer.Serialize(pr, Store.JsonOpts), Store.JsonOpts);
            c.PasswordEnc = null; c.KeyPassphraseEnc = null;
            p.Profiles.Add(c);
        }
        var set = JsonNode.Parse(JsonSerializer.Serialize(Store.Settings, Store.JsonOpts))!.AsObject();
        foreach (var k in LocalOnly) set.Remove(k);
        p.Settings = set;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(p, Store.JsonOpts);
        try { File.WriteAllText(file, PassBox.Seal(Kind, bytes, password)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        return (p.Sessions.AllSessions().Count(), p.Profiles.Count);
    }

    public sealed class Contents
    {
        internal Payload P;
        public DateTime Made => P.Made;
        public string Machine => P.Machine;
        public int Sessions => P.Sessions?.AllSessions().Count() ?? 0;
        public int Profiles => P.Profiles.Count;
        public int Passwords => P.SessionPasswords.Count + P.ProfilePasswords.Count;
    }

    public static Contents Read(string file, string password)
    {
        var bytes = PassBox.Open(Kind, File.ReadAllText(file), password);
        try { return new Contents { P = JsonSerializer.Deserialize<Payload>(bytes, Store.JsonOpts) }; }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    /// <summary>
    /// replace: sessions, profiles and settings become the backup's (team files stay attached).
    /// Otherwise the sessions are added as a folder and only profiles that are missing are added.
    /// Passwords are encrypted again for this PC (and the master password, if set).
    /// </summary>
    public static void Restore(Contents c, bool replace)
    {
        var p = c.P;
        var restored = p.Sessions ?? new FolderNode();
        foreach (var s in restored.AllSessions())
        {
            if (p.SessionPasswords.TryGetValue(s.Id, out var pw)) s.Password = pw;
            if (p.SessionKeyPasses.TryGetValue(s.Id, out var kp)) s.KeyPassphrase = kp;
        }
        foreach (var pr in p.Profiles)
        {
            if (p.ProfilePasswords.TryGetValue(pr.Id, out var pw)) pr.Password = pw;
            if (p.ProfileKeyPasses.TryGetValue(pr.Id, out var kp)) pr.KeyPassphrase = kp;
        }
        if (replace)
        {
            var teams = Store.Root.Folders.Where(f => f.TeamId != null).ToList();
            Store.Root.Sessions.Clear(); Store.Root.Folders.Clear();
            Store.Root.Sessions.AddRange(restored.Sessions);
            Store.Root.Folders.AddRange(restored.Folders);
            Store.Root.Folders.AddRange(teams);
            Store.Profiles.Clear(); Store.Profiles.AddRange(p.Profiles);
            if (p.Settings != null)
            {
                var cur = JsonNode.Parse(JsonSerializer.Serialize(Store.Settings, Store.JsonOpts))!.AsObject();
                foreach (var (k, v) in p.Settings)
                    if (!LocalOnly.Contains(k)) cur[k] = v?.DeepClone();
                var merged = JsonSerializer.Deserialize<AppSettings>(cur.ToJsonString(), Store.JsonOpts);
                if (merged != null) Store.ReplaceSettings(merged);
            }
        }
        else
        {
            // fresh ids: the same backup restored twice must not give two sessions with one id
            var map = new Dictionary<string, string>();
            foreach (var s in restored.AllSessions()) { var n = Guid.NewGuid().ToString("N"); map[s.Id] = n; s.Id = n; }
            foreach (var s in restored.AllSessions()) if (s.JumpSessionId != null && map.TryGetValue(s.JumpSessionId, out var j)) s.JumpSessionId = j;
            void Ids(FolderNode f) { f.Id = Guid.NewGuid().ToString("N"); foreach (var x in f.Folders) Ids(x); }
            Ids(restored);
            restored.Name = L.F("Из резервной копии {0:dd.MM.yyyy}", p.Made);
            restored.Expanded = true;
            Store.Root.Folders.Add(restored);
            foreach (var pr in p.Profiles)
                if (!Store.Profiles.Any(x => x.Id == pr.Id)) Store.Profiles.Add(pr);
        }
        Store.SaveSessions();
        Store.SaveProfiles();
        Store.SaveSettings();
    }
}
