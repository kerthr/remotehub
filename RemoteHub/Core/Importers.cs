using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace RemoteHub.Core;

public static class Importers
{
    /// <summary>Imports an Xshell "Sessions" folder (*.xsh INI files, sub-folders become folders).</summary>
    public static FolderNode FromXshell(string dir)
    {
        var f = new FolderNode { Name = "Xshell — " + Path.GetFileName(dir.TrimEnd('\\')) };
        Walk(dir, f);
        return f;

        static void Walk(string d, FolderNode node)
        {
            foreach (var sub in Directory.GetDirectories(d))
            {
                var child = new FolderNode { Name = Path.GetFileName(sub), Expanded = false };
                Walk(sub, child);
                if (child.CountItems() > 0) node.Folders.Add(child);
            }
            foreach (var file in Directory.GetFiles(d, "*.xsh"))
            {
                try
                {
                    var s = ParseXsh(file);
                    if (s != null) node.Sessions.Add(s);
                }
                catch { }
            }
        }
    }

    static SessionInfo ParseXsh(string file)
    {
        var ini = ReadIni(file);
        string Get(string section, string key) =>
            ini.TryGetValue(section, out var sec) && sec.TryGetValue(key, out var v) ? v : null;
        string Any(string key) => ini.Values.Select(s => s.TryGetValue(key, out var v) ? v : null).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        var host = Get("CONNECTION", "Host") ?? Any("Host");
        var proto = (Get("CONNECTION", "Protocol") ?? Any("Protocol") ?? "SSH").Trim();
        var s = new SessionInfo { Name = Path.GetFileNameWithoutExtension(file), Host = host ?? "" };
        s.Protocol = proto.ToUpperInvariant() switch
        {
            "TELNET" or "RLOGIN" => Protocol.Telnet,
            "SFTP" => Protocol.SFTP,
            "SERIAL" => Protocol.Serial,
            "LOCAL" => Protocol.Local,
            "RDP" => Protocol.RDP,
            _ => Protocol.SSH
        };
        s.Port = int.TryParse(Get("CONNECTION", "Port") ?? Any("Port"), out var port) && port > 0 ? port : ProtocolInfo.DefaultPort(s.Protocol);
        s.Username = Get("CONNECTION:AUTHENTICATION", "UserName") ?? Any("UserName") ?? "";
        s.Description = Get("CONNECTION", "Description") ?? "";
        var enc = Any("Encoding");
        if (!string.IsNullOrEmpty(enc) && enc.Contains("1251")) s.Encoding = "windows-1251";
        var keepAlive = Get("CONNECTION", "KeepAliveInterval");
        if (int.TryParse(keepAlive, out var ka) && ka > 0) s.KeepAliveSec = ka;
        if (s.Protocol == Protocol.Serial)
        {
            var com = Any("Port") ?? Any("ComPort");
            if (int.TryParse(Any("BaudRate"), out var b)) s.BaudRate = b;
        }
        if (string.IsNullOrEmpty(s.Host) && s.Protocol is not (Protocol.Local or Protocol.Serial)) return null;
        return s;
    }

    static Dictionary<string, Dictionary<string, string>> ReadIni(string file)
    {
        var bytes = File.ReadAllBytes(file);
        string text = bytes.Length > 1 && bytes[0] == 0xFF && bytes[1] == 0xFE ? Encoding.Unicode.GetString(bytes)
            : bytes.Length > 2 && bytes[0] == 0xEF && bytes[1] == 0xBB ? Encoding.UTF8.GetString(bytes)
            : Encoding.Default.GetString(bytes);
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
        f.Name = "Импорт — " + Path.GetFileNameWithoutExtension(file);
        return f;
    }
}
