using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Renci.SshNet.Security;

namespace RemoteHub.Core;

// =========================================================================== SSH agent

/// <summary>
/// Client for the OpenSSH agent protocol over the Windows named pipe "openssh-ssh-agent".
/// Served by Bitwarden Desktop (SSH agent), Windows OpenSSH agent, KeePassXC/KeeAgent, 1Password.
/// Private keys never leave the agent; it only signs the login challenge.
/// </summary>
public static class SshAgent
{
    public const string PipeName = "openssh-ssh-agent";
    const byte REQUEST_IDENTITIES = 11, IDENTITIES_ANSWER = 12, SIGN_REQUEST = 13, SIGN_RESPONSE = 14;

    public sealed record Identity(byte[] Blob, string Comment, string KeyType);

    public static bool Available => File.Exists(@"\\.\pipe\" + PipeName);

    static byte[] Call(byte[] request, int timeoutMs = 60000)
    {
        // Identification: whoever serves the pipe (another user could create it first) may learn who we are,
        // but can't impersonate us and act with our rights
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.None,
            System.Security.Principal.TokenImpersonationLevel.Identification);
        pipe.Connect(3000);
        var len = BitConverter.GetBytes(request.Length); Array.Reverse(len);
        pipe.Write(len); pipe.Write(request); pipe.Flush();
        var hdr = ReadExact(pipe, 4, timeoutMs);
        int n = (hdr[0] << 24) | (hdr[1] << 16) | (hdr[2] << 8) | hdr[3];
        if (n <= 0 || n > 1 << 20) throw new IOException(L.T("Неверный ответ SSH-агента"));
        return ReadExact(pipe, n, timeoutMs);
    }

    static byte[] ReadExact(Stream s, int n, int timeoutMs)
    {
        var b = new byte[n]; int got = 0;
        var t = Stopwatch.StartNew();
        while (got < n)
        {
            var task = s.ReadAsync(b, got, n - got);
            if (!task.Wait(Math.Max(1, timeoutMs - (int)t.ElapsedMilliseconds))) throw new TimeoutException(L.T("SSH-агент не ответил (подтверждение в Bitwarden?)"));
            if (task.Result <= 0) throw new EndOfStreamException();
            got += task.Result;
        }
        return b;
    }

    static void PutString(List<byte> o, byte[] v) { var l = BitConverter.GetBytes(v.Length); Array.Reverse(l); o.AddRange(l); o.AddRange(v); }
    static int GetInt(byte[] b, ref int p) { int v = (b[p] << 24) | (b[p + 1] << 16) | (b[p + 2] << 8) | b[p + 3]; p += 4; return v; }
    static byte[] GetString(byte[] b, ref int p)
    {
        int l = GetInt(b, ref p);
        if (l < 0 || l > b.Length - p) throw new IOException(L.T("Неверный ответ SSH-агента"));
        var r = new byte[l]; Array.Copy(b, p, r, 0, l); p += l; return r;
    }

    public static List<Identity> List()
    {
        var r = Call(new[] { REQUEST_IDENTITIES }, 10000);
        if (r[0] != IDENTITIES_ANSWER) throw new IOException(L.T("SSH-агент отказал в списке ключей"));
        int p = 1, n = GetInt(r, ref p);
        var list = new List<Identity>();
        for (int i = 0; i < n; i++)
        {
            var blob = GetString(r, ref p);
            var comment = Encoding.UTF8.GetString(GetString(r, ref p));
            int q = 0;
            var type = Encoding.ASCII.GetString(GetString(blob, ref q));
            list.Add(new Identity(blob, comment, type));
        }
        return list;
    }

    public static byte[] Sign(byte[] blob, byte[] data, uint flags)
    {
        var o = new List<byte> { SIGN_REQUEST };
        PutString(o, blob); PutString(o, data);
        var f = BitConverter.GetBytes(flags); Array.Reverse(f); o.AddRange(f);
        var r = Call(o.ToArray());
        if (r[0] != SIGN_RESPONSE) throw new IOException(L.T("SSH-агент отказал в подписи (запрос отклонён?)"));
        int p = 1;
        return GetString(r, ref p);
    }

    /// <summary>Host algorithm whose signature is produced by the agent.</summary>
    sealed class AgentAlgorithm : HostAlgorithm
    {
        readonly byte[] _blob; readonly uint _flags;
        public AgentAlgorithm(string name, byte[] blob, uint flags) : base(name) { _blob = blob; _flags = flags; }
        public override byte[] Data => _blob;
        public override byte[] Sign(byte[] data) => SshAgent.Sign(_blob, data, _flags);
        public override bool VerifySignature(byte[] data, byte[] signature) => throw new NotSupportedException();
    }

    sealed class AgentKey : IPrivateKeySource
    {
        public IReadOnlyCollection<HostAlgorithm> HostKeyAlgorithms { get; }
        public AgentKey(Identity id)
        {
            HostKeyAlgorithms = id.KeyType == "ssh-rsa"
                ? new HostAlgorithm[] { new AgentAlgorithm("rsa-sha2-512", id.Blob, 4), new AgentAlgorithm("rsa-sha2-256", id.Blob, 2), new AgentAlgorithm("ssh-rsa", id.Blob, 0) }
                : new HostAlgorithm[] { new AgentAlgorithm(id.KeyType, id.Blob, 0) };
        }
    }

    /// <summary>Key sources for SSH.NET; <paramref name="filter"/> matches the key comment (empty = all keys).</summary>
    public static IPrivateKeySource[] KeySources(string filter, string host = null, string user = null)
    {
        if (!Available) return Array.Empty<IPrivateKeySource>();
        var ids = List();
        if (!string.IsNullOrWhiteSpace(filter))
            ids = ids.Where(i => i.Comment.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        else if (ids.Count > 5)
        {
            // OpenSSH drops the connection after MaxAuthTries (6) rejected keys: prefer keys named after the host/user
            var pref = ids.Where(i => (!string.IsNullOrEmpty(host) && i.Comment.Contains(host, StringComparison.OrdinalIgnoreCase)) ||
                                      (!string.IsNullOrEmpty(user) && i.Comment.Contains(user, StringComparison.OrdinalIgnoreCase))).ToList();
            ids = (pref.Count > 0 ? pref : ids).Take(5).ToList();
        }
        return ids.Select(i => (IPrivateKeySource)new AgentKey(i)).ToArray();
    }
}

// =========================================================================== Bitwarden

public sealed class VaultItem
{
    public string Id, Name, Folder, FolderId, Notes;
    public int Type;               // 1 login, 2 note, 3 card, 4 identity, 5 ssh key
    public string User, Password;
    public List<string> Uris = new();
    public string PrivateKey, PublicKey, Fingerprint;
    /// <summary>Custom fields "name=value" (Bitwarden "fields").</summary>
    public List<string> Fields = new();
    /// <summary>Set by ranking: item carries a tag like "ssh-172.16.10.10" for the current session.</summary>
    public bool Tagged;
    public bool IsSshKey => Type == 5;
    public override string ToString() => Name;
}

/// <summary>
/// Bitwarden / Vaultwarden through the official CLI (bw). The master password is passed via an
/// environment variable (never on the command line), the session key lives in memory only and is
/// dropped after the idle timeout.
/// </summary>
public static class Bitwarden
{
    static string _session;
    static DateTime _lastUse;
    static List<VaultItem> _items;
    static DateTime _itemsAt;
    static Dictionary<string, string> _folders;
    /// <summary>Background sync + read of items and folders after unlock; the picker waits for it instead of starting its own.</summary>
    static Task _loading;
    /// <summary>Last "bw status" (raw, before the session check). Every bw call takes seconds, so it is asked in advance.</summary>
    static (string status, string email, string server)? _status;
    static DateTime _statusAt;
    static System.Threading.Timer _lockTimer;
    static readonly object Sync = new();

    public static event Action StateChanged;

    public static string FindCli()
    {
        var p = Store.Settings.BitwardenCli;
        if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        var cands = new List<string>();
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            cands.Add(Path.Combine(dir.Trim(), "bw.exe"));
            cands.Add(Path.Combine(dir.Trim(), "bw.cmd"));
        }
        var appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        cands.Add(Path.Combine(appdata, "npm", "bw.cmd"));
        cands.Add(Path.Combine(local, "Microsoft", "WinGet", "Links", "bw.exe"));
        cands.Add(Path.Combine(home, "scoop", "shims", "bw.exe"));
        cands.Add(Path.Combine(local, "Programs", "Bitwarden CLI", "bw.exe"));
        return cands.FirstOrDefault(File.Exists);
    }

    public static bool IsUnlocked => _session != null;

    static (int code, string stdout, string stderr) Run(string args, Dictionary<string, string> env = null, string stdin = null, int timeoutMs = 60000)
    {
        var cli = FindCli() ?? throw new FileNotFoundException(L.T("Bitwarden CLI (bw) не найден. Установите: winget install Bitwarden.CLI — или укажите путь в Параметрах."));
        bool cmd = cli.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo(cmd ? "cmd.exe" : cli, cmd ? $"/c \"\"{cli}\" {args}\"" : args)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = stdin != null,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        psi.Environment["BW_NOINTERACTION"] = "true";
        psi.Environment["NODE_NO_WARNINGS"] = "1";
        if (_session != null) psi.Environment["BW_SESSION"] = _session;
        if (env != null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        using var p = Process.Start(psi)!;
        if (stdin != null) { p.StandardInput.Write(stdin); p.StandardInput.Close(); }
        var outT = p.StandardOutput.ReadToEndAsync();
        var errT = p.StandardError.ReadToEndAsync();
        var verb = args.Split(' ', 2)[0];   // only the command: the rest may hold an e-mail or an item id
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } Diag.Error("bitwarden", $"bw {verb}: timeout"); throw new TimeoutException(L.T("bw не ответил вовремя")); }
        var res = (p.ExitCode, outT.Result.Trim(), errT.Result.Trim());
        if (res.ExitCode == 0) Diag.Info("bitwarden", $"bw {verb}: ok");
        else Diag.Warn("bitwarden", $"bw {verb}: exit {res.ExitCode}: {res.Item3.Split('\n')[0]}");
        return res;
    }

    /// <summary>Returns "unauthenticated", "locked" or "unlocked" plus the account e-mail and server.</summary>
    public static (string status, string email, string server) Status()
    {
        var (code, o, e) = Run("status");
        if (code != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
        var j = JsonDocument.Parse(o).RootElement;
        string S(string n) => j.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var raw = (S("status"), S("userEmail"), S("serverUrl"));
        lock (Sync) { _status = raw; _statusAt = DateTime.Now; }
        return Adjust(raw);
    }

    static (string status, string email, string server) Adjust((string status, string email, string server) s)
    {
        if (s.status == "unlocked" && _session == null) s.status = "locked"; // CLI unlocked elsewhere, but we have no key
        if (s.status == "locked" && _session != null) s.status = "unlocked";
        return s;
    }

    /// <summary>Status from the last check if it is recent, otherwise asks the CLI.</summary>
    public static (string status, string email, string server) CachedStatus(int maxMinutes = 30)
    {
        lock (Sync)
            if (_status is { } s && (DateTime.Now - _statusAt).TotalMinutes < maxMinutes) return Adjust(s);
        return Status();
    }

    static void ForgetStatus() { lock (Sync) _status = null; }

    /// <summary>
    /// At startup, when Bitwarden is in use: asks the CLI for its status in the background, so the first
    /// master-password prompt does not wait for it.
    /// </summary>
    public static void WarmUp()
    {
        if (IsUnlocked || FindCli() == null) return;
        bool used = ProfileEngine.BitwardenEnabled || !string.IsNullOrEmpty(Store.Settings.BitwardenServer)
            || Store.Root.AllSessions().Any(s => s.CredSource == "bitwarden" || !string.IsNullOrEmpty(s.BitwardenItemId));
        if (used) Task.Run(() => { try { Status(); } catch { } });
    }

    public const string CloudUs = "https://vault.bitwarden.com", CloudEu = "https://vault.bitwarden.eu";

    /// <summary>Server the CLI is configured for (empty = Bitwarden cloud, US).</summary>
    public static string ConfiguredServer()
    {
        try { var (c, o, _) = Run("config server"); return c == 0 ? o.Trim() : ""; } catch { return ""; }
    }

    /// <summary>Points the CLI at a self-hosted Bitwarden/Vaultwarden (only possible while logged out).</summary>
    public static void SetServer(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http"))
            throw new ArgumentException(L.T("Адрес сервера должен начинаться с https:// (например https://vault.example.ru)"));
        var server = u.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (!SafeArg(server) || server.Any(char.IsWhiteSpace)) throw new ArgumentException(L.T("Недопустимые символы в адресе сервера"));
        ForgetStatus();
        var (code, o, e) = Run($"config server \"{server}\"");
        if (code != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
    }

    static bool SafeArg(string s) => !string.IsNullOrEmpty(s) && s.IndexOfAny(new[] { '"', '\r', '\n', '&', '|', '<', '>', '^', '%', '!', '`' }) < 0;

    /// <summary>
    /// Item ids go onto the bw command line (through cmd.exe for bw.cmd). They come from session files and the vault,
    /// so only a GUID is accepted — "x & calc" would otherwise run a command.
    /// </summary>
    static string Id(string id) => Guid.TryParse(id, out var g) ? g.ToString("D")
        : throw new ArgumentException(L.T("Недопустимый идентификатор записи Bitwarden"));

    /// <summary>
    /// Logs in with e-mail + master password (+ optional 2FA). On success the vault is unlocked as well.
    /// Returns null on success or the CLI error text. method: 0 authenticator app, 1 e-mail, 3 YubiKey.
    /// </summary>
    public static string LoginWithPassword(string email, string password, int? method, string code)
    {
        if (!SafeArg(email)) return L.T("Недопустимые символы в e-mail");
        if (code != null && !code.All(char.IsLetterOrDigit)) return L.T("Код 2FA должен состоять из букв и цифр");
        var args = $"login \"{email.Trim()}\" --passwordenv RH_BW_MASTER --raw";
        if (method != null) args += $" --method {method}";
        if (!string.IsNullOrEmpty(code)) args += $" --code {code}";
        var (rc, o, e) = Run(args, new() { ["RH_BW_MASTER"] = password }, timeoutMs: 120000);
        if (rc != 0 || string.IsNullOrWhiteSpace(o) || o.Contains(' ')) return string.IsNullOrEmpty(e) ? (o.Length > 0 ? o : L.T("Вход не выполнен")) : e;
        lock (Sync) { _session = o.Trim(); _items = null; _folders = null; _status = null; Touch(); }
        StartLoad(sync: true);
        StateChanged?.Invoke();
        return null;
    }

    /// <summary>Asks the server to e-mail a 2FA code (the CLI sends it when e-mail 2FA is requested without a code).</summary>
    public static void RequestEmailCode(string email, string password)
    {
        if (!SafeArg(email)) return;
        try { Run($"login \"{email.Trim()}\" --passwordenv RH_BW_MASTER --method 1", new() { ["RH_BW_MASTER"] = password }, timeoutMs: 60000); } catch { }
    }

    /// <summary>Logs in with a personal API key (no 2FA / new-device prompt), then unlocks with the master password.</summary>
    public static string LoginWithApiKey(string clientId, string clientSecret, string masterPassword)
    {
        var (rc, o, e) = Run("login --apikey", new() { ["BW_CLIENTID"] = clientId.Trim(), ["BW_CLIENTSECRET"] = clientSecret.Trim() }, timeoutMs: 120000);
        if (rc != 0) return string.IsNullOrEmpty(e) ? o : e;
        try { Unlock(masterPassword); } catch (Exception ex) { return L.T("Вход выполнен, но разблокировать не удалось: ") + ex.Message; }
        return null;
    }

    public static void Logout()
    {
        lock (Sync) { _session = null; _items = null; _folders = null; _status = null; }
        try { Run("logout"); } catch { }
        StateChanged?.Invoke();
    }

    public static bool SameServer(string a, string b)
    {
        static string N(string s) => (s ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        var x = N(a); var y = N(b);
        if (x.Length == 0) x = CloudUs; if (y.Length == 0) y = CloudUs;
        return x == y || (x.Contains("bitwarden.com") && y.Contains("bitwarden.com"));
    }

    public static void Unlock(string masterPassword)
    {
        var (code, o, e) = Run("unlock --passwordenv RH_BW_MASTER --raw", new() { ["RH_BW_MASTER"] = masterPassword });
        if (code != 0 || string.IsNullOrWhiteSpace(o)) throw new Exception(string.IsNullOrEmpty(e) ? L.T("Неверный мастер-пароль") : e);
        lock (Sync)
        {
            _session = o.Trim();
            _items = null; _folders = null;
            Touch();
        }
        StartLoad(sync: true);   // the window that asked for the vault opens at once; it waits for this load
        StateChanged?.Invoke();
    }

    public static void Lock()
    {
        lock (Sync)
        {
            if (_session != null) { try { Run("lock"); } catch { } }
            _session = null; _items = null; _folders = null;
            _lockTimer?.Dispose(); _lockTimer = null;
        }
        StateChanged?.Invoke();
    }

    static void Touch()
    {
        _lastUse = DateTime.Now;
        int minutes = Math.Max(1, Store.Settings.BitwardenLockMinutes);
        _lockTimer ??= new System.Threading.Timer(_ =>
        {
            if (_session != null && (DateTime.Now - _lastUse).TotalMinutes >= Math.Max(1, Store.Settings.BitwardenLockMinutes)) Lock();
        }, null, 30000, 30000);
        _ = minutes;
    }

    /*
     * "bw list" reads the CLI's local copy of the vault; it only changes after "bw sync" or our own writes
     * (which drop the cache). So the cache lives while the vault is unlocked, and "Refresh" syncs and reads again.
     */

    /// <summary>Starts (or joins) the background load: optional sync, then items and folders read side by side.</summary>
    static Task StartLoad(bool sync)
    {
        lock (Sync)
        {
            if (_loading is { IsCompleted: false }) return _loading;
            var s = _session;
            if (s == null) return Task.CompletedTask;
            _loading = Task.Run(() =>
            {
                if (sync) { try { Run("sync"); } catch { } }
                var a = Task.Run(() => ReadItems(s));
                var b = Task.Run(() => ReadFolders(s));
                try { Task.WaitAll(a, b); } catch { }   // errors show when the picker asks again
            });
            return _loading;
        }
    }

    /// <summary>Gets the latest vault from the server, then reads it again (the picker's "Refresh").</summary>
    public static Task Reload()
    {
        Task running;
        lock (Sync) running = _loading is { IsCompleted: false } ? _loading : null;
        return running != null ? running.ContinueWith(_ => StartLoad(sync: true)).Unwrap() : StartLoad(sync: true);
    }

    /// <summary>Waits for a background load in progress (if any). Not on the UI thread.</summary>
    static void WaitLoading()
    {
        Task t;
        lock (Sync) t = _loading;
        if (t is { IsCompleted: false }) { try { t.Wait(); } catch { } }
    }

    static string SessionOrThrow()
    {
        lock (Sync)
        {
            if (_session == null) throw new InvalidOperationException(L.T("Хранилище Bitwarden заблокировано"));
            Touch();
            return _session;
        }
    }

    static List<VaultItem> ReadItems(string session)
    {
        var (code, o, e) = Run("list items");
        if (code != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
        var list = Parse(o);
        lock (Sync) if (_session == session) { _items = list; _itemsAt = DateTime.Now; }
        return list;
    }

    static Dictionary<string, string> ReadFolders(string session)
    {
        var (code, o, e) = Run("list folders");
        if (code != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
        var d = new Dictionary<string, string>();
        foreach (var f in JsonDocument.Parse(o).RootElement.EnumerateArray())
        {
            // "No Folder" comes with id null
            var id = f.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
            var name = f.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (!string.IsNullOrEmpty(id) && !string.IsNullOrWhiteSpace(name)) d[id] = name.Trim();
        }
        lock (Sync) if (_session == session) _folders = d;
        return d;
    }

    /// <summary>Items already read (null if none yet), for showing a window at once.</summary>
    public static (List<VaultItem> items, Dictionary<string, string> folders) Cached()
    {
        lock (Sync) return _session == null ? (null, null) : (_items, _folders);
    }

    public static List<VaultItem> Items(bool refresh = false)
    {
        var s = SessionOrThrow();
        if (!refresh)
        {
            lock (Sync) if (_items != null) return _items;
            WaitLoading();
            lock (Sync) if (_items != null && _session == s) return _items;
        }
        return ReadItems(s);
    }

    /// <summary>Folder id → name. Bitwarden shows "Work/Servers" as a "Servers" folder inside "Work".</summary>
    public static Dictionary<string, string> Folders(bool refresh = false)
    {
        var s = SessionOrThrow();
        if (!refresh)
        {
            lock (Sync) if (_folders != null) return _folders;
            WaitLoading();
            lock (Sync) if (_folders != null && _session == s) return _folders;
        }
        return ReadFolders(s);
    }

    static List<VaultItem> Parse(string json)
    {
        var list = new List<VaultItem>();
        foreach (var it in JsonDocument.Parse(json).RootElement.EnumerateArray())
        {
            string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var vi = new VaultItem { Id = S(it, "id"), Name = S(it, "name"), Notes = S(it, "notes"), FolderId = S(it, "folderId"), Type = it.TryGetProperty("type", out var t) ? t.GetInt32() : 0 };
            if (it.TryGetProperty("login", out var login) && login.ValueKind == JsonValueKind.Object)
            {
                vi.User = S(login, "username"); vi.Password = S(login, "password");
                if (login.TryGetProperty("uris", out var uris) && uris.ValueKind == JsonValueKind.Array)
                    foreach (var u in uris.EnumerateArray()) { var s = S(u, "uri"); if (!string.IsNullOrEmpty(s)) vi.Uris.Add(s); }
            }
            if (it.TryGetProperty("fields", out var fl) && fl.ValueKind == JsonValueKind.Array)
                foreach (var f in fl.EnumerateArray()) vi.Fields.Add($"{S(f, "name")}={(f.TryGetProperty("type", out var ft) && ft.ValueKind == JsonValueKind.Number && ft.GetInt32() == 1 ? "" : S(f, "value"))}");
            if (it.TryGetProperty("sshKey", out var k) && k.ValueKind == JsonValueKind.Object)
            {
                vi.PrivateKey = S(k, "privateKey"); vi.PublicKey = S(k, "publicKey"); vi.Fingerprint = S(k, "keyFingerprint");
            }
            if (vi.Type is 1 or 5) list.Add(vi);
        }
        return list;
    }

    static readonly string[] TagSplit = { " ", "\t", "\r", "\n", ",", ";", "|", "(", ")", "[", "]", "{", "}", "\"", "'", "=", "/" };

    /// <summary>
    /// What a session looks like to tags. Display lists (Exact/Host/User) are the tags we suggest;
    /// matching itself parses item tokens, so short/full domain names and both "DOM\user" / "user@dom" forms work.
    /// </summary>
    public sealed class SessionTags
    {
        public readonly HashSet<string> Host = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Exact = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> User = new(StringComparer.OrdinalIgnoreCase);
        public string Login, Domain;
        public string[] Protos = Array.Empty<string>();
        public List<string> HostNames = new();
        /// <summary>Free tags from the session description: an item carrying one of them counts as a host match.</summary>
        public readonly HashSet<string> Extra = new(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<string> All => Exact.Concat(Host).Concat(User).Concat(Extra);
    }

    /// <summary>Splits "DOM\user", "user@dom" or "user" into (user, domain).</summary>
    public static (string user, string domain) SplitLogin(string s)
    {
        s = (s ?? "").Trim();
        int bs = s.IndexOf('\\');
        if (bs > 0) return (s[(bs + 1)..], s[..bs]);
        int at = s.LastIndexOf('@');
        if (at > 0 && at < s.Length - 1) return (s[..at], s[(at + 1)..]);
        return (s, null);
    }

    /// <summary>"corp.lan" equals "CORP" (short NetBIOS-style name = first label).</summary>
    public static bool SameDomain(string a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        a = a.Trim().ToLowerInvariant(); b = b.Trim().ToLowerInvariant();
        if (a == b) return true;
        return a.Split('.')[0] == b.Split('.')[0];
    }

    public static SessionTags TagsOf(SessionInfo s)
    {
        var t = new SessionTags();
        if (s == null) return t;
        var host = (s.Host ?? "").Trim();
        var (user, dom) = SplitLogin(s.Username);
        if (!string.IsNullOrWhiteSpace(s.Domain)) dom = s.Domain.Trim();
        t.Login = user; t.Domain = string.IsNullOrWhiteSpace(dom) ? null : dom;
        t.Protos = s.Protocol switch
        {
            Protocol.SFTP => new[] { "sftp", "ssh" },
            Protocol.SSH => new[] { "ssh", "sftp" },
            Protocol.FTP => new[] { "ftp", "ftps" },
            _ => new[] { s.Protocol.ToString().ToLowerInvariant() }
        };
        // session names with spaces can't be written as a tag, skip them
        t.HostNames = new[] { host, (s.Name ?? "").Trim() }.Where(x => x.Length > 0 && !x.Any(char.IsWhiteSpace)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var p in t.Protos)
            foreach (var n in t.HostNames)
            {
                t.Host.Add($"{p}-{n}");
                if (user.Length > 0)
                {
                    if (t.Domain != null) t.Exact.Add($"{p}-{t.Domain}\\{user}@{n}");
                    t.Exact.Add($"{p}-{user}@{n}");
                }
            }
        if (user.Length > 0)
        {
            if (t.Domain != null) t.User.Add($"user-{user}@{t.Domain}");
            t.User.Add($"user-{user}");
        }
        foreach (var tok in (s.Description ?? "").Split(TagSplit, StringSplitOptions.RemoveEmptyEntries))
        {
            var x = tok.Trim('.', ':', '#');
            if (x.Length >= 4 && x.Contains('-') && !x.StartsWith("user-", StringComparison.OrdinalIgnoreCase)) t.Extra.Add(x);
        }
        return t;
    }

    /// <summary>Kept for callers that only need the flat list.</summary>
    public static HashSet<string> TagsFor(SessionInfo s) => new(TagsOf(s).All, StringComparer.OrdinalIgnoreCase);

    static List<string> ItemTokens(VaultItem i)
    {
        var list = new List<string>();
        void Add(string text) { if (!string.IsNullOrEmpty(text)) foreach (var tok in text.Split(TagSplit, StringSplitOptions.RemoveEmptyEntries)) { var x = tok.Trim('.', ':', '#'); if (x.Length > 0) list.Add(x); } }
        Add(i.Notes); Add(i.Name); foreach (var f in i.Fields) Add(f);
        return list;
    }

    /// <summary>
    /// How well a "user@dom" / "DOM\user" / "user" value fits the session login:
    /// 2 = same user and same domain, 1 = same user, tag without domain, 0 = no (other user or other domain).
    /// </summary>
    static int UserFit(string value, SessionTags t)
    {
        if (string.IsNullOrEmpty(t.Login)) return 0;
        var (u, d) = SplitLogin(value);
        if (!string.Equals(u, t.Login, StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.IsNullOrEmpty(d)) return 1;
        return t.Domain != null && SameDomain(d, t.Domain) ? 2 : 0;
    }

    /// <summary>
    /// 0 = no tag. Exact user@host (domain matched 45 / no domain 40), host + matching user (33 / 30),
    /// host only 20, user tag only (domain 4 / plain 3 — weaker than an address match).
    /// </summary>
    static int TagScore(VaultItem i, SessionTags t)
    {
        int exact = 0, userTag = 0; bool host = false;
        foreach (var tok in ItemTokens(i))
        {
            if (t.Extra.Contains(tok)) { host = true; continue; }
            if (tok.StartsWith("user-", StringComparison.OrdinalIgnoreCase))
            {
                userTag = Math.Max(userTag, UserFit(tok[5..], t));
                continue;
            }
            foreach (var p in t.Protos)
            {
                if (!tok.StartsWith(p + "-", StringComparison.OrdinalIgnoreCase)) continue;
                var rest = tok[(p.Length + 1)..];
                int at = rest.LastIndexOf('@');
                if (at > 0)
                {
                    if (!t.HostNames.Any(n => string.Equals(n, rest[(at + 1)..], StringComparison.OrdinalIgnoreCase))) continue;
                    host = true; // a tag for some user on this host still points at the host
                    exact = Math.Max(exact, UserFit(rest[..at], t));
                }
                else if (t.HostNames.Any(n => string.Equals(n, rest, StringComparison.OrdinalIgnoreCase))) host = true;
            }
        }
        int login = string.IsNullOrEmpty(i.User) ? 0 : UserFit(i.User, t);
        if (exact == 2) return 45;
        if (exact == 1) return 40;
        if (host && (userTag == 2 || login == 2)) return 33;
        if (host && (userTag == 1 || login == 1)) return 30;
        if (host) return 20;
        if (userTag == 2) return 4;
        if (userTag == 1) return 3;
        return 0;
    }

    static bool UriMatches(VaultItem i, SessionInfo s)
    {
        var host = s?.Host?.ToLowerInvariant() ?? "";
        if (host.Length == 0) return false;
        var proto = s.Protocol.ToString().ToLowerInvariant();
        return i.Uris.Any(uri =>
        {
            uri = uri.ToLowerInvariant();
            if (uri.StartsWith(proto + "://" + host)) return true;
            var u = uri.Contains("://") ? uri[(uri.IndexOf("://") + 3)..] : uri;
            u = u.Split('/', ':')[0];
            if (u.Contains('@')) u = u[(u.IndexOf('@') + 1)..];
            return u == host;
        });
    }

    static int Score(VaultItem i, SessionInfo s, SessionTags t, int tag)
    {
        int score = tag;
        if (UriMatches(i, s)) score += 5;
        if (score > 0 && !string.IsNullOrEmpty(i.User)) score += UserFit(i.User, t); // +2 same user and domain, +1 same user
        return score;
    }

    /// <summary>Items ordered for a session: tags (user@host, host+user, host, user), then address match, then the rest.</summary>
    public static List<VaultItem> Ranked(SessionInfo s, IEnumerable<VaultItem> items)
    {
        var t = TagsOf(s);
        var scored = items.Select(i => { int tag = TagScore(i, t); return (i, tag, sc: Score(i, s, t, tag)); }).ToList();
        foreach (var x in scored) x.i.Tagged = x.tag > 0;
        return scored.OrderByDescending(x => x.sc).ThenBy(x => x.i.Name).Select(x => x.i).ToList();
    }

    /// <summary>Best item for a session: explicit link, else best tag/address match (a bare user tag is not enough).</summary>
    public static VaultItem Find(SessionInfo s)
    {
        var items = Items();
        if (!string.IsNullOrEmpty(s.BitwardenItemId))
            return items.FirstOrDefault(i => i.Id == s.BitwardenItemId);
        var t = TagsOf(s);
        return items.Select(i => { int tag = TagScore(i, t); return (i, tag, sc: Score(i, s, t, tag)); })
            .Where(x => x.tag >= 20 || (x.tag < 10 && UriMatches(x.i, s)))
            .OrderByDescending(x => x.sc).Select(x => x.i).FirstOrDefault();
    }

    /// <summary>Saves a login item (JSON goes through stdin, never on the command line).</summary>
    public static void SaveLogin(string name, string user, string password, string uri)
    {
        var item = new
        {
            type = 1, name, notes = L.T("Создано RemoteHub"),
            login = new { username = user, password, uris = new[] { new { uri, match = (int?)null } } }
        };
        var json = JsonSerializer.Serialize(item);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        var (code, o, e) = Run("create item", stdin: b64);
        if (code != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
        lock (Sync) _items = null;
    }

    static string Enc64(object o) => Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o)));

    /// <summary>Returns the id of the Bitwarden folder, creating it if needed.</summary>
    public static string EnsureFolder(string name)
    {
        var (lc, lo, le) = Run("list folders");
        if (lc != 0) throw new Exception(string.IsNullOrEmpty(le) ? lo : le);
        foreach (var f in JsonDocument.Parse(lo).RootElement.EnumerateArray())
            if (string.Equals(f.GetProperty("name").GetString(), name, StringComparison.OrdinalIgnoreCase))
                return f.GetProperty("id").GetString();
        var (cc, co, ce) = Run("create folder", stdin: Enc64(new { name }));
        if (cc != 0) throw new Exception(string.IsNullOrEmpty(ce) ? co : ce);
        lock (Sync) _folders = null;
        return JsonDocument.Parse(co).RootElement.GetProperty("id").GetString();
    }

    /// <summary>Creates or updates a login item (name, username, password, notes); returns the item id.</summary>
    public static string UpsertLogin(string id, string name, string user, string password, string notes, string folderId)
    {
        var login = new { username = user, password, uris = Array.Empty<object>() };
        if (string.IsNullOrEmpty(id))
        {
            var (c, o, e) = Run("create item", stdin: Enc64(new { type = 1, name, notes, folderId, login }));
            if (c != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
            lock (Sync) _items = null;
            return JsonDocument.Parse(o).RootElement.GetProperty("id").GetString();
        }
        // edit: fetch current item, patch fields, send back
        var (gc, go, ge) = Run($"get item {Id(id)}");
        if (gc != 0) { // item gone — recreate
            return UpsertLogin(null, name, user, password, notes, folderId);
        }
        using var doc = JsonDocument.Parse(go);
        var root = doc.RootElement;
        var patched = new Dictionary<string, object>();
        foreach (var p in root.EnumerateObject()) patched[p.Name] = JsonSerializer.Deserialize<object>(p.Value.GetRawText());
        patched["name"] = name; patched["notes"] = notes; patched["folderId"] = folderId;
        patched["login"] = new { username = user, password };
        var (uc, uo, ue) = Run($"edit item {Id(id)}", stdin: Enc64(patched));
        if (uc != 0) throw new Exception(string.IsNullOrEmpty(ue) ? uo : ue);
        lock (Sync) _items = null;
        return id;
    }

    /// <summary>Saves an SSH key item (Bitwarden type 5); returns its id. The key goes through stdin only.</summary>
    public static string SaveSshKey(string name, string privateKey, string publicKey, string fingerprint, string notes, string folderId)
    {
        var item = new { type = 5, name, notes, folderId, sshKey = new { privateKey, publicKey, keyFingerprint = fingerprint } };
        var (c, o, e) = Run("create item", stdin: Enc64(item));
        if (c != 0) throw new Exception(string.IsNullOrEmpty(e) ? o : e);
        lock (Sync) _items = null;
        return JsonDocument.Parse(o).RootElement.GetProperty("id").GetString();
    }

    public static void DeleteItem(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        Run($"delete item {Id(id)}");
        lock (Sync) _items = null;
    }

    public static VaultItem GetItem(string id)
    {
        if (string.IsNullOrEmpty(id) || !Guid.TryParse(id, out _)) return null;
        var (c, o, _) = Run($"get item {Id(id)}");
        if (c != 0) return null;
        try { return Parse("[" + o + "]").FirstOrDefault(); } catch { return null; }
    }

    /// <summary>Makes sure the vault is unlocked, asking for the master password in our window. Must run on the UI thread.</summary>
    public static bool EnsureUnlocked(IWin32Window owner)
    {
        if (IsUnlocked) return true;
        (string status, string email, string server) st;
        try { Cursor.Current = Cursors.WaitCursor; st = CachedStatus(); }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Bitwarden", MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        finally { Cursor.Current = Cursors.Default; }
        if (st.status == "unauthenticated")
        {
            // first time: our sign-in window (server, e-mail/password/2FA or API key); it unlocks the vault too
            LoginRequested?.Invoke();
            return IsUnlocked;
        }
        string error = null;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var pr = UI.Dialogs.Password(L.F("Мастер-пароль Bitwarden{0}", (string.IsNullOrEmpty(st.email) ? "" : L.T(" для ") + st.email)) +
                (error == null ? "" : $"\n{error}"), false);
            if (pr == null) return false;
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                Unlock(pr.Value.password);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                // the remembered status was old: the CLI got logged out meanwhile → our sign-in window
                if (ex.Message.Contains("not logged in", StringComparison.OrdinalIgnoreCase))
                {
                    ForgetStatus();
                    try { if (Status().status == "unauthenticated") { LoginRequested?.Invoke(); return IsUnlocked; } } catch { }
                }
            }
            finally { Cursor.Current = Cursors.Default; }
        }
        return false;
    }

    public static event Action LoginRequested;
}
