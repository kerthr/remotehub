using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Management.Infrastructure;
using Microsoft.Management.Infrastructure.Options;
using RemoteHub.Core;

namespace RemoteHub.Sessions;

/// <summary>
/// Status-bar data for Windows hosts (RDP tabs), tiered by what the account is allowed to see:
///  1) WMI/CIM over WinRM or DCOM (admin / Remote Management Users): OS, uptime, CPU, RAM, disks, users;
///  2) without rights: ping, DNS, RDP TLS certificate name, host/domain/OS build from the NTLM challenge.
/// Nothing is installed on the server.
/// </summary>
public sealed class WinMonitor : IDisposable
{
    readonly SessionInfo _s; readonly StatusInfo _st; readonly Action _changed;
    readonly System.Threading.Timer _timer;
    CimSession _cim; string _cimNs = @"root\cimv2";
    bool _busy, _disposed, _probed;
    DateTime _nextCimTry = DateTime.MinValue;
    string _wmiNote = "";
    public volatile bool Active = true;

    public WinMonitor(SessionInfo s, StatusInfo st, Action changed)
    {
        _s = s; _st = st; _changed = changed;
        _timer = new System.Threading.Timer(_ => Tick(), null, 300, 6000);
    }

    void Tick()
    {
        if (_busy || _disposed) return;
        if (!Active && _probed) return;
        _busy = true;
        try
        {
            if (!_probed) { _probed = true; NetworkProbe(); _changed(); }
            Ping();
            if (_cim == null && DateTime.Now >= _nextCimTry) ConnectCim();
            if (_cim != null) QueryCim();
            _changed();
        }
        catch { }
        finally { _busy = false; }
    }

    // ------------------------------------------------------------------ tier 2: no credentials

    void Ping()
    {
        try
        {
            using var p = new Ping();
            var r = p.Send(_s.Host, 1500);
            var ping = r.Status == IPStatus.Success ? L.F("ping {0} мс", r.RoundtripTime) : "ping —";
            _st.Extra = string.IsNullOrEmpty(_wmiNote) ? ping : $"{ping} · {_wmiNote}";
        }
        catch { }
    }

    void NetworkProbe()
    {
        _st.Ip = TerminalView.ResolveIp(_s.Host);
        try
        {
            var info = RdpProbe.Run(_s.Host, _s.Port > 0 ? _s.Port : 3389);
            if (info == null) return;
            var name = info.DnsComputer ?? info.CertSubject ?? info.NbComputer;
            if (!string.IsNullOrEmpty(name)) _st.Host = name;
            var dom = info.DnsDomain ?? info.NbDomain;
            if (info.Build > 0)
                _st.Os = $"Windows {info.Major}.{info.Minor}.{info.Build} {GuessEdition(info.Build)}".Trim() + (string.IsNullOrEmpty(dom) ? "" : L.F(" · домен {0}", dom));
            else if (!string.IsNullOrEmpty(dom)) _st.Os = L.T("домен ") + dom;
            if (info.CertExpires != default && info.CertExpires < DateTime.Now.AddDays(14))
                _wmiNote = L.F("сертификат RDP истекает {0:dd.MM.yyyy}", info.CertExpires);
        }
        catch { }
    }

    static string GuessEdition(int build) => build switch
    {
        >= 26100 => "(Win 11 24H2 / Server 2025)",
        22631 => "(Win 11 23H2)",
        22621 => "(Win 11 22H2)",
        22000 => "(Win 11 21H2)",
        20348 => "(Server 2022)",
        19045 => "(Win 10 22H2)",
        19044 => "(Win 10 21H2)",
        17763 => "(Win 10 1809 / Server 2019)",
        14393 => "(Win 10 1607 / Server 2016)",
        9600 => "(Server 2012 R2 / 8.1)",
        9200 => "(Server 2012 / 8)",
        7601 => "(Server 2008 R2 / 7)",
        _ => ""
    };

    // ------------------------------------------------------------------ tier 1: WMI / CIM

    void ConnectCim()
    {
        var pwd = _s.EffectivePassword();
        var attempts = new List<(string name, Func<CimSessionOptions> opts)>();
        if (!string.IsNullOrEmpty(_s.Username) && !string.IsNullOrEmpty(pwd))
        {
            attempts.Add(("WinRM", () => WithCred(new WSManSessionOptions(), pwd)));
            attempts.Add(("DCOM", () => WithCred(new DComSessionOptions(), pwd)));
        }
        // current Windows account (domain environments)
        attempts.Add(("WinRM", () => new WSManSessionOptions()));
        attempts.Add(("DCOM", () => new DComSessionOptions()));

        string lastErr = null; bool denied = false;
        foreach (var (name, make) in attempts)
        {
            CimSession cs = null;
            try
            {
                var o = make();
                o.Timeout = TimeSpan.FromSeconds(8);
                cs = CimSession.Create(_s.Host, o);
                var probe = cs.QueryInstances(_cimNs, "WQL", "SELECT Caption FROM Win32_OperatingSystem").FirstOrDefault();
                if (probe == null) throw new Exception(L.T("пустой ответ"));
                _cim = cs;
                _wmiNote = "WMI: " + name;
                return;
            }
            catch (CimException ex)
            {
                cs?.Dispose();
                lastErr = ex.Message;
                if (ex.NativeErrorCode == NativeErrorCode.AccessDenied || ex.Message.Contains("ccess", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("оступ")) denied = true;
            }
            catch (Exception ex) { cs?.Dispose(); lastErr = ex.Message; }
        }
        _wmiNote = denied ? L.T("WMI: нет прав (нужен администратор или «Пользователи удалённого управления»)") : L.T("WMI недоступен");
        // retry later: rights or firewall may change, but don't hammer the server
        _nextCimTry = DateTime.Now.AddMinutes(denied ? 10 : 3);
        _ = lastErr;
    }

    CimSessionOptions WithCred(CimSessionOptions o, string pwd)
    {
        var sec = new SecureString();
        foreach (var c in pwd) sec.AppendChar(c);
        sec.MakeReadOnly();
        var user = _s.Username; var dom = _s.Domain ?? "";
        int bs = user.IndexOf('\\');
        if (bs > 0) { dom = user[..bs]; user = user[(bs + 1)..]; }
        if (dom.Length == 0) dom = ".";
        var cred = new CimCredential(PasswordAuthenticationMechanism.Default, dom, user, sec);
        if (o is WSManSessionOptions w) w.AddDestinationCredentials(cred);
        else if (o is DComSessionOptions d) d.AddDestinationCredentials(cred);
        return o;
    }

    static object P(CimInstance i, string name) { try { return i?.CimInstanceProperties[name]?.Value; } catch { return null; } }

    IEnumerable<CimInstance> Q(string wql)
    {
        try { return _cim.QueryInstances(_cimNs, "WQL", wql).ToList(); }
        catch (CimException ex) when (ex.NativeErrorCode is NativeErrorCode.Failed or NativeErrorCode.NotFound or NativeErrorCode.InvalidClass or NativeErrorCode.AccessDenied) { return Array.Empty<CimInstance>(); }
    }

    void QueryCim()
    {
        try
        {
            var os = Q("SELECT Caption, Version, BuildNumber, LastBootUpTime, TotalVisibleMemorySize, FreePhysicalMemory, CSName, SystemDrive FROM Win32_OperatingSystem").FirstOrDefault();
            if (os != null)
            {
                _st.Host = P(os, "CSName") as string ?? _st.Host;
                var cap = (P(os, "Caption") as string ?? "").Replace("Microsoft ", "");
                _st.Os = $"{cap} ({P(os, "BuildNumber")})";
                if (P(os, "LastBootUpTime") is DateTime boot)
                {
                    var up = DateTime.Now - boot;
                    _st.Uptime = up.TotalDays >= 1 ? L.F("up {0}д {1}ч", (int)up.TotalDays, up.Hours) : L.F("up {0}ч {1}м", up.Hours, up.Minutes);
                }
                if (P(os, "TotalVisibleMemorySize") is ulong tot && P(os, "FreePhysicalMemory") is ulong free && tot > 0)
                    _st.Mem = $"RAM {SshMonitor.Fmt((long)(tot - free) * 1024)}/{SshMonitor.Fmt((long)tot * 1024)} ({100 * (tot - free) / tot}%)";
                var sysDrive = P(os, "SystemDrive") as string ?? "C:";
                var disk = Q($"SELECT DeviceID, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3").ToList();
                var sd = disk.FirstOrDefault(d => string.Equals(P(d, "DeviceID") as string, sysDrive, StringComparison.OrdinalIgnoreCase)) ?? disk.FirstOrDefault();
                if (sd != null && P(sd, "Size") is ulong size && P(sd, "FreeSpace") is ulong fs && size > 0)
                    _st.Disk = L.F("{0} {1}% из {2}", P(sd, "DeviceID"), 100 - 100 * fs / size, SshMonitor.Fmt((long)size)) + (disk.Count > 1 ? $" (+{disk.Count - 1})" : "");
            }
            var cpu = Q("SELECT PercentProcessorTime FROM Win32_PerfFormattedData_PerfOS_Processor WHERE Name='_Total'").FirstOrDefault();
            object pct = P(cpu, "PercentProcessorTime");
            if (pct == null)
            {
                var procs = Q("SELECT LoadPercentage FROM Win32_Processor").ToList();
                if (procs.Count > 0) pct = (ulong)procs.Average(p => Convert.ToDouble(P(p, "LoadPercentage") ?? 0));
            }
            var cs = Q("SELECT NumberOfLogicalProcessors FROM Win32_ComputerSystem").FirstOrDefault();
            var n = P(cs, "NumberOfLogicalProcessors");
            if (pct != null) _st.Cpu = $"CPU {Convert.ToDouble(pct):0}%" + (n != null ? $" ×{n}" : "");
            var users = Q("SELECT Handle FROM Win32_Process WHERE Name='explorer.exe'").Count();
            _st.Load = L.F("польз. {0}", users);
        }
        catch (CimException)
        {
            _cim?.Dispose(); _cim = null;
            _nextCimTry = DateTime.Now.AddMinutes(1);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        try { _cim?.Dispose(); } catch { }
    }
}

/// <summary>Anonymous RDP handshake: TLS certificate + NTLM CHALLENGE (host, domain, OS build). No login is performed.</summary>
public static class RdpProbe
{
    public sealed class Info
    {
        public string CertSubject, NbComputer, NbDomain, DnsComputer, DnsDomain;
        public DateTime CertExpires;
        public int Major, Minor, Build;
    }

    /// <summary>The server's TLS certificate as seen before logging in (for <see cref="RdpTrust"/>).</summary>
    public sealed class CertResult
    {
        public X509Certificate2 Cert;
        public SslPolicyErrors Errors;
        /// <summary>The server answered but offers no TLS (old "standard RDP security"): it can't be authenticated.</summary>
        public bool NoTls;
    }

    /// <summary>X.224 request for TLS | CredSSP and the TLS handshake. Null result = server unreachable or not RDP.</summary>
    static SslStream Open(string host, int port, TcpClient tcp, out int proto, out bool noTls, out X509Certificate2 cert, out SslPolicyErrors errors)
    {
        proto = 0; noTls = false; cert = null; errors = SslPolicyErrors.None;
        if (!tcp.ConnectAsync(host, port).Wait(4000) || !tcp.Connected) return null;
        var ns = tcp.GetStream();
        ns.ReadTimeout = 5000; ns.WriteTimeout = 5000;
        // X.224 Connection Request + RDP_NEG_REQ (TLS | CredSSP)
        byte[] cr = { 0x03, 0x00, 0x00, 0x13, 0x0e, 0xe0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x08, 0x00, 0x03, 0x00, 0x00, 0x00 };
        ns.Write(cr);
        // TPKT header gives the length: an old server answers without the 8-byte negotiation part
        var hdr = ReadExact(ns, 4);
        if (hdr == null || hdr[0] != 3) return null;
        int total = (hdr[2] << 8) | hdr[3];
        if (total < 11 || total > 512) return null;
        var rest = ReadExact(ns, total - 4);
        if (rest == null) return null;
        if (total < 19) { noTls = true; return null; }      // no RDP_NEG_RSP: standard RDP security only
        if (rest[7] != 0x02) return null;                   // RDP_NEG_FAILURE
        proto = rest[11];
        if ((proto & 3) == 0) { noTls = true; return null; }
        X509Certificate2 c2 = null; var e2 = SslPolicyErrors.None;
        var ssl = new SslStream(ns, false, (_, c, _, e) => { if (c != null) c2 = new X509Certificate2(c); e2 = e; return true; });
        ssl.AuthenticateAsClient(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        });
        cert = c2; errors = e2;
        return ssl;
    }

    static byte[] ReadExact(Stream s, int n)
    {
        var b = new byte[n]; int got = 0;
        while (got < n) { int r = s.Read(b, got, n - got); if (r <= 0) return null; got += r; }
        return b;
    }

    /// <summary>Only the certificate (no NTLM exchange). Null = the server could not be reached.</summary>
    public static CertResult Certificate(string host, int port)
    {
        try
        {
            using var tcp = new TcpClient();
            using var ssl = Open(host, port, tcp, out _, out var noTls, out var cert, out var errors);
            if (noTls) return new CertResult { NoTls = true };
            return cert == null ? null : new CertResult { Cert = cert, Errors = errors };
        }
        catch { return null; }
    }

    public static Info Run(string host, int port)
    {
        using var tcp = new TcpClient();
        using var ssl = Open(host, port, tcp, out var proto, out _, out var cert, out _);
        if (ssl == null) return null;
        var info = new Info();
        if (cert != null)
        {
            info.CertSubject = cert.GetNameInfo(X509NameType.SimpleName, false);
            info.CertExpires = cert.NotAfter;
        }
        if ((proto & 2) == 0) return info; // no CredSSP → no NTLM info

        byte[] ntlm =
        {
            (byte)'N', (byte)'T', (byte)'L', (byte)'M', (byte)'S', (byte)'S', (byte)'P', 0,
            1, 0, 0, 0, 0xb7, 0x82, 0x08, 0xe2,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0x0a, 0x00, 0x63, 0x45, 0, 0, 0, 0x0f
        };
        byte[] Tlv(byte tag, byte[] body) { var r = new byte[body.Length + 2]; r[0] = tag; r[1] = (byte)body.Length; body.CopyTo(r, 2); return r; }
        var tok = Tlv(0xA0, Tlv(0x04, ntlm));
        var nego = Tlv(0x30, Tlv(0x30, tok));
        var body2 = new List<byte> { 0xA0, 0x03, 0x02, 0x01, 0x06 };
        body2.AddRange(Tlv(0xA1, nego));
        ssl.Write(Tlv(0x30, body2.ToArray()));
        ssl.Flush();

        var buf = new byte[4096]; int len = 0;
        try
        {
            while (len < buf.Length)
            {
                int n = ssl.Read(buf, len, buf.Length - len);
                if (n <= 0) break;
                len += n;
                if (FindNtlm(buf, len) >= 0 && len > 64) break;
            }
        }
        catch (IOException) { }
        int o = FindNtlm(buf, len);
        if (o < 0 || o + 56 > len || BitConverter.ToInt32(buf, o + 8) != 2) return info;
        int flags = BitConverter.ToInt32(buf, o + 20);
        if ((flags & 0x02000000) != 0) // NEGOTIATE_VERSION
        {
            info.Major = buf[o + 48]; info.Minor = buf[o + 49]; info.Build = BitConverter.ToUInt16(buf, o + 50);
        }
        int tiLen = BitConverter.ToUInt16(buf, o + 40), tiOff = BitConverter.ToInt32(buf, o + 44);
        int p = o + tiOff, end = Math.Min(len, p + tiLen);
        while (p + 4 <= end)
        {
            int id = BitConverter.ToUInt16(buf, p), l = BitConverter.ToUInt16(buf, p + 2);
            if (id == 0 || p + 4 + l > end) break;
            var v = Encoding.Unicode.GetString(buf, p + 4, l);
            switch (id)
            {
                case 1: info.NbComputer = v; break;
                case 2: info.NbDomain = v; break;
                case 3: info.DnsComputer = v; break;
                case 4: info.DnsDomain = v; break;
            }
            p += 4 + l;
        }
        return info;
    }

    static int FindNtlm(byte[] b, int len)
    {
        for (int i = 0; i + 8 <= len; i++)
            if (b[i] == 'N' && b[i + 1] == 'T' && b[i + 2] == 'L' && b[i + 3] == 'M' && b[i + 4] == 'S' && b[i + 5] == 'S' && b[i + 6] == 'P' && b[i + 7] == 0) return i;
        return -1;
    }
}
