using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace RemoteHub.Core;

/// <summary>
/// Session import from other clients: MobaXterm, mRemoteNG, RDCMan, SecureCRT.
/// Only addresses, ports, logins, domains and the folder structure are taken; passwords are not
/// (each of these programs encrypts them its own way, often with a key that is not ours to use).
/// </summary>
public static class ForeignImport
{
    // ------------------------------------------------------------------ text helpers

    /// <summary>Reads a text file that may be UTF-8 (with or without BOM) or the ANSI code page of this PC.</summary>
    static string ReadText(string file)
    {
        var bytes = File.ReadAllBytes(file);
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException)
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(bytes); }
            catch { return Encoding.Latin1.GetString(bytes); }
        }
    }

    static FolderNode SubFolder(FolderNode root, string path, char sep)
    {
        var cur = root;
        foreach (var part in (path ?? "").Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var next = cur.Folders.FirstOrDefault(f => string.Equals(f.Name, part, StringComparison.CurrentCultureIgnoreCase));
            if (next == null) { next = new FolderNode { Name = part, Expanded = false }; cur.Folders.Add(next); }
            cur = next;
        }
        return cur;
    }

    static int Int(string s, int def) => int.TryParse((s ?? "").Trim(), out var v) && v > 0 && v < 65536 ? v : def;

    // ------------------------------------------------------------------ MobaXterm

    /// <summary>Where MobaXterm keeps its settings when installed (the portable one keeps MobaXterm.ini next to the exe).</summary>
    public static string DefaultMobaDir()
    {
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MobaXterm");
        return Directory.Exists(d) ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    /// <summary>
    /// MobaXterm.ini or an exported *.mxtsessions file. Sections [Bookmarks], [Bookmarks_N] with SubRep=folder\sub
    /// and lines name=#type#field%field%… (type 109 SSH, 98 Telnet, 91 RDP, 128 VNC, 130 FTP, 140 SFTP, 131 Serial).
    /// </summary>
    public static FolderNode FromMobaXterm(string file)
    {
        var root = new FolderNode { Name = "MobaXterm" };
        FolderNode cur = root;
        bool inBookmarks = false;
        foreach (var raw in ReadText(file).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('['))
            {
                inBookmarks = line.StartsWith("[Bookmarks", StringComparison.OrdinalIgnoreCase);
                cur = root;
                continue;
            }
            if (!inBookmarks) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            var key = line[..eq];
            var val = line[(eq + 1)..];
            if (key.Equals("SubRep", StringComparison.OrdinalIgnoreCase)) { cur = SubFolder(root, val, '\\'); continue; }
            if (key.Equals("ImgNum", StringComparison.OrdinalIgnoreCase) || !val.StartsWith('#')) continue;
            var s = MobaSession(key.Trim(), val);
            if (s != null) cur.Sessions.Add(s);
        }
        return root;
    }

    static SessionInfo MobaSession(string name, string val)
    {
        // #109#0%host%22%user%… — the part between the 2nd and 3rd '#' holds the connection
        var parts = val.Split('#');
        if (parts.Length < 3 || !int.TryParse(parts[1], out var type)) return null;
        var f = parts[2].Split('%');
        Protocol? p = type switch
        {
            109 => Protocol.SSH, 98 => Protocol.Telnet, 91 => Protocol.RDP, 128 => Protocol.VNC,
            130 => Protocol.FTP, 140 => Protocol.SFTP, 131 => Protocol.Serial, _ => null,
        };
        if (p == null) return null;
        var s = new SessionInfo { Name = name, Protocol = p.Value, Port = ProtocolInfo.DefaultPort(p.Value) };
        if (p == Protocol.Serial)
        {
            var com = f.FirstOrDefault(x => x.StartsWith("COM", StringComparison.OrdinalIgnoreCase));
            if (com == null) return null;
            s.SerialPort = com.Split(' ')[0];
            int i = Array.IndexOf(f, com);
            if (i >= 0 && i + 1 < f.Length && int.TryParse(f[i + 1], out var baud) && baud > 0) s.BaudRate = baud;
            return s;
        }
        // the first field is a sub-type number for most kinds; the host follows it
        int h = f.Length > 1 && int.TryParse(f[0], out _) ? 1 : 0;
        if (f.Length <= h || string.IsNullOrWhiteSpace(f[h])) return null;
        s.Host = f[h].Trim();
        if (f.Length > h + 1) s.Port = Int(f[h + 1], s.Port);
        if (f.Length > h + 2 && !string.IsNullOrWhiteSpace(f[h + 2]) && f[h + 2] != "-1")
        {
            var u = f[h + 2].Trim();
            int bs = u.IndexOf('\\');
            if (bs > 0 && p == Protocol.RDP) { s.Domain = u[..bs]; u = u[(bs + 1)..]; }
            s.Username = u;
        }
        return s;
    }

    // ------------------------------------------------------------------ mRemoteNG

    public static string DefaultMremoteFile()
    {
        var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "mRemoteNG", "confCons.xml");
        return File.Exists(f) ? f : null;
    }

    /// <summary>mRemoteNG confCons.xml: nested Node elements, Type="Container" for folders.</summary>
    public static FolderNode FromMremoteNG(string file)
    {
        var doc = XDocument.Parse(ReadText(file));
        var top = doc.Root ?? throw new InvalidDataException("empty file");
        if (string.Equals((string)top.Attribute("FullFileEncryption"), "true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.T("Файл mRemoteNG зашифрован целиком. Отключите в mRemoteNG «Шифровать весь файл подключений» (Параметры → Безопасность), сохраните и повторите импорт."));
        var root = new FolderNode { Name = "mRemoteNG" };
        void Walk(XElement parent, FolderNode into)
        {
            foreach (var n in parent.Elements().Where(e => e.Name.LocalName == "Node"))
            {
                var name = (string)n.Attribute("Name") ?? "";
                if (string.Equals((string)n.Attribute("Type"), "Container", StringComparison.OrdinalIgnoreCase))
                {
                    var f = new FolderNode { Name = name.Length > 0 ? name : L.T("Папка"), Expanded = false };
                    into.Folders.Add(f);
                    Walk(n, f);
                    continue;
                }
                Protocol? p = ((string)n.Attribute("Protocol") ?? "").ToUpperInvariant() switch
                {
                    "SSH2" or "SSH1" => Protocol.SSH, "TELNET" => Protocol.Telnet, "RDP" => Protocol.RDP, "VNC" => Protocol.VNC,
                    _ => null,
                };
                var host = ((string)n.Attribute("Hostname") ?? "").Trim();
                if (p == null || host.Length == 0) continue;
                var s = new SessionInfo
                {
                    Name = name.Length > 0 ? name : host, Protocol = p.Value, Host = host,
                    Port = Int((string)n.Attribute("Port"), ProtocolInfo.DefaultPort(p.Value)),
                    Username = ((string)n.Attribute("Username") ?? "").Trim(),
                    Description = ((string)n.Attribute("Description") ?? "").Trim(),
                };
                if (p == Protocol.RDP) s.Domain = ((string)n.Attribute("Domain") ?? "").Trim();
                into.Sessions.Add(s);
            }
        }
        Walk(top, root);
        return root;
    }

    // ------------------------------------------------------------------ RDCMan

    /// <summary>Remote Desktop Connection Manager *.rdg: group/server elements, both the 2.7 and the 2.9+ layout.</summary>
    public static FolderNode FromRdcMan(string file)
    {
        var doc = XDocument.Parse(ReadText(file));
        var fileEl = doc.Root?.Element("file") ?? doc.Root ?? throw new InvalidDataException("empty file");
        var root = new FolderNode { Name = "RDCMan — " + (PropName(fileEl) is { Length: > 0 } fn ? fn : Path.GetFileNameWithoutExtension(file)) };
        void Walk(XElement parent, FolderNode into, (string user, string domain) inherited)
        {
            var cred = Creds(parent, inherited);
            foreach (var e in parent.Elements())
            {
                if (e.Name.LocalName == "group")
                {
                    var f = new FolderNode { Name = PropName(e) is { Length: > 0 } gn ? gn : L.T("Группа"), Expanded = false };
                    into.Folders.Add(f);
                    Walk(e, f, cred);
                }
                else if (e.Name.LocalName == "server")
                {
                    var host = PropName(e);
                    if (string.IsNullOrWhiteSpace(host)) continue;
                    var props = e.Element("properties") ?? e;
                    var display = (string)props.Element("displayName");
                    var (user, domain) = Creds(e, cred);
                    var s = new SessionInfo
                    {
                        Protocol = Protocol.RDP, Host = host.Trim(), Name = string.IsNullOrWhiteSpace(display) ? host.Trim() : display.Trim(),
                        Port = Int((string)e.Element("connectionSettings")?.Element("port"), 3389),
                        Username = user ?? "", Domain = domain ?? "",
                        Description = ((string)props.Element("comment") ?? "").Trim(),
                    };
                    into.Sessions.Add(s);
                }
            }
        }
        Walk(fileEl, root, (null, null));
        return root;
    }

    static string PropName(XElement e) => ((string)(e.Element("properties")?.Element("name") ?? e.Element("name")) ?? "").Trim();

    static (string, string) Creds(XElement e, (string user, string domain) inherited)
    {
        var lc = e.Element("logonCredentials");
        if (lc == null || (string)lc.Attribute("inherit") == "FromParent") return inherited;
        var u = ((string)lc.Element("userName") ?? "").Trim();
        var d = ((string)lc.Element("domain") ?? "").Trim();
        return (u.Length > 0 ? u : inherited.user, d.Length > 0 ? d : inherited.domain);
    }

    // ------------------------------------------------------------------ SecureCRT

    public static string DefaultSecureCrtDir()
    {
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VanDyke", "Config", "Sessions");
        return Directory.Exists(d) ? d : null;
    }

    /// <summary>SecureCRT Config\Sessions folder: one *.ini per session, subfolders are folders.</summary>
    public static FolderNode FromSecureCrt(string dir)
    {
        var root = new FolderNode { Name = "SecureCRT" };
        foreach (var file in Directory.EnumerateFiles(dir, "*.ini", SearchOption.AllDirectories))
        {
            var fn = Path.GetFileName(file);
            if (fn.Equals("__FolderData__.ini", StringComparison.OrdinalIgnoreCase) || fn.Equals("Default.ini", StringComparison.OrdinalIgnoreCase)) continue;
            SessionInfo s;
            try { s = SecureCrtSession(file); } catch { continue; }
            if (s == null) continue;
            var rel = Path.GetRelativePath(dir, Path.GetDirectoryName(file) ?? dir);
            SubFolder(root, rel == "." ? "" : rel, Path.DirectorySeparatorChar).Sessions.Add(s);
        }
        return root;
    }

    static SessionInfo SecureCrtSession(string file)
    {
        // lines like  S:"Hostname"=web01   D:"[SSH2] Port"=00000016 (hex)
        var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in ReadText(file).Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 5 || line[1] != ':' || line[2] != '"') continue;
            int q = line.IndexOf('"', 3);
            if (q < 0 || q + 1 >= line.Length || line[q + 1] != '=') continue;
            v[line[0] + ":" + line[3..q]] = line[(q + 2)..];
        }
        string S(string k) => v.TryGetValue("S:" + k, out var x) ? x.Trim() : "";
        int D(string k, int def) => v.TryGetValue("D:" + k, out var x) && int.TryParse(x.Trim(), NumberStyles.HexNumber, null, out var n) && n > 0 ? n : def;

        var proto = S("Protocol Name").ToUpperInvariant();
        Protocol? p = proto switch
        {
            "SSH2" or "SSH1" => Protocol.SSH, "TELNET" => Protocol.Telnet, "SERIAL" => Protocol.Serial, "RDP" => Protocol.RDP,
            _ => null,
        };
        if (p == null) return null;
        var s = new SessionInfo { Name = Path.GetFileNameWithoutExtension(file), Protocol = p.Value, Port = ProtocolInfo.DefaultPort(p.Value) };
        if (p == Protocol.Serial)
        {
            s.SerialPort = S("Com Port") is { Length: > 0 } com ? com : "COM1";
            s.BaudRate = D("Baud Rate", 9600);
            return s;
        }
        s.Host = S("Hostname");
        if (s.Host.Length == 0) return null;
        s.Username = S("Username");
        s.Port = p switch
        {
            Protocol.SSH => D(proto == "SSH1" ? "[SSH1] Port" : "[SSH2] Port", 22),
            Protocol.Telnet => D("Port", 23),
            _ => D("Port", s.Port),
        };
        return s;
    }
}
