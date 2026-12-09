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

public static class Secret
{
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return null;
        var b = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(b);
    }

    public static string Unprotect(string enc)
    {
        if (string.IsNullOrEmpty(enc)) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(enc), null, DataProtectionScope.CurrentUser)); }
        catch { return null; }
    }
}

public class SessionInfo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Новая сессия";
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

    public string EffectivePassword() => RuntimePassword ?? Password;

    public SessionInfo Clone()
    {
        var c = JsonSerializer.Deserialize<SessionInfo>(JsonSerializer.Serialize(this, Store.JsonOpts), Store.JsonOpts);
        c.RuntimePassword = RuntimePassword;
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
    public string Name { get; set; } = "Папка";
    public bool Expanded { get; set; } = true;
    public List<FolderNode> Folders { get; set; } = new();
    public List<SessionInfo> Sessions { get; set; } = new();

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
    public bool ConfirmCloseConnected { get; set; } = true;
    public string LogFolder { get; set; } = "";
    public Dictionary<string, string> KnownHosts { get; set; } = new();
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

    public static FolderNode Root { get; private set; } = new() { Name = "Все сессии" };
    public static AppSettings Settings { get; private set; } = new();

    static string SessionsFile => Path.Combine(Dir, "sessions.json");
    static string SettingsFile => Path.Combine(Dir, "settings.json");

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
            MessageBox.Show("Не удалось прочитать sessions.json: " + ex.Message + "\nСоздана резервная копия.", "RemoteHub");
        }
        Root.Name = "Все сессии";
        try
        {
            if (File.Exists(SettingsFile))
                Settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), JsonOpts) ?? Settings;
        }
        catch { }
    }

    public static void SaveSessions()
    {
        Directory.CreateDirectory(Dir);
        var tmp = SessionsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Root, JsonOpts));
        File.Move(tmp, SessionsFile, true);
    }

    public static void SaveSettings()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(Settings, JsonOpts));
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
