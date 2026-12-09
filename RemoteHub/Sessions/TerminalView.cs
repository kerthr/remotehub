using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

public class TerminalView : SessionView
{
    static Task<CoreWebView2Environment> _env;
    static Task<CoreWebView2Environment> Env => _env ??= CreateEnv();

    static async Task<CoreWebView2Environment> CreateEnv()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RemoteHub", "WebView2");
        var first = Store.Portable ? Path.Combine(Store.Dir, "WebView2") : local;
        try { return await CoreWebView2Environment.CreateAsync(null, first); }
        catch when (first != local)
        {
            // Some folders (restricted ACLs, network shares) can't host the browser profile.
            return await CoreWebView2Environment.CreateAsync(null, local);
        }
    }

    readonly WebView2 _web;
    readonly TaskCompletionSource _ready = new();
    ITerminalBackend _backend;
    SshMonitor _sshMon;
    LocalMonitor _localMon;
    Decoder _decoder;
    Encoding _enc;
    readonly StringBuilder _pending = new();
    bool _flushScheduled, _webInit;
    int _cols = 120, _rows = 30;
    StreamWriter _log;
    int _generation;

    /// <summary>Raised with what the user typed (for broadcast input).</summary>
    public event Action<TerminalView, string> UserInput;

    public TerminalView(SessionInfo info) : base(info)
    {
        BackColor = Color.Black;
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
        Controls.Add(_web);
        try { _enc = info.Encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ? new UTF8Encoding(false) : Encoding.GetEncoding(info.Encoding); }
        catch { _enc = new UTF8Encoding(false); }
        Status.Encoding = _enc.WebName.ToUpperInvariant();
        if (info.Protocol == Protocol.Local) Title = string.IsNullOrEmpty(info.Name) ? ShellTitle(info.LocalShell) : info.Name;
    }

    static string ShellTitle(string cmd)
    {
        var exe = Path.GetFileNameWithoutExtension((cmd ?? "").Split(' ')[0]).ToLowerInvariant();
        return exe switch { "powershell" => "PowerShell", "pwsh" => "PowerShell 7", "cmd" => "CMD", "wsl" => "WSL", "bash" => "Bash", _ => exe };
    }

    public override bool IsTerminal => true;

    async Task InitWebAsync()
    {
        if (_webInit) { await _ready.Task; return; }
        _webInit = true;
        try
        {
            var env = await Env;
            await _web.EnsureCoreWebView2Async(env);
            var cw = _web.CoreWebView2;
            cw.Settings.AreDefaultContextMenusEnabled = false;
            cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
            cw.Settings.IsStatusBarEnabled = false;
            cw.Settings.IsZoomControlEnabled = false;
            cw.Settings.AreDevToolsEnabled = true;
            cw.SetVirtualHostNameToFolderMapping("rhterm.local", Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.Allow);
            cw.WebMessageReceived += OnWebMessage;
            cw.NewWindowRequested += (_, e) => { e.Handled = true; OpenUrl(e.Uri); };
            cw.Navigate("https://rhterm.local/terminal.html");
        }
        catch (Exception ex)
        {
            _ready.TrySetException(new Exception("WebView2 недоступен: " + ex.Message + "\nУстановите Microsoft Edge WebView2 Runtime."));
        }
        await _ready.Task;
    }

    static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    void Post(object msg)
    {
        try { _web.CoreWebView2?.PostWebMessageAsString(JsonSerializer.Serialize(msg)); } catch { }
    }

    void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(e.TryGetWebMessageAsString()).RootElement; } catch { return; }
        var t = m.GetProperty("t").GetString();
        if (t != "i") Trace("[web] " + e.TryGetWebMessageAsString());
        switch (t)
        {
            case "ready":
                var s = Store.Settings;
                Post(new
                {
                    t = "init",
                    o = new
                    {
                        fontFamily = string.IsNullOrEmpty(Info.FontFamily) ? s.FontFamily : Info.FontFamily,
                        fontSize = Info.FontSize > 0 ? Info.FontSize : s.FontSize,
                        scrollback = Info.Scrollback,
                        scheme = string.IsNullOrEmpty(Info.ColorScheme) ? s.ColorScheme : Info.ColorScheme,
                        cursorStyle = Info.CursorStyle,
                        copyOnSelect = Info.CopyOnSelect,
                        rightClickPaste = Info.RightClickPaste,
                        windowsPty = Info.Protocol == Protocol.Local
                    }
                });
                break;
            case "r":
                _cols = m.GetProperty("c").GetInt32(); _rows = m.GetProperty("r").GetInt32();
                Status.Size = $"{_cols}x{_rows}";
                NotifyStatus();
                _ready.TrySetResult();
                try { _backend?.Resize(_cols, _rows); } catch { }
                break;
            case "i":
                OnInput(m.GetProperty("d").GetString(), true);
                break;
            case "b":
                var bin = Convert.FromBase64String(m.GetProperty("d").GetString());
                if (State == ConnState.Connected) _backend?.Write(bin);
                break;
            case "copy":
                var txt = m.GetProperty("d").GetString();
                if (!string.IsNullOrEmpty(txt)) try { Clipboard.SetText(txt); } catch { }
                break;
            case "paste":
                Paste();
                break;
            case "focus":
                NotifyActivated();
                break;
            case "ctx":
                ShowContextMenu(m.GetProperty("sel").GetBoolean());
                break;
            case "key":
                RaiseShortcut(m.GetProperty("d").GetString());
                break;
            case "link":
                OpenUrl(m.GetProperty("d").GetString());
                break;
            case "title":
                Status.Extra = m.GetProperty("d").GetString();
                NotifyStatus();
                break;
        }
    }

    void OnInput(string d, bool fromUser)
    {
        if (State == ConnState.Disconnected)
        {
            if (d == "\r") Reconnect();
            return;
        }
        if (State != ConnState.Connected) return;
        _backend?.Write(_enc.GetBytes(d));
        if (fromUser) UserInput?.Invoke(this, d);
    }

    /// <summary>Input mirrored from another terminal (broadcast mode).</summary>
    public void InjectInput(string d) => OnInput(d, false);

    public override void SendText(string text)
    {
        if (State == ConnState.Connected) _backend?.Write(_enc.GetBytes(text));
    }

    // ------------------------------------------------------------ output path

    void OnData(byte[] buf, int n, int gen)
    {
        if (gen != _generation) return;
        var chars = new char[_enc.GetMaxCharCount(n)];
        int cc;
        lock (_pending)
        {
            cc = _decoder.GetChars(buf, 0, n, chars, 0);
            _pending.Append(chars, 0, cc);
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        UI(Flush);
    }

    void Flush()
    {
        string text;
        lock (_pending)
        {
            text = _pending.ToString();
            _pending.Clear();
            _flushScheduled = false;
        }
        if (text.Length == 0) return;
        Post(new { t = "w", d = text });
        Trace("[out] " + text.Replace("", "^["));
        if (_log != null)
        {
            try { _log.Write(StripAnsi(text)); } catch { }
        }
    }

    static readonly Regex AnsiRx = new(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)|\x1B[@-Z\\-_]|\r", RegexOptions.Compiled);
    static string StripAnsi(string s) => AnsiRx.Replace(s, "");

    static readonly bool Debug = Environment.GetEnvironmentVariable("RH_DEBUG") == "1";
    static void Trace(string s) { if (Debug) try { File.AppendAllText(Path.Combine(Store.Dir, "debug.log"), $"{DateTime.Now:HH:mm:ss.fff} {s}" + Environment.NewLine); } catch { } }

    void WriteLine(string text, string color = "90")
    {
        Trace("[line] " + text);
        Post(new { t = "w", d = $"\r\n\x1b[{color}m{text}\x1b[0m\r\n" });
    }

    // ------------------------------------------------------------ connect

    public override async void Connect()
    {
        if (State is ConnState.Connecting or ConnState.Connected) return;
        SetState(ConnState.Connecting);
        int gen = ++_generation;
        try
        {
            await InitWebAsync();
        }
        catch (Exception ex)
        {
            SetState(ConnState.Disconnected);
            MessageBox.Show(ex.Message, "RemoteHub", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var s = Info;
        if (s.Protocol == Protocol.SSH)
        {
            if (string.IsNullOrWhiteSpace(s.Username))
            {
                var u = Dialogs.Input("Подключение " + s.Host, "Имя пользователя:", false, Environment.UserName.ToLowerInvariant());
                if (u == null) { WriteLine("Отменено. Нажмите Enter для повторной попытки."); SetState(ConnState.Disconnected); return; }
                s.Username = u.Trim();
            }
            if (!s.UseKey && string.IsNullOrEmpty(s.EffectivePassword()))
            {
                var pr = Dialogs.Password($"Пароль для {s.Username}@{s.Host}", !s.IsTransient);
                if (pr == null) { WriteLine("Отменено. Нажмите Enter для повторной попытки."); SetState(ConnState.Disconnected); return; }
                s.RuntimePassword = pr.Value.password;
                if (pr.Value.save) { s.Password = pr.Value.password; Program.MainWin?.SaveSessionChanges(s); }
            }
        }

        _decoder = _enc.GetDecoder();
        ITerminalBackend be = s.Protocol switch
        {
            Protocol.SSH => new SshBackend(s),
            Protocol.Telnet => new TelnetBackend(s.Host, s.Port),
            Protocol.Serial => new SerialBackend(s),
            _ => new ConPtyBackend(string.IsNullOrWhiteSpace(s.LocalShell) ? "powershell.exe" : s.LocalShell, s.StartDirectory)
        };
        be.Data += (b, n) => OnData(b, n, gen);
        be.Closed += reason => UI(() => OnClosed(reason, gen));
        if (be is SshBackend sb) sb.Info += msg => UI(() => WriteLine(msg, "36"));
        _backend = be;

        string target = s.Protocol switch
        {
            Protocol.Local => s.LocalShell,
            Protocol.Serial => $"{s.SerialPort} {s.BaudRate} {s.DataBits}{s.Parity[0]}{(s.StopBits == "One" ? 1 : 2)}",
            _ => $"{s.Host}:{s.Port}"
        };
        if (s.Protocol != Protocol.Local) WriteLine($"Подключение к {target}…");

        int cols = _cols, rows = _rows;
        try
        {
            await Task.Run(() => be.Start(cols, rows));
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            if (ex is Renci.SshNet.Common.SshAuthenticationException) s.RuntimePassword = null;
            WriteLine("Ошибка: " + SshAuth.FriendlyError(ex), "31");
            WriteLine("Нажмите Enter для переподключения.");
            try { be.Dispose(); } catch { }
            _backend = null;
            SetState(ConnState.Disconnected);
            return;
        }
        if (gen != _generation) { be.Dispose(); return; }
        SetState(ConnState.Connected);
        s.LastConnected = DateTime.Now;
        if (s.Protocol != Protocol.Local) WriteLine("Соединение установлено.", "32");
        be.Resize(_cols, _rows);

        if (be is SshBackend ssh)
        {
            Status.Ip = ResolveIp(s.Host);
            Status.Extra = "";
            if (s.SysMonitor) _sshMon = new SshMonitor(ssh.Client, Status, NotifyStatus);
        }
        else if (s.Protocol == Protocol.Local)
        {
            _localMon = new LocalMonitor(Status, NotifyStatus);
        }
        else if (s.Protocol == Protocol.Telnet)
        {
            Status.Ip = ResolveIp(s.Host);
        }
        NotifyStatus();
        Post(new { t = "focus" });
    }

    public static string ResolveIp(string host)
    {
        try
        {
            if (System.Net.IPAddress.TryParse(host, out var ip)) return ip.ToString();
            var a = System.Net.Dns.GetHostAddresses(host);
            return (a.FirstOrDefault(x => x.AddressFamily == AddressFamily.InterNetwork) ?? a.FirstOrDefault())?.ToString() ?? "";
        }
        catch { return ""; }
    }

    void OnClosed(string reason, int gen)
    {
        if (gen != _generation) return;
        StopMonitors();
        try { _backend?.Dispose(); } catch { }
        _backend = null;
        Flush();
        if (Info.Protocol == Protocol.Local)
            WriteLine($"[{reason}] Нажмите Enter, чтобы запустить заново.");
        else
            WriteLine($"Отключено: {reason}. Нажмите Enter для переподключения.", "33");
        SetState(ConnState.Disconnected);
    }

    void StopMonitors()
    {
        _sshMon?.Dispose(); _sshMon = null;
        _localMon?.Dispose(); _localMon = null;
    }

    public override void Disconnect()
    {
        _generation++;
        StopMonitors();
        var b = _backend; _backend = null;
        if (b != null) Task.Run(() => { try { b.Dispose(); } catch { } });
        if (State is ConnState.Connected or ConnState.Connecting && !IsDisposed)
        {
            WriteLine("Отключено пользователем. Нажмите Enter для переподключения.", "33");
            SetState(ConnState.Disconnected);
        }
    }

    // ------------------------------------------------------------ actions

    public override void FocusSession()
    {
        try { _web.Focus(); } catch { }
        Post(new { t = "focus" });
    }

    public override void OnShown() => Post(new { t = "fit" });
    public override void Copy() => Post(new { t = "copySel" });
    public override void Paste()
    {
        string text = null;
        try { text = Clipboard.GetText(); } catch { }
        if (string.IsNullOrEmpty(text)) return;
        if (text.Contains('\n') && text.TrimEnd('\r', '\n').Contains('\n') && Info.Protocol != Protocol.Local)
        {
            var lines = text.TrimEnd('\r', '\n').Split('\n').Length;
            if (lines > 5 && MessageBox.Show($"Вставить {lines} строк?", "Вставка", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        }
        Post(new { t = "paste", d = text });
    }
    public override void SelectAll() => Post(new { t = "selectAll" });
    public override void Find() => Post(new { t = "find" });
    public override void ClearScreen() => Post(new { t = "clear" });
    public override void ChangeFontSize(int delta) => Post(new { t = "fontDelta", d = delta });

    public override bool IsLogging => _log != null;
    public override void ToggleLog(string file)
    {
        if (_log != null) { _log.Dispose(); _log = null; WriteLine("Запись в лог остановлена."); return; }
        try
        {
            _log = new StreamWriter(file, true, new UTF8Encoding(false)) { AutoFlush = true };
            _log.WriteLine($"==== {Info.Name} {Info.Url()} {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====");
            WriteLine("Запись в лог: " + file);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Лог"); }
    }

    void ShowContextMenu(bool hasSel)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("Копировать\tCtrl+Shift+C", Icons.Tool(Icons.Copy), (_, _) => Copy()).Enabled = hasSel;
        m.Items.Add("Вставить\tCtrl+Shift+V", Icons.Tool(Icons.Paste), (_, _) => Paste());
        m.Items.Add("Выделить всё", null, (_, _) => SelectAll());
        m.Items.Add("Найти…\tCtrl+Shift+F", Icons.Tool(Icons.Search), (_, _) => Find());
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Очистить экран", Icons.Tool(Icons.Clear), (_, _) => ClearScreen());
        m.Items.Add("Шрифт крупнее\tCtrl+=", null, (_, _) => ChangeFontSize(1));
        m.Items.Add("Шрифт мельче\tCtrl+-", null, (_, _) => ChangeFontSize(-1));
        m.Items.Add(new ToolStripSeparator());
        if (CanOpenSftp) m.Items.Add("Открыть SFTP", Icons.ForProtocol(Protocol.SFTP), (_, _) => Program.MainWin?.OpenSftpFor(this));
        m.Items.Add(State == ConnState.Connected ? "Отключить" : "Переподключить", Icons.Tool(State == ConnState.Connected ? Icons.Stop : Icons.Refresh),
            (_, _) => { if (State == ConnState.Connected) Disconnect(); else Reconnect(); });
        m.Items.Add(IsLogging ? "Остановить запись лога" : "Записывать лог…", Icons.Tool(Icons.Record), (_, _) => Program.MainWin?.ToggleLogFor(this));
        Theme.ApplyMenu(m);
        m.Closed += (_, _) => BeginInvoke(() => { m.Dispose(); FocusSession(); });
        m.Show(Cursor.Position);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _generation++;
            StopMonitors();
            try { _backend?.Dispose(); } catch { }
            _backend = null;
            _log?.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>Local machine stats for local-shell tabs.</summary>
public class LocalMonitor : IDisposable
{
    readonly StatusInfo _st; readonly Action _changed; readonly System.Threading.Timer _t;
    long _pIdle, _pTotal;

    public LocalMonitor(StatusInfo st, Action changed)
    {
        _st = st; _changed = changed;
        _st.Host = Environment.MachineName;
        _st.Os = RuntimeInformation.OSDescription;
        _st.Ip = LocalIp();
        _t = new System.Threading.Timer(_ => Tick(), null, 200, 3000);
    }

    public static string LocalIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var p = ni.GetIPProperties();
                if (p.GatewayAddresses.Count == 0) continue;
                var a = p.UnicastAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork);
                if (a != null) return a.Address.ToString();
            }
        }
        catch { }
        return "";
    }

    void Tick()
    {
        try
        {
            if (GetSystemTimes(out var idle, out var kernel, out var user))
            {
                long i = idle, total = kernel + user;
                if (_pTotal > 0 && total > _pTotal) _st.Cpu = $"CPU {100.0 * (1 - (double)(i - _pIdle) / (total - _pTotal)):0}% ×{Environment.ProcessorCount}";
                _pIdle = i; _pTotal = total;
            }
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms))
                _st.Mem = $"RAM {SshMonitor.Fmt((long)(ms.ullTotalPhys - ms.ullAvailPhys))}/{SshMonitor.Fmt((long)ms.ullTotalPhys)} ({ms.dwMemoryLoad}%)";
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            _st.Disk = $"{d.Name.TrimEnd('\\')} {100 - 100 * d.AvailableFreeSpace / d.TotalSize}% из {SshMonitor.Fmt(d.TotalSize)}";
            var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            _st.Uptime = up.TotalDays >= 1 ? $"up {(int)up.TotalDays}д {up.Hours}ч" : $"up {up.Hours}ч {up.Minutes}м";
            _changed();
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX { public uint dwLength, dwMemoryLoad; public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    public void Dispose() => _t.Dispose();
}
