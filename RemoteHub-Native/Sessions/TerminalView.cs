using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using RemoteHub.Core;
using RemoteHub.Terminal;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

/// <summary>Terminal tab built on the native TerminalControl (no browser engine).</summary>
public class TerminalView : SessionView
{
    readonly TerminalControl _term;
    ITerminalBackend _backend;
    SshMonitor _sshMon;
    LocalMonitor _localMon;
    Decoder _decoder;
    readonly Encoding _enc;
    StreamWriter _log;
    int _generation;
    string _authError;

    /// <summary>Raised with what the user typed (for broadcast input).</summary>
    public event Action<TerminalView, string> UserInput;

    /// <summary>Re-applies the colour scheme (session's own, or the common one) to an open tab.</summary>
    public void ApplyScheme()
    {
        _term.SetScheme(string.IsNullOrEmpty(Info.ColorScheme) ? Store.Settings.ColorScheme : Info.ColorScheme);
        BackColor = _term.BackColor;
    }

    public TerminalView(SessionInfo info) : base(info)
    {
        var st = Store.Settings;
        _term = new TerminalControl(
            string.IsNullOrEmpty(info.FontFamily) ? st.FontFamily : info.FontFamily,
            info.FontSize > 0 ? info.FontSize : st.FontSize,
            string.IsNullOrEmpty(info.ColorScheme) ? st.ColorScheme : info.ColorScheme,
            Math.Clamp(info.Scrollback, 100, 1000000),
            st.Renderer, st.Ligatures)
        {
            Dock = DockStyle.Fill,
            CursorStyle = info.CursorStyle,
            CopyOnSelect = info.CopyOnSelect,
            RightClickPaste = info.RightClickPaste
        };
        Controls.Add(_term);
        BackColor = _term.BackColor;

        try { _enc = info.Encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase) ? new UTF8Encoding(false) : Encoding.GetEncoding(info.Encoding); }
        catch { _enc = new UTF8Encoding(false); }
        Status.Encoding = _enc.WebName.ToUpperInvariant();
        if (info.Protocol == Protocol.Local) Title = string.IsNullOrEmpty(info.Name) ? ShellTitle(info.LocalShell) : info.Name;

        _term.Input += s => UI(() => OnInput(s, true));
        _term.PasteRequested += Paste;
        _term.ContextMenuRequested += ShowContextMenu;
        _term.UserActivated += NotifyActivated;
        _term.LinkClicked += OpenUrl;
        _term.TerminalResized += (c, r) =>
        {
            Status.Size = $"{c}x{r}";
            NotifyStatus();
            try { _backend?.Resize(c, r); } catch { }
        };
        _term.Emu.TitleChanged += t => { Status.Extra = t; NotifyStatus(); };
        _term.Emu.Respond += s => { var b = _backend; if (b != null && State == ConnState.Connected) b.Write(_enc.GetBytes(s)); };
        Status.Size = $"{_term.Cols}x{_term.Rows}";
    }

    static string ShellTitle(string cmd)
    {
        var exe = Path.GetFileNameWithoutExtension((cmd ?? "").Split(' ')[0]).ToLowerInvariant();
        return exe switch { "powershell" => "PowerShell", "pwsh" => "PowerShell 7", "cmd" => "CMD", "wsl" => "WSL", "bash" => "Bash", _ => exe };
    }

    public override bool IsTerminal => true;

    /// <summary>Feeds a built-in sample page (no connection) to check fonts, emoji, ligatures and styles.</summary>
    public void ShowDemo()
    {
        const string E = "\x1b";
        const string NL = "\r\n";
        var sb = new StringBuilder();
        sb.Append($"{E}[1mRemoteHub — проверка отрисовки ({_term.RendererName}){E}[0m{NL}{NL}");
        sb.Append($"Лигатуры:   => -> <= >= != === !== |> <| :: ++ -- /* */ www <!-- -->{NL}");
        sb.Append($"Эмодзи:     😀 👍 👍🏽 ❤️ ✅ 🚀 🇷🇺 🇩🇪 👨‍👩‍👧 🧑‍💻 ☕ ⚡{NL}");
        sb.Append($"CJK:        中文字符 日本語 한국어{NL}");
        sb.Append($"Диакритика: é ñ ü Ё й{NL}");
        sb.Append($"Стили:      {E}[1mжирный{E}[0m {E}[3mкурсив{E}[0m {E}[1;3mжирный курсив{E}[0m {E}[2mтусклый{E}[0m {E}[9mзачёркнутый{E}[0m {E}[7mинверсия{E}[0m{NL}");
        sb.Append($"Подчёрк.:   {E}[4mобычное{E}[0m {E}[4:2mдвойное{E}[0m {E}[4:3mволнистое{E}[0m {E}[4:4mточками{E}[0m {E}[4:5mштрихи{E}[0m {E}[4:3;58:2::255:80:80mкрасная волна{E}[0m {E}[4;58;5;45mцветное{E}[0m{NL}");
        sb.Append($"Ссылка:     {E}]8;;https://github.com{E}\\Ctrl+клик откроет github.com{E}]8;;{E}\\  и обычный адрес https://example.com{NL}");
        sb.Append("Цвета 16:   ");
        for (int i = 0; i < 16; i++) sb.Append($"{E}[48;5;{i}m  ");
        sb.Append($"{E}[0m{NL}Truecolor:  ");
        for (int i = 0; i < 64; i++) { int r = 255 - i * 4, g = i * 4, b = 128; sb.Append($"{E}[48;2;{r};{g};{b}m "); }
        sb.Append($"{E}[0m{NL}{NL}");
        sb.Append($"┌──────┬──────┐ ╔══════╦══════╗ ┏━━━━━━┓ ╭──────╮{NL}");
        sb.Append($"│ один │ два  │ ║ три  ║ четыре ┃ пять ┃ │ шесть│{NL}");
        sb.Append($"└──────┴──────┘ ╚══════╩══════╝ ┗━━━━━━┛ ╰──────╯   ░▒▓█ ▁▂▃▄▅▆▇█{NL}");
        _term.Feed(sb.ToString());
        Title = "Демо отрисовки";
        SetDemoState();
    }

    void SetDemoState() { SetState(ConnState.Disconnected); }

    void OpenUrl(string url, string shown) => LinkPolicy.Open(url, shown, FindForm());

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

    /// <summary>
    /// Types a password from Bitwarden straight into the session (not echoed by us, not logged, not broadcast,
    /// no bracketed-paste markers so it works at sudo/ssh password prompts).
    /// </summary>
    public void TypeVaultPassword(bool pressEnter)
    {
        if (State != ConnState.Connected) { MessageBox.Show(FindForm(), "Сессия не подключена.", "Bitwarden"); return; }
        var it = VaultActions.PickPassword(Info, FindForm());
        if (it == null) return;
        var b = _backend;
        if (b == null) return;
        b.Write(_enc.GetBytes(it.Password + (pressEnter ? "\r" : "")));
        FocusSession();
    }

    public void CopyVaultPassword()
    {
        var it = VaultActions.PickPassword(Info, FindForm());
        if (it == null) return;
        VaultActions.CopySecret(it.Password);
        Status.Extra = $"Пароль «{it.Name}» в буфере обмена (очистится через 30 с)";
        NotifyStatus();
        FocusSession();
    }

    // ------------------------------------------------------------ output path

    readonly char[] _chars = new char[65536];

    void OnData(byte[] buf, int n, int gen)
    {
        if (gen != _generation) return;
        string text;
        lock (_chars)
        {
            var chars = n * 2 <= _chars.Length ? _chars : new char[_enc.GetMaxCharCount(n)];
            int cc = _decoder.GetChars(buf, 0, n, chars, 0);
            if (cc == 0) return;
            text = new string(chars, 0, cc);
        }
        _term.Feed(text);
        var log = _log;
        if (log != null) { try { lock (log) log.Write(StripAnsi(text)); } catch { } }
    }

    static readonly Regex AnsiRx = new(@"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)|\x1B[@-Z\\-_]|\r", RegexOptions.Compiled);
    static string StripAnsi(string s) => AnsiRx.Replace(s, "");

    void WriteLine(string text, string color = "90") => _term.Feed($"\r\n\x1b[{color}m{text}\x1b[0m\r\n");

    // ------------------------------------------------------------ connect

    public override async void Connect()
    {
        if (State is ConnState.Connecting or ConnState.Connected) return;
        SetState(ConnState.Connecting);
        int gen = ++_generation;

        var s = Info;
        if (s.Protocol is Protocol.SSH or Protocol.Telnet && _authError == null && !Vault.Prepare(s))
        {
            WriteLine("Отменено. Нажмите Enter для повторной попытки."); SetState(ConnState.Disconnected); return;
        }
        if (s.Protocol == Protocol.SSH &&
            (_authError != null || string.IsNullOrWhiteSpace(s.Username) ||
             (!s.UseKey && !s.UseAgent && s.RuntimeKeyText == null && string.IsNullOrEmpty(s.EffectivePassword()))))
        {
            var err = _authError; _authError = null;
            if (!AuthDialog.AskAndApply(s, AuthDialog.FieldsFor(s.Protocol), err))
            {
                WriteLine("Отменено. Нажмите Enter для повторной попытки."); SetState(ConnState.Disconnected); return;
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
        if (be is SshBackend sb) sb.Info += msg => WriteLine(msg, "36");
        _backend = be;

        string target = s.Protocol switch
        {
            Protocol.Local => s.LocalShell,
            Protocol.Serial => $"{s.SerialPort} {s.BaudRate} {s.DataBits}{s.Parity[0]}{(s.StopBits == "One" ? 1 : 2)}",
            _ => $"{s.Host}:{s.Port}"
        };
        if (s.Protocol != Protocol.Local) WriteLine($"Подключение к {target}…");

        int cols = _term.Cols, rows = _term.Rows;
        try
        {
            await Task.Run(() => be.Start(cols, rows));
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            WriteLine("Ошибка: " + SshAuth.FriendlyError(ex), "31");
            try { be.Dispose(); } catch { }
            _backend = null;
            SetState(ConnState.Disconnected);
            if (ex is Renci.SshNet.Common.SshAuthenticationException)
            {
                s.RuntimePassword = null;
                _authError = "Сервер отклонил вход: неверное имя пользователя, пароль или ключ.";
                BeginInvoke(Connect);
                return;
            }
            WriteLine("Нажмите Enter для переподключения.");
            return;
        }
        if (gen != _generation) { be.Dispose(); return; }
        SetState(ConnState.Connected);
        s.LastConnected = DateTime.Now;
        if (s.Protocol != Protocol.Local) WriteLine("Соединение установлено.", "32");
        be.Resize(_term.Cols, _term.Rows);

        if (be is SshBackend ssh)
        {
            Status.Ip = ResolveIp(s.Host);
            Status.Extra = "";
            if (s.SysMonitor) _sshMon = new SshMonitor(ssh.Client, Status, NotifyStatus);
        }
        else if (s.Protocol == Protocol.Local) _localMon = new LocalMonitor(Status, NotifyStatus);
        else if (s.Protocol == Protocol.Telnet) Status.Ip = ResolveIp(s.Host);
        NotifyStatus();
        FocusSession();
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
        if (Info.Protocol == Protocol.Local) WriteLine($"[{reason}] Нажмите Enter, чтобы запустить заново.");
        else WriteLine($"Отключено: {reason}. Нажмите Enter для переподключения.", "33");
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

    public override void FocusSession() { try { _term.Focus(); } catch { } }
    public override void Copy() => _term.Copy();

    public override void Paste()
    {
        string text = null;
        try { text = Clipboard.GetText(); } catch { }
        if (string.IsNullOrEmpty(text)) return;
        // Text with a line break runs right away at a shell prompt — a page can hide commands in what you copy.
        // Programs that ask for bracketed paste (vim, mc, modern shells) get it as one block, so no question there.
        if (State == ConnState.Connected && !_term.Emu.BracketedPaste && (text.Contains('\n') || text.Contains('\r')))
        {
            var clean = TerminalControl.SanitizePaste(text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r"));
            var lines = clean.Split('\r');
            int n = clean.TrimEnd('\r').Split('\r').Length;
            var preview = string.Join("\n", lines.Take(8).Select(l => l.Length > 90 ? l[..90] + "…" : l));
            if (lines.Length > 8) preview += $"\n… (ещё {lines.Length - 8})";
            if (!Dialogs.Confirm("Вставка",
                    $"Вставляемый текст содержит перевод строки ({n} стр.) — команды выполнятся сразу.\n\n{preview}\n\nВставить?",
                    "Вставить", "Отмена", defaultNo: false, warning: false)) return;
        }
        if (State == ConnState.Connected) _term.Paste(text);
    }

    public override void SelectAll() => _term.SelectAll();

    /// <summary>All text in the scrollback and on screen (tests, diagnostics).</summary>
    public string ScreenText() => string.Join("\n", Enumerable.Range(0, _term.Emu.TotalLines).Select(i => _term.Emu.LineText(i)));
    public override void Find() => _term.ShowFind();
    public override void ClearScreen() => _term.ClearScreen();
    public override void ChangeFontSize(int delta) => _term.ChangeFontSize(delta);

    public override bool IsLogging => _log != null;
    public override void ToggleLog(string file)
    {
        if (_log != null) { var l = _log; _log = null; l.Dispose(); WriteLine("Запись в лог остановлена."); return; }
        try
        {
            var w = new StreamWriter(file, true, new UTF8Encoding(false)) { AutoFlush = true };
            w.WriteLine($"==== {Info.Name} {Info.Url()} {DateTime.Now:yyyy-MM-dd HH:mm:ss} ====");
            _log = w;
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
        var bw = new ToolStripMenuItem("Пароль из Bitwarden", Icons.Tool(Icons.Lock));
        bw.DropDownItems.Add("Вставить в терминал\tCtrl+Shift+I", null, (_, _) => TypeVaultPassword(false)).Enabled = State == ConnState.Connected;
        bw.DropDownItems.Add("Вставить и нажать Enter\tCtrl+Shift+U", null, (_, _) => TypeVaultPassword(true)).Enabled = State == ConnState.Connected;
        bw.DropDownItems.Add("Копировать в буфер (30 с)\tCtrl+Shift+Y", null, (_, _) => CopyVaultPassword());
        m.Items.Add(bw);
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
        Theme.ShowMenu(m, Cursor.Position);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _generation++;
            StopMonitors();
            try { _backend?.Dispose(); } catch { }
            _backend = null;
            _log?.Dispose(); _log = null;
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

/// <summary>
/// Which terminal links may be opened. A server decides both the text and the target of an OSC 8 link, so only
/// web/mail addresses are opened, never file:, \network shares or protocol handlers (ms-…, search-ms: …),
/// and a link whose text names another site than it really leads to is shown to the user first.
/// </summary>
public static class LinkPolicy
{
    static readonly string[] Allowed = { "http", "https", "ftp", "mailto" };

    public static string Display(Uri u) => u.Scheme == "mailto" ? u.OriginalString
        : $"{u.Scheme}://{u.IdnHost}{(u.IsDefaultPort ? "" : ":" + u.Port)}{u.PathAndQuery}{u.Fragment}";

    /// <summary>Host named by the visible text, or null when the text isn't an address.</summary>
    static string HostOf(string text)
    {
        text = (text ?? "").Trim().Trim('<', '>', '"', '\'', '(', ')', '[', ']');
        if (text.Length == 0 || text.Any(char.IsWhiteSpace)) return null;
        if (!text.Contains("://")) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var u) && u.IdnHost.Contains('.') ? u.IdnHost : null;
    }

    /// <summary>Returns the URI to open, or null; <paramref name="ask"/> is set when the user must confirm.</summary>
    public static Uri Check(string url, string shown, out bool ask, out string reason)
    {
        ask = false; reason = null;
        if (!Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var u) || !Allowed.Contains(u.Scheme.ToLowerInvariant()))
        {
            reason = "Открываются только веб-ссылки (http, https, ftp, mailto).";
            return null;
        }
        if (u.Scheme != "mailto" && string.IsNullOrEmpty(u.Host)) { reason = "Ссылка без адреса сайта."; return null; }
        if (shown != null)
        {
            var sh = HostOf(shown);
            bool same = string.Equals(shown.Trim(), url.Trim(), StringComparison.OrdinalIgnoreCase)
                        || (sh != null && string.Equals(sh, u.IdnHost, StringComparison.OrdinalIgnoreCase));
            ask = !same;
        }
        // look-alike letters in the site name (Cyrillic "а" in "pаypal.com") show up as xn--… in the real address
        if (u.Scheme != "mailto" && u.IdnHost.Contains("xn--")) ask = true;
        return u;
    }

    public static void Open(string url, string shown, IWin32Window owner)
    {
        var u = Check(url, shown, out var ask, out var reason);
        if (u == null)
        {
            MessageBox.Show(owner, $"Ссылка не открыта.\n\n{reason}\n\nАдрес: {Shorten(url)}", "Ссылка", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (ask && !Dialogs.Confirm("Ссылка",
                $"Ссылка ведёт не туда, куда написано.\n\nНа экране:  {Shorten(shown)}\nНа самом деле:  {Shorten(Display(u))}\n\nОткрыть этот адрес?",
                "Открыть", "Отмена", defaultNo: true)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
    }

    static string Shorten(string s) { s ??= ""; return s.Length > 200 ? s[..200] + "…" : s; }
}
