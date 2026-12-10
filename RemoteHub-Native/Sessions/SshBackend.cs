using System.Net;
using System.Text;
using RemoteHub.Core;
using RemoteHub.UI;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace RemoteHub.Sessions;

public static class SshAuth
{
    public static ConnectionInfo Build(SessionInfo s, string viaHost = null, int viaPort = 0)
    {
        var methods = new List<AuthenticationMethod>();
        if (s.UseAgent)
        {
            try
            {
                var keys = SshAgent.KeySources(s.AgentKeyFilter, s.Host, s.Username);
                if (keys.Length > 0) methods.Add(new PrivateKeyAuthenticationMethod(s.Username, keys));
            }
            catch { }
        }
        if (!string.IsNullOrEmpty(s.RuntimeKeyText))
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(s.RuntimeKeyText));
            methods.Add(new PrivateKeyAuthenticationMethod(s.Username, new PrivateKeyFile(ms)));
        }
        if (s.UseKey && !string.IsNullOrWhiteSpace(s.KeyFile))
        {
            var path = Environment.ExpandEnvironmentVariables(s.KeyFile);
            var pass = s.KeyPassphrase;
            PrivateKeyFile key;
            try { key = string.IsNullOrEmpty(pass) ? new PrivateKeyFile(path) : new PrivateKeyFile(path, pass); }
            catch (SshPassPhraseNullOrEmptyException)
            {
                pass = Dialogs.InvokeInput(L.T("Ключ SSH"), L.F("Пароль для ключа {0}:", Path.GetFileName(path)), true);
                if (pass == null) throw new OperationCanceledException(L.T("Отменено"));
                key = new PrivateKeyFile(path, pass);
            }
            methods.Add(new PrivateKeyAuthenticationMethod(s.Username, key));
        }
        var pwd = s.EffectivePassword();
        if (!string.IsNullOrEmpty(pwd)) methods.Add(new PasswordAuthenticationMethod(s.Username, pwd));
        var kbd = new KeyboardInteractiveAuthenticationMethod(s.Username);
        kbd.AuthenticationPrompt += (_, e) =>
        {
            foreach (var p in e.Prompts)
            {
                if (!string.IsNullOrEmpty(pwd) && p.Request.Contains("assword", StringComparison.OrdinalIgnoreCase)) p.Response = pwd;
                else p.Response = Dialogs.InvokeInput(L.T("Аутентификация ") + s.Host, p.Request, !p.IsEchoed) ?? "";
            }
        };
        methods.Add(kbd);
        if (methods.Count == 1) methods.Insert(0, new NoneAuthenticationMethod(s.Username));

        var ci = new ConnectionInfo(viaHost ?? s.Host, viaHost != null ? viaPort : s.Port, s.Username, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(20),
            Encoding = Encoding.UTF8
        };
        return ci;
    }

    public static void AttachHostKeyCheck(BaseClient client, SessionInfo s)
    {
        client.HostKeyReceived += (_, e) =>
        {
            var id = $"{s.Host}:{s.Port}";
            var fp = $"{e.HostKeyName} SHA256:{e.FingerPrintSHA256}";
            var known = Store.Settings.KnownHosts.TryGetValue(id, out var k) ? k : null;
            if (known == fp) { e.CanTrust = true; return; }
#if DEBUG
            if (Environment.GetEnvironmentVariable("RH_AUTOTRUST") == "1") { e.CanTrust = true; return; }
#endif
            string msg = known == null
                ? L.F("Подключение к {0} впервые.\n\nОтпечаток ключа сервера:\n{1}\n\nДоверять этому серверу и сохранить ключ?", id, fp)
                : L.F("ВНИМАНИЕ! Ключ сервера {0} изменился!\n\nБыл:   {1}\nСтал:  {2}\n\nВозможна атака «человек посередине». Всё равно подключиться и заменить ключ?", id, known, fp);
            var r = Dialogs.InvokeAsk(msg, known == null ? MessageBoxIcon.Question : MessageBoxIcon.Warning);
            if (r == DialogResult.Yes)
            {
                e.CanTrust = true;
                Dialogs.InvokeUI(() => { Store.Settings.KnownHosts[id] = fp; Store.SaveSettings(); });
            }
            else if (r == DialogResult.No) e.CanTrust = true; // once
            else e.CanTrust = false;
        };
    }

    public static string FriendlyError(Exception ex) => ex switch
    {
        SshAuthenticationException => L.T("Ошибка аутентификации: ") + ex.Message,
        SshConnectionException => L.T("Ошибка SSH: ") + ex.Message,
        System.Net.Sockets.SocketException se => L.F("Сеть: {0} ({1})", se.Message, se.SocketErrorCode),
        AggregateException ae when ae.InnerException != null => FriendlyError(ae.InnerException),
        _ => ex.Message
    };
}

public class SshBackend : ITerminalBackend
{
    readonly SessionInfo _s;
    public SshClient Client { get; private set; }
    ShellStream _shell;
    readonly List<ForwardedPort> _forwards = new();
    JumpTunnel _jump;
    volatile bool _closed;
    public event Action<byte[], int> Data;
    public event Action<string> Closed;
    public event Action<string> Info;

    public SshBackend(SessionInfo s) { _s = s; }

    public void Start(int cols, int rows)
    {
        _jump = JumpTunnel.Open(_s);
        if (_jump != null) Info?.Invoke(L.F("Через промежуточный сервер: {0}", _jump.Route));
        Client = new SshClient(SshAuth.Build(_s, _jump?.Host, _jump?.Port ?? 0));
        SshAuth.AttachHostKeyCheck(Client, _s);
        if (_s.KeepAliveSec > 0) Client.KeepAliveInterval = TimeSpan.FromSeconds(_s.KeepAliveSec);
        Client.ErrorOccurred += (_, e) => Fail(SshAuth.FriendlyError(e.Exception));
        Client.Connect();

        foreach (var line in _s.Forwards.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            try
            {
                var fp = ParseForward(line.Trim());
                Client.AddForwardedPort(fp);
                fp.Exception += (_, e) => Info?.Invoke(L.F("Туннель {0}: {1}", line, e.Exception.Message));
                fp.Start();
                _forwards.Add(fp);
                Info?.Invoke(L.T("Туннель запущен: ") + line);
            }
            catch (Exception ex) { Info?.Invoke(L.F("Туннель {0}: {1}", line, ex.Message)); }
        }

        _shell = Client.CreateShellStream(string.IsNullOrWhiteSpace(_s.TerminalType) ? "xterm-256color" : _s.TerminalType,
            (uint)cols, (uint)rows, 0, 0, 65536);
        new Thread(ReadLoop) { IsBackground = true, Name = "ssh-read" }.Start();

        if (!string.IsNullOrWhiteSpace(_s.StartupCommand))
        {
            var cmd = _s.StartupCommand.Replace("\r\n", "\r").Replace("\n", "\r");
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(600); Write(Encoding.UTF8.GetBytes(cmd + "\r")); });
        }
    }

    static ForwardedPort ParseForward(string l)
    {
        // Formats: L [bind:]port host:port | R [bind:]port host:port | D [bind:]port
        var p = l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        var type = char.ToUpperInvariant(p[0][0]);
        (string bh, uint bp) Bind(string s)
        {
            int i = s.LastIndexOf(':');
            return i < 0 ? ("127.0.0.1", uint.Parse(s)) : (s[..i], uint.Parse(s[(i + 1)..]));
        }
        var (bhost, bport) = Bind(p[1]);
        switch (type)
        {
            case 'L':
                { var (h, pt) = Bind(p[2]); return new ForwardedPortLocal(bhost, bport, h, pt); }
            case 'R':
                { var (h, pt) = Bind(p[2]); return new ForwardedPortRemote(bhost, bport, h, pt); }
            case 'D':
                return new ForwardedPortDynamic(bhost, bport);
        }
        throw new FormatException(L.T("Ожидается L/R/D"));
    }

    void ReadLoop()
    {
        var buf = new byte[32768];
        try
        {
            while (!_closed)
            {
                int n = _shell.Read(buf, 0, buf.Length);
                if (n > 0) { Data?.Invoke(buf, n); continue; }
                if (!Client.IsConnected || !_shell.CanRead) break;
                Thread.Sleep(15);
            }
        }
        catch (Exception ex) { Fail(SshAuth.FriendlyError(ex)); return; }
        Fail(L.T("Соединение закрыто"));
    }

    void Fail(string reason)
    {
        if (_closed) return;
        _closed = true;
        Closed?.Invoke(reason);
    }

    public void Write(byte[] data)
    {
        try { _shell?.Write(data, 0, data.Length); _shell?.Flush(); }
        catch (Exception ex) { Fail(SshAuth.FriendlyError(ex)); }
    }

    public void Resize(int cols, int rows)
    {
        try { _shell?.ChangeWindowSize((uint)cols, (uint)rows, 0, 0); } catch { }
    }

    public void Dispose()
    {
        _closed = true;
        foreach (var f in _forwards) { try { f.Stop(); } catch { } }
        try { _shell?.Dispose(); } catch { }
        try { Client?.Disconnect(); } catch { }
        try { Client?.Dispose(); } catch { }
        _jump?.Dispose(); _jump = null;
    }
}

/// <summary>Polls a Linux host over an extra exec channel for status-bar info.</summary>
public class SshMonitor : IDisposable
{
    readonly SshClient _c; readonly StatusInfo _st; readonly Action _changed;
    readonly System.Threading.Timer _timer;
    long _prevTotal, _prevIdle; int _fails; bool _busy, _disposed;

    const string Script =
        "echo \"H=$(hostname 2>/dev/null)\"; echo \"K=$(uname -sr 2>/dev/null)\"; " +
        "if [ -r /etc/os-release ]; then . /etc/os-release; echo \"O=$PRETTY_NAME\"; fi; " +
        "echo \"L=$(cut -d' ' -f1-3 /proc/loadavg 2>/dev/null)\"; echo \"C=$(head -1 /proc/stat 2>/dev/null)\"; " +
        "echo \"N=$(nproc 2>/dev/null)\"; " +
        "echo \"M=$(awk '/^MemTotal:|^MemAvailable:/{print $2}' /proc/meminfo 2>/dev/null | tr '\\n' ' ')\"; " +
        "echo \"D=$(df -Pk / 2>/dev/null | awk 'NR==2{print $3\" \"$2}')\"; " +
        "echo \"U=$(cut -d. -f1 /proc/uptime 2>/dev/null)\"; " +
        "echo \"I=$(hostname -I 2>/dev/null | cut -d' ' -f1)\"";

    public SshMonitor(SshClient c, StatusInfo st, Action changed)
    {
        _c = c; _st = st; _changed = changed;
        _timer = new System.Threading.Timer(_ => Tick(), null, 800, 4000);
    }

    void Tick()
    {
        if (_busy || _disposed || !_c.IsConnected) return;
        _busy = true;
        try
        {
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Script));
            using var cmd = _c.CreateCommand($"echo {b64} | base64 -d | sh");
            cmd.CommandTimeout = TimeSpan.FromSeconds(10);
            var outp = cmd.Execute();
            Parse(outp);
            _fails = 0;
            _changed();
        }
        catch { if (++_fails > 3) _timer.Change(Timeout.Infinite, Timeout.Infinite); }
        finally { _busy = false; }
    }

    void Parse(string text)
    {
        var d = new Dictionary<string, string>();
        foreach (var line in text.Split('\n'))
        {
            var i = line.IndexOf('=');
            if (i == 1) d[line[..1]] = line[2..].Trim();
        }
        if (d.TryGetValue("H", out var h) && h.Length > 0) _st.Host = h;
        var os = d.GetValueOrDefault("O");
        var k = d.GetValueOrDefault("K");
        _st.Os = string.IsNullOrEmpty(os) ? k ?? "" : os + (string.IsNullOrEmpty(k) ? "" : $" ({k})");
        if (d.TryGetValue("I", out var ip) && ip.Length > 0) _st.Ip = ip;
        if (d.TryGetValue("L", out var l) && l.Length > 0) _st.Load = "LA " + l;
        if (d.TryGetValue("C", out var c) && c.StartsWith("cpu"))
        {
            var p = c.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(x => long.TryParse(x, out var v) ? v : 0).ToArray();
            if (p.Length >= 4)
            {
                long idle = p[3] + (p.Length > 4 ? p[4] : 0), total = p.Sum();
                if (_prevTotal > 0 && total > _prevTotal)
                    _st.Cpu = $"CPU {100.0 * (1 - (double)(idle - _prevIdle) / (total - _prevTotal)):0}%";
                _prevTotal = total; _prevIdle = idle;
            }
        }
        if (d.TryGetValue("N", out var n) && n.Length > 0 && !_st.Cpu.Contains('×'))
            _st.Cpu = (_st.Cpu.Length > 0 ? _st.Cpu : "CPU") + $" ×{n}";
        if (d.TryGetValue("M", out var m))
        {
            var p = m.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => long.TryParse(x, out var v) ? v : 0).ToArray();
            if (p.Length >= 2 && p[0] > 0)
                _st.Mem = $"RAM {Fmt((p[0] - p[1]) * 1024)}/{Fmt(p[0] * 1024)} ({100 * (p[0] - p[1]) / p[0]}%)";
        }
        if (d.TryGetValue("D", out var dk))
        {
            var p = dk.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => long.TryParse(x, out var v) ? v : 0).ToArray();
            if (p.Length >= 2 && p[1] > 0) _st.Disk = L.F("/ {0}% из {1}", 100 * p[0] / p[1], Fmt(p[1] * 1024));
        }
        if (d.TryGetValue("U", out var u) && long.TryParse(u, out var sec))
        {
            var ts = TimeSpan.FromSeconds(sec);
            _st.Uptime = ts.TotalDays >= 1 ? L.F("up {0}д {1}ч", (int)ts.TotalDays, ts.Hours) : L.F("up {0}ч {1}м", ts.Hours, ts.Minutes);
        }
    }

    public static string Fmt(long bytes)
    {
        string[] u = { L.T("Б"), L.T("КБ"), L.T("МБ"), L.T("ГБ"), L.T("ТБ") };
        double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} {u[i]}" : $"{v:0.#} {u[i]}";
    }

    public void Dispose() { _disposed = true; _timer.Dispose(); }
}
