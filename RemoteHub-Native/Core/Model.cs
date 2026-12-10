using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemoteHub.Core;

public enum Protocol { SSH, Telnet, RDP, VNC, SFTP, FTP, Local, Serial }

public static class ProtocolInfo
{
    public static int DefaultPort(Protocol p) => p switch
    {
        Protocol.SSH or Protocol.SFTP => 22,
        Protocol.Telnet => 23,
        Protocol.RDP => 3389,
        Protocol.VNC => 5900,
        Protocol.FTP => 21,
        _ => 0
    };

    public static bool IsTerminal(Protocol p) => p is Protocol.SSH or Protocol.Telnet or Protocol.Local or Protocol.Serial;
    public static bool NeedsHost(Protocol p) => p is not (Protocol.Local or Protocol.Serial);

    public static bool TryParse(string s, out Protocol p)
    {
        s = (s ?? "").Trim().ToLowerInvariant();
        switch (s)
        {
            case "ssh": case "ssh2": p = Protocol.SSH; return true;
            case "telnet": p = Protocol.Telnet; return true;
            case "rdp": case "mstsc": p = Protocol.RDP; return true;
            case "vnc": p = Protocol.VNC; return true;
            case "sftp": case "scp": p = Protocol.SFTP; return true;
            case "ftp": case "ftps": p = Protocol.FTP; return true;
            case "local": case "cmd": case "powershell": case "shell": p = Protocol.Local; return true;
            case "serial": case "com": p = Protocol.Serial; return true;
        }
        p = Protocol.SSH; return false;
    }
}

/// <summary>
/// Saved passwords. Always wrapped with Windows DPAPI (tied to this Windows account). With the optional master
/// password they are also sealed to a P-256 key pair: anyone can seal (saving a password needs no prompt), only the
/// private key opens, and it is stored encrypted with a key derived from the master password (PBKDF2-SHA256).
/// So malware running as the user gets only ciphertext until the user unlocks; changing the master password just
/// re-wraps the private key.
///
/// Format: plain DPAPI = base64(DPAPI(utf8)); with master = "m1:" + base64(DPAPI(len | ephemeralPub | nonce | tag | ct)).
/// </summary>
public static class Secret
{
    const string Prefix = "m1:";
    const int Iterations = 600_000;
    static readonly object Sync = new();
    static byte[] _priv;              // PKCS#8 private key while unlocked
    static DateTime _lastUse, _cancelledAt;

    /// <summary>Asks for the master password on the UI thread (set by the UI). Returns true when unlocked.</summary>
    public static Func<bool> UnlockPrompt;
    public static event Action StateChanged;

    public static bool MasterEnabled => !string.IsNullOrEmpty(Store.Settings.MasterPublicKey);
    public static bool Unlocked { get { lock (Sync) return _priv != null; } }

    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        var data = Encoding.UTF8.GetBytes(plain);
        bool m = MasterEnabled;
        if (m) data = Seal(data, Store.Settings.MasterPublicKey);
        var b = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        return (m ? Prefix : "") + Convert.ToBase64String(b);
    }

    public static string Unprotect(string enc)
    {
        if (string.IsNullOrEmpty(enc)) return null;
        try
        {
            bool m = enc.StartsWith(Prefix, StringComparison.Ordinal);
            var b = ProtectedData.Unprotect(Convert.FromBase64String(m ? enc[Prefix.Length..] : enc), null, DataProtectionScope.CurrentUser);
            if (m)
            {
                if (!EnsureUnlocked()) return null;
                byte[] priv;
                lock (Sync) { priv = _priv; _lastUse = DateTime.Now; }
                if (priv == null) return null;
                b = Open(b, priv);
            }
            return Encoding.UTF8.GetString(b);
        }
        catch { return null; }
    }

    /// <summary>True if the value can only be read after unlocking.</summary>
    public static bool IsSealed(string enc) => enc != null && enc.StartsWith(Prefix, StringComparison.Ordinal);

    static bool EnsureUnlocked()
    {
        if (Unlocked) return true;
        // one cancel covers the burst of reads that follows (password + key passphrase, several tabs…)
        if ((DateTime.Now - _cancelledAt).TotalSeconds < 5) return false;
        var ok = UnlockPrompt?.Invoke() == true && Unlocked;
        if (!ok) _cancelledAt = DateTime.Now;
        return ok;
    }

    // ---------------------------------------------------------------- crypto

    static byte[] Seal(byte[] data, string publicKeyB64)
    {
        using var recipient = ECDiffieHellman.Create();
        recipient.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyB64), out _);
        using var eph = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var key = eph.DeriveKeyFromHash(recipient.PublicKey, HashAlgorithmName.SHA256);
        var ephPub = eph.ExportSubjectPublicKeyInfo();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16]; var ct = new byte[data.Length];
        using (var gcm = new AesGcm(key, 16)) gcm.Encrypt(nonce, data, ct, tag, ephPub);
        CryptographicOperations.ZeroMemory(key);
        var o = new byte[1 + ephPub.Length + 12 + 16 + ct.Length];
        o[0] = (byte)ephPub.Length;
        ephPub.CopyTo(o, 1); nonce.CopyTo(o, 1 + ephPub.Length); tag.CopyTo(o, 13 + ephPub.Length); ct.CopyTo(o, 29 + ephPub.Length);
        return o;
    }

    static byte[] Open(byte[] blob, byte[] priv)
    {
        int pl = blob[0];
        var ephPub = blob.AsSpan(1, pl).ToArray();
        var nonce = blob.AsSpan(1 + pl, 12); var tag = blob.AsSpan(13 + pl, 16); var ct = blob.AsSpan(29 + pl);
        using var me = ECDiffieHellman.Create();
        me.ImportPkcs8PrivateKey(priv, out _);
        using var eph = ECDiffieHellman.Create();
        eph.ImportSubjectPublicKeyInfo(ephPub, out _);
        var key = me.DeriveKeyFromHash(eph.PublicKey, HashAlgorithmName.SHA256);
        var plain = new byte[ct.Length];
        using (var gcm = new AesGcm(key, 16)) gcm.Decrypt(nonce, ct, tag, plain, ephPub);
        CryptographicOperations.ZeroMemory(key);
        return plain;
    }

    /// <summary>iterations(4) | salt(16) | nonce(12) | tag(16) | encrypted private key.</summary>
    static string Wrap(byte[] priv, string master)
    {
        var salt = RandomNumberGenerator.GetBytes(16); var nonce = RandomNumberGenerator.GetBytes(12);
        var key = Rfc2898DeriveBytes.Pbkdf2(master, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var tag = new byte[16]; var ct = new byte[priv.Length];
        using (var gcm = new AesGcm(key, 16)) gcm.Encrypt(nonce, priv, ct, tag);
        CryptographicOperations.ZeroMemory(key);
        var o = new byte[48 + ct.Length];
        BitConverter.GetBytes(Iterations).CopyTo(o, 0); salt.CopyTo(o, 4); nonce.CopyTo(o, 20); tag.CopyTo(o, 32); ct.CopyTo(o, 48);
        return Convert.ToBase64String(o);
    }

    static byte[] Unwrap(string wrapped, string master)
    {
        var b = Convert.FromBase64String(wrapped);
        int iter = BitConverter.ToInt32(b, 0);
        if (iter < 100_000 || iter > 10_000_000) throw new CryptographicException("bad iterations");
        var key = Rfc2898DeriveBytes.Pbkdf2(master, b.AsSpan(4, 16).ToArray(), iter, HashAlgorithmName.SHA256, 32);
        var priv = new byte[b.Length - 48];
        try { using var gcm = new AesGcm(key, 16); gcm.Decrypt(b.AsSpan(20, 12), b.AsSpan(48), b.AsSpan(32, 16), priv); }
        finally { CryptographicOperations.ZeroMemory(key); }
        return priv;
    }

    // ---------------------------------------------------------------- lock state

    /// <summary>Checks the master password and unlocks. False = wrong password.</summary>
    public static bool TryUnlock(string master)
    {
        if (!MasterEnabled || string.IsNullOrEmpty(master)) return false;
        byte[] priv;
        try { priv = Unwrap(Store.Settings.MasterPrivateKey, master); }
        catch (CryptographicException) { return false; }
        catch (FormatException) { return false; }
        lock (Sync) { _priv = priv; _lastUse = DateTime.Now; }
        StateChanged?.Invoke();
        return true;
    }

    public static void Lock()
    {
        lock (Sync)
        {
            if (_priv == null) return;
            CryptographicOperations.ZeroMemory(_priv);
            _priv = null;
        }
        StateChanged?.Invoke();
    }

    /// <summary>Locks after the idle time set in the settings (0 = only on exit). Called by a UI timer.</summary>
    public static void LockIfIdle()
    {
        int min = Store.Settings.MasterLockMinutes;
        bool idle;
        lock (Sync) idle = _priv != null && min > 0 && (DateTime.Now - _lastUse).TotalMinutes >= min;
        if (idle) Lock();
    }

    // ---------------------------------------------------------------- enable / change / disable

    /// <summary>Every stored secret as (read, write) pairs, for re-encryption.</summary>
    static IEnumerable<(Func<string> get, Action<string> set)> AllSecrets()
    {
        foreach (var s in Store.Root.AllSessions())
        {
            var x = s;
            yield return (() => x.PasswordEnc, v => x.PasswordEnc = v);
            yield return (() => x.KeyPassphraseEnc, v => x.KeyPassphraseEnc = v);
        }
        foreach (var p in Store.Profiles)
        {
            var x = p;
            yield return (() => x.PasswordEnc, v => x.PasswordEnc = v);
            yield return (() => x.KeyPassphraseEnc, v => x.KeyPassphraseEnc = v);
        }
    }

    /// <summary>Re-encrypts all secrets with the current mode. Unreadable values (other PC / account) stay as they are.</summary>
    static int Reencrypt(List<(Action<string> set, string plain)> plain)
    {
        int n = 0;
        foreach (var (set, p) in plain) { set(Protect(p)); n++; }
        Store.SaveSessions(); Store.SaveProfiles(); Store.SaveSettings();
        return n;
    }

    static List<(Action<string>, string)> ReadAll()
    {
        var list = new List<(Action<string>, string)>();
        foreach (var (get, set) in AllSecrets())
        {
            var enc = get();
            if (string.IsNullOrEmpty(enc)) continue;
            var p = Unprotect(enc);
            if (p != null) list.Add((set, p));
        }
        return list;
    }

    /// <summary>Turns the master password on and seals every saved password with it. Returns the number re-encrypted.</summary>
    public static int Enable(string master)
    {
        if (MasterEnabled) throw new InvalidOperationException(L.T("Мастер-пароль уже задан"));
        var plain = ReadAll();
        using var ec = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var priv = ec.ExportPkcs8PrivateKey();
        Store.Settings.MasterPublicKey = Convert.ToBase64String(ec.ExportSubjectPublicKeyInfo());
        Store.Settings.MasterPrivateKey = Wrap(priv, master);
        lock (Sync) { _priv = priv; _lastUse = DateTime.Now; }
        var n = Reencrypt(plain);
        StateChanged?.Invoke();
        return n;
    }

    /// <summary>New master password (the vault must be unlocked). Saved passwords are not touched.</summary>
    public static void Change(string master)
    {
        byte[] priv; lock (Sync) priv = _priv?.ToArray();
        if (priv == null) throw new InvalidOperationException(L.T("Сначала разблокируйте пароли"));
        Store.Settings.MasterPrivateKey = Wrap(priv, master);
        CryptographicOperations.ZeroMemory(priv);
        Store.SaveSettings();
    }

    /// <summary>Back to DPAPI only (the vault must be unlocked). Returns the number re-encrypted.</summary>
    public static int Disable()
    {
        if (!Unlocked) throw new InvalidOperationException(L.T("Сначала разблокируйте пароли"));
        var plain = ReadAll();
        Store.Settings.MasterPublicKey = null;
        Store.Settings.MasterPrivateKey = null;
        var n = Reencrypt(plain);
        Lock();
        StateChanged?.Invoke();
        return n;
    }
}

public class SessionInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = L.T("Новая сессия");
    public Protocol Protocol { get; set; } = Protocol.SSH;
    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    public string Description { get; set; } = "";

    // Authentication
    public string Username { get; set; } = "";
    public string PasswordEnc { get; set; }
    public bool UseKey { get; set; }
    public string KeyFile { get; set; } = "";
    public string KeyPassphraseEnc { get; set; }
    /// <summary>"" = RemoteHub (saved/asked), "bitwarden" = Bitwarden vault, "profile" = shared auth profile.</summary>
    public string CredSource { get; set; } = "";
    public string BitwardenItemId { get; set; }
    public string BitwardenItemName { get; set; }
    /// <summary>Id of the shared authentication profile used when CredSource == "profile".</summary>
    public string CredProfileId { get; set; }
    public bool UseAgent { get; set; }
    public string AgentKeyFilter { get; set; } = "";

    // Terminal
    public string Encoding { get; set; } = "utf-8";
    public string FontFamily { get; set; } = "";
    public int FontSize { get; set; }
    public int Scrollback { get; set; } = 10000;
    public string ColorScheme { get; set; } = "";
    public string CursorStyle { get; set; } = "block";
    public bool CopyOnSelect { get; set; } = true;
    public bool RightClickPaste { get; set; }
    public int KeepAliveSec { get; set; } = 30;
    public string StartupCommand { get; set; } = "";
    public string LocalShell { get; set; } = "powershell.exe";
    public string StartDirectory { get; set; } = "";
    public List<string> Forwards { get; set; } = new();
    /// <summary>Id of a saved SSH session to go through (jump host / ProxyJump); empty = direct.</summary>
    public string JumpSessionId { get; set; }
    public bool SysMonitor { get; set; } = true;
    public string TerminalType { get; set; } = "xterm-256color";

    // Serial
    public string SerialPort { get; set; } = "COM1";
    public int BaudRate { get; set; } = 9600;
    public int DataBits { get; set; } = 8;
    public string Parity { get; set; } = "None";
    public string StopBits { get; set; } = "One";

    // RDP
    public string Domain { get; set; } = "";
    public string RdpResolution { get; set; } = "fit";
    public int RdpColorDepth { get; set; } = 32;
    public bool RdpClipboard { get; set; } = true;
    public bool RdpDrives { get; set; }
    public bool RdpPrinters { get; set; }
    public int RdpSound { get; set; }
    public bool RdpAdmin { get; set; }
    public bool RdpNla { get; set; } = true;
    public int RdpKeyboardHook { get; set; } = 1;
    /// <summary>On tab resize: "dynamic" (change resolution live), "reconnect" (smart reconnect), "scale" (stretch picture), "none".</summary>
    public string RdpResize { get; set; } = "dynamic";
    /// <summary>Remote display scale in percent (100–300); 0 = same as this PC.</summary>
    public int RdpScale { get; set; }
    /// <summary>Record audio from this computer (microphone redirection).</summary>
    public bool RdpMicrophone { get; set; }

    // VNC
    public bool VncViewOnly { get; set; }
    public bool VncScale { get; set; } = true;
    public bool VncShared { get; set; } = true;

    // FTP
    public string FtpEncryption { get; set; } = "none";
    public bool FtpPassive { get; set; } = true;
    public string RemoteStartPath { get; set; } = "";

    public DateTime? LastConnected { get; set; }

    [JsonIgnore]
    public string Password
    {
        get => Secret.Unprotect(PasswordEnc);
        set => PasswordEnc = Secret.Protect(value);
    }

    [JsonIgnore]
    public string KeyPassphrase
    {
        get => Secret.Unprotect(KeyPassphraseEnc);
        set => KeyPassphraseEnc = Secret.Protect(value);
    }

    /// <summary>Password entered at runtime but not saved.</summary>
    [JsonIgnore] public string RuntimePassword { get; set; }

    [JsonIgnore] public bool IsTransient { get; set; }

    /// <summary>Private key text loaded from a vault at runtime (never saved).</summary>
    [JsonIgnore] public string RuntimeKeyText { get; set; }

    public string EffectivePassword() => RuntimePassword ?? Password;

    public SessionInfo Clone()
    {
        var c = JsonSerializer.Deserialize<SessionInfo>(JsonSerializer.Serialize(this, Store.JsonOpts), Store.JsonOpts);
        c.RuntimePassword = RuntimePassword;
        c.RuntimeKeyText = RuntimeKeyText;
        c.IsTransient = IsTransient;
        return c;
    }

    public string Url()
    {
        var p = Protocol.ToString().ToLowerInvariant();
        if (Protocol == Protocol.Local)
        {
            // only the program name: the full command line can be very long
            var cmd = (LocalShell ?? "").Trim();
            string exe = cmd.StartsWith("\"") ? cmd[1..].Split('"')[0] : cmd.Split(' ')[0];
            return "local://" + Path.GetFileName(exe);
        }
        if (Protocol == Protocol.Serial) return $"serial://{SerialPort}:{BaudRate}";
        var u = string.IsNullOrEmpty(Username) ? "" : (string.IsNullOrEmpty(Domain) ? Username : Domain + "\\" + Username) + "@";
        return $"{p}://{u}{Host}:{Port}";
    }
}

public class FolderNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = L.T("Папка");
    public bool Expanded { get; set; } = true;
    public List<FolderNode> Folders { get; set; } = new();
    public List<SessionInfo> Sessions { get; set; } = new();
    /// <summary>Set on the top folder of an attached team file (never written to sessions.json).</summary>
    [JsonIgnore] public string TeamId { get; set; }

    public IEnumerable<SessionInfo> AllSessions()
    {
        foreach (var s in Sessions) yield return s;
        foreach (var f in Folders)
            foreach (var s in f.AllSessions()) yield return s;
    }

    public int CountItems() => Sessions.Count + Folders.Sum(f => 1 + f.CountItems());

    public FolderNode FindParentOf(SessionInfo s)
    {
        if (Sessions.Contains(s)) return this;
        foreach (var f in Folders) { var r = f.FindParentOf(s); if (r != null) return r; }
        return null;
    }

    public FolderNode FindParentOf(FolderNode node)
    {
        if (Folders.Contains(node)) return this;
        foreach (var f in Folders) { var r = f.FindParentOf(node); if (r != null) return r; }
        return null;
    }

    public bool Contains(FolderNode node) => node == this || Folders.Any(f => f.Contains(node));

    public string PathOf(SessionInfo s, string prefix = "")
    {
        if (Sessions.Contains(s)) return prefix;
        foreach (var f in Folders)
        {
            var r = f.PathOf(s, prefix.Length == 0 ? f.Name : prefix + " / " + f.Name);
            if (r != null) return r;
        }
        return null;
    }
}

public class AppSettings
{
    public string Theme { get; set; } = "Light";
    // Renamed in JSON so older settings files (where the default was "right") start on the left.
    [JsonPropertyName("SessionsOnRight")]
    public bool TreeOnRight { get; set; }
    public bool TreeVisible { get; set; } = true;
    public int TreeWidth { get; set; } = 260;
    public bool ToolbarVisible { get; set; } = true;
    public bool AddressBarVisible { get; set; } = true;
    public bool StatusBarVisible { get; set; } = true;
    public bool ComposeBarVisible { get; set; }
    public string Layout { get; set; } = "Single";
    public int[] Bounds { get; set; }
    public bool Maximized { get; set; } = true;
    public List<string> History { get; set; } = new();
    public string FontFamily { get; set; } = "Consolas";
    public int FontSize { get; set; } = 14;
    public string ColorScheme { get; set; } = "Xshell";
    public string Renderer { get; set; } = "DirectWrite";
    public bool Ligatures { get; set; } = true;
    public bool ConfirmCloseConnected { get; set; } = true;
    public string LogFolder { get; set; } = "";
    public Dictionary<string, string> KnownHosts { get; set; } = new();
    public string BitwardenCli { get; set; } = "";
    public string BitwardenServer { get; set; } = "";
    /// <summary>User-changed shortcuts: action id → "Ctrl+Shift+I, Ctrl+F4" ("" = no key).</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new();
    public int BitwardenLockMinutes { get; set; } = 15;

    /// <summary>Saved commands (Tools → Snippets); variables {host} {user} {port} {name} {?Question}.</summary>
    public List<Snippet> Snippets { get; set; } = Snippet.Defaults();
    /// <summary>Colour rules for terminal output (only text the server left in the default colour).</summary>
    public List<HighlightRule> Highlights { get; set; } = HighlightRule.Defaults();
    public bool HighlightEnabled { get; set; } = true;
    /// <summary>Text editor for remote files ("" = found automatically: VS Code, Notepad++, Notepad).</summary>
    public string TextEditor { get; set; } = "";
    /// <summary>Last list in File → WSL / Docker / Kubernetes (0, 1, 2).</summary>
    public int LocalTargetKind { get; set; }
    /// <summary>Shared session files attached on this PC (Tools → Team sessions).</summary>
    public List<TeamFile> TeamFiles { get; set; } = new();

    // Whole-window lock (needs the master password)
    public bool AppLockEnabled { get; set; }
    public bool AppLockOnStart { get; set; } = true;
    public int AppLockMinutes { get; set; } = 15;
    public bool AppLockOnWinLock { get; set; } = true;

    // Authentication profiles ↔ Bitwarden
    /// <summary>"off", "manual" or "auto" — when profiles are synced with Bitwarden.</summary>
    public string ProfileSync { get; set; } = "off";
    /// <summary>"pc" (default), "both" or "bw" — where profile passwords are kept.</summary>
    public string ProfileStorage { get; set; } = "pc";
    /// <summary>Bitwarden folder that RemoteHub profiles live in.</summary>
    public string BitwardenFolder { get; set; } = "RemoteHub";
    public DateTime? ProfileSyncedAt { get; set; }
    /// <summary>One-time 2.4.4 fix of Light terminal schemes set by an accidental mouse-wheel scroll.</summary>
    public bool SchemeFixDone { get; set; }
    /// <summary>Host tags were added once to the profiles of sessions bound before 2.6.2.</summary>
    public bool HostTagsDone { get; set; }
    /// <summary>Check GitHub for a new version at startup (at most once a day).</summary>
    public bool CheckUpdates { get; set; } = true;
    /// <summary>Anonymous daily "in use" signal (see Telemetry); sent only after the notice was shown.</summary>
    public bool Telemetry { get; set; } = true;
    public bool TelemetryNoticeShown { get; set; }
    /// <summary>Random install id for the statistics (not derived from the machine or the user).</summary>
    public string InstallId { get; set; }
    public DateTime? TelemetryLast { get; set; }
    public DateTime? UpdateCheckedAt { get; set; }
    /// <summary>Version the user chose to skip ("Пропустить эту версию").</summary>
    public string SkippedUpdate { get; set; } = "";
    /// <summary>Interface language: "ru", "en" or empty = as in Windows. Applies after a restart.</summary>
    public string Language { get; set; } = "";

    // Optional master password (see Secret)
    /// <summary>Public key that seals saved passwords; null = no master password (DPAPI only).</summary>
    public string MasterPublicKey { get; set; }
    /// <summary>Private key encrypted with the master password.</summary>
    public string MasterPrivateKey { get; set; }
    /// <summary>Lock saved passwords after this many idle minutes (0 = until the program is closed).</summary>
    public int MasterLockMinutes { get; set; }
}

/// <summary>
/// A reusable authentication profile (login + password/key), applied to any session — like Xshell's
/// credential profiles. Can mirror to a Bitwarden login item: name, username, password, and tags in the notes.
/// </summary>
public class CredentialProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = L.T("Профиль");
    public string Username { get; set; } = "";
    public string Domain { get; set; } = "";
    public string PasswordEnc { get; set; }
    public bool UseKey { get; set; }
    public string KeyFile { get; set; } = "";
    public string KeyPassphraseEnc { get; set; }
    public bool UseAgent { get; set; }
    public string AgentKeyFilter { get; set; } = "";
    /// <summary>Free-text tags (hosts / IPs), one per line or space-separated, like a session description.</summary>
    public string Tags { get; set; } = "";
    /// <summary>Linked Bitwarden item id (when mirrored to the vault).</summary>
    public string BitwardenItemId { get; set; }
    public DateTime? Modified { get; set; }

    [JsonIgnore]
    public string Password { get => Secret.Unprotect(PasswordEnc); set => PasswordEnc = Secret.Protect(value); }
    [JsonIgnore]
    public string KeyPassphrase { get => Secret.Unprotect(KeyPassphraseEnc); set => KeyPassphraseEnc = Secret.Protect(value); }

    /// <summary>Password held only in memory (Bitwarden-only storage: never written to disk).</summary>
    [JsonIgnore] public string RuntimePassword { get; set; }
    public string EffectivePassword() => RuntimePassword ?? Password;

    public CredentialProfile Clone()
    {
        var c = (CredentialProfile)MemberwiseClone();
        c.RuntimePassword = RuntimePassword;
        return c;
    }
}

public static class Store
{
    public static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool Portable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    public static string Dir
    {
        get
        {
            // Portable mode: if "portable.txt" sits next to the exe, keep data there.
            var exeDir = AppContext.BaseDirectory;
            if (File.Exists(Path.Combine(exeDir, "portable.txt"))) return Path.Combine(exeDir, "data");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteHub");
        }
    }

    public static FolderNode Root { get; private set; } = new() { Name = L.T("Все сессии") };
    public static AppSettings Settings { get; private set; } = new();
    public static List<CredentialProfile> Profiles { get; private set; } = new();

    static string SessionsFile => Path.Combine(Dir, "sessions.json");
    static string SettingsFile => Path.Combine(Dir, "settings.json");
    static string ProfilesFile => Path.Combine(Dir, "profiles.json");

    public static void Load()
    {
        Directory.CreateDirectory(Dir);
        try
        {
            if (File.Exists(SessionsFile))
                Root = JsonSerializer.Deserialize<FolderNode>(File.ReadAllText(SessionsFile), JsonOpts) ?? Root;
        }
        catch (Exception ex)
        {
            File.Copy(SessionsFile, SessionsFile + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
            MessageBox.Show(L.T("Не удалось прочитать sessions.json: ") + ex.Message + L.T("\nСоздана резервная копия."), "RemoteHub");
        }
        Root.Name = L.T("Все сессии");
        try
        {
            if (File.Exists(SettingsFile))
                Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), JsonOpts) ?? Settings;
        }
        catch { }
        try
        {
            if (File.Exists(ProfilesFile))
                Profiles = JsonSerializer.Deserialize<List<CredentialProfile>>(File.ReadAllText(ProfilesFile), JsonOpts) ?? Profiles;
        }
        catch { }
        FixAccidentalLightSchemes();
        ScrubHistory();
    }

    /// <summary>Before 2.4.5 a "user:password@host" typed in the address bar could land in the history as is.</summary>
    static void ScrubHistory()
    {
        bool changed = false;
        for (int i = 0; i < Settings.History.Count; i++)
        {
            var h = Settings.History[i] ?? "";
            var clean = System.Text.RegularExpressions.Regex.Replace(h, @"^((?:[a-z]+://)?[^@\s:/]+):[^@\s]*@", "$1@", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (clean != h) { Settings.History[i] = clean; changed = true; }
        }
        if (changed) try { SaveSettings(); } catch { }
    }

    /// <summary>
    /// Before 2.4.3 the mouse wheel over a closed list changed it while scrolling a dialog, which switched
    /// terminals to the white "Light" scheme unnoticed. Once, with the dark theme, such schemes are reset.
    /// </summary>
    static void FixAccidentalLightSchemes()
    {
        if (Settings.SchemeFixDone) return;
        Settings.SchemeFixDone = true;
        if (Settings.Theme == "Dark")
        {
            if (Settings.ColorScheme == "Light") Settings.ColorScheme = "Xshell";
            bool changed = false;
            foreach (var s in Root.AllSessions())
                if (s.ColorScheme == "Light") { s.ColorScheme = ""; changed = true; }
            if (changed) try { SaveSessions(); } catch { }
        }
        try { SaveSettings(); } catch { }
    }

    public static void SaveProfiles()
    {
        Directory.CreateDirectory(Dir);
        var tmp = ProfilesFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Profiles, JsonOpts));
        File.Move(tmp, ProfilesFile, true);
    }

    public static CredentialProfile Profile(string id) =>
        string.IsNullOrEmpty(id) ? null : Profiles.FirstOrDefault(p => p.Id == id);

    public static void SaveSessions()
    {
        Directory.CreateDirectory(Dir);
        var tmp = SessionsFile + ".tmp";
        // team folders live in their own encrypted files, not in sessions.json
        var own = Root.Folders.Any(f => f.TeamId != null)
            ? new FolderNode { Id = Root.Id, Name = Root.Name, Expanded = Root.Expanded, Sessions = Root.Sessions, Folders = Root.Folders.Where(f => f.TeamId == null).ToList() }
            : Root;
        File.WriteAllText(tmp, JsonSerializer.Serialize(own, JsonOpts));
        File.Move(tmp, SessionsFile, true);
        Team.SaveAll();
    }

    /// <summary>Settings restored from a backup.</summary>
    public static void ReplaceSettings(AppSettings s) => Settings = s;

    public static void SaveSettings()
    {
        Directory.CreateDirectory(Dir);
        // atomic, like the other files: a crash mid-write must not lose the pinned host keys
        var tmp = SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Settings, JsonOpts));
        File.Move(tmp, SettingsFile, true);
    }

    public static void AddHistory(string entry)
    {
        if (string.IsNullOrWhiteSpace(entry)) return;
        Settings.History.RemoveAll(h => string.Equals(h, entry, StringComparison.OrdinalIgnoreCase));
        Settings.History.Insert(0, entry);
        if (Settings.History.Count > 30) Settings.History.RemoveRange(30, Settings.History.Count - 30);
        SaveSettings();
    }
}

public class Snippet
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Optional group shown in the list ("Docker", "Диагностика"…).</summary>
    public string Group { get; set; } = "";
    /// <summary>Press Enter after the text.</summary>
    public bool Enter { get; set; } = true;

    public static List<Snippet> Defaults() => new()
    {
        new() { Group = "Linux", Name = L.T("Место на дисках"), Text = "df -h" },
        new() { Group = "Linux", Name = L.T("Память"), Text = "free -h" },
        new() { Group = "Linux", Name = L.T("Самые тяжёлые процессы"), Text = "ps aux --sort=-%mem | head -15" },
        new() { Group = "Linux", Name = L.T("Журнал службы"), Text = "journalctl -u {?" + L.T("Служба") + "} -n 100 --no-pager" },
        new() { Group = "Docker", Name = L.T("Контейнеры"), Text = "docker ps -a" },
        new() { Group = "Docker", Name = L.T("Логи контейнера"), Text = "docker logs --tail 100 {?" + L.T("Контейнер") + "}" },
    };
}

public class HighlightRule
{
    /// <summary>Regular expression (case-insensitive).</summary>
    public string Pattern { get; set; } = "";
    /// <summary>"#RRGGBB".</summary>
    public string Color { get; set; } = "#E06C75";
    public bool On { get; set; } = true;

    public static List<HighlightRule> Defaults() => new()
    {
        new() { Pattern = @"\b(error|errors|failed|failure|fatal|denied|refused|critical|panic|ошибка|ошибки)\b", Color = "#F05A5A" },
        new() { Pattern = @"\b(warn|warning|warnings|deprecated|timeout|предупреждение)\b", Color = "#E5B94A" },
        new() { Pattern = @"\b(ok|success|successful|succeeded|done|passed|active \(running\))\b", Color = "#5FBF6A" },
    };
}
