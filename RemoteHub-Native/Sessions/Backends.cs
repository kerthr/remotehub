using System.ComponentModel;
using System.IO.Ports;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RemoteHub.Core;

namespace RemoteHub.Sessions;

/// <summary>A byte stream that feeds a terminal.</summary>
public interface ITerminalBackend : IDisposable
{
    event Action<byte[], int> Data;
    event Action<string> Closed;
    /// <summary>Opens the connection. Called on a worker thread; throw on failure.</summary>
    void Start(int cols, int rows);
    void Write(byte[] data);
    void Resize(int cols, int rows);
}

// ---------------------------------------------------------------- Telnet

public class TelnetBackend : ITerminalBackend
{
    const byte IAC = 255, DONT = 254, DO = 253, WONT = 252, WILL = 251, SB = 250, SE = 240;
    const byte OPT_ECHO = 1, OPT_SGA = 3, OPT_TTYPE = 24, OPT_NAWS = 31;

    readonly string _host; readonly int _port;
    TcpClient _tcp; NetworkStream _ns;
    int _cols = 80, _rows = 24; bool _naws, _closed;
    public event Action<byte[], int> Data;
    public event Action<string> Closed;

    public TelnetBackend(string host, int port) { _host = host; _port = port; }

    public void Start(int cols, int rows)
    {
        _cols = cols; _rows = rows;
        _tcp = new TcpClient();
        if (!_tcp.ConnectAsync(_host, _port).Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException(L.T("Таймаут подключения"));
        _tcp.NoDelay = true;
        _ns = _tcp.GetStream();
        new Thread(ReadLoop) { IsBackground = true, Name = "telnet" }.Start();
    }

    void ReadLoop()
    {
        var buf = new byte[16384];
        var outBuf = new byte[16384];
        int state = 0; byte cmd = 0; var sb = new List<byte>();
        try
        {
            while (true)
            {
                int n = _ns.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                int o = 0;
                for (int i = 0; i < n; i++)
                {
                    byte b = buf[i];
                    switch (state)
                    {
                        case 0:
                            if (b == IAC) state = 1; else outBuf[o++] = b;
                            break;
                        case 1:
                            if (b == IAC) { outBuf[o++] = IAC; state = 0; }
                            else if (b is DO or DONT or WILL or WONT) { cmd = b; state = 2; }
                            else if (b == SB) { sb.Clear(); state = 3; }
                            else state = 0;
                            break;
                        case 2:
                            Negotiate(cmd, b); state = 0;
                            break;
                        case 3:
                            // a server that never ends a sub-negotiation must not grow memory without limit
                            if (b == IAC) state = 4; else if (sb.Count < 1024) sb.Add(b);
                            break;
                        case 4:
                            if (b == SE) { SubNeg(sb); state = 0; }
                            else { if (sb.Count < 1024) sb.Add(b); state = 3; }
                            break;
                    }
                }
                if (o > 0) Data?.Invoke(outBuf, o);
            }
        }
        catch (Exception ex) { if (!_closed) { _closed = true; Closed?.Invoke(ex.Message); } return; }
        if (!_closed) { _closed = true; Closed?.Invoke(L.T("Соединение закрыто удалённой стороной")); }
    }

    void Send(params byte[] b) { try { lock (this) _ns.Write(b, 0, b.Length); } catch { } }

    void Negotiate(byte cmd, byte opt)
    {
        if (cmd == DO)
        {
            if (opt == OPT_NAWS) { Send(IAC, WILL, OPT_NAWS); _naws = true; SendNaws(); }
            else if (opt == OPT_TTYPE) Send(IAC, WILL, OPT_TTYPE);
            else Send(IAC, WONT, opt);
        }
        else if (cmd == WILL)
        {
            if (opt is OPT_ECHO or OPT_SGA) Send(IAC, DO, opt);
            else Send(IAC, DONT, opt);
        }
    }

    void SubNeg(List<byte> sb)
    {
        if (sb.Count >= 2 && sb[0] == OPT_TTYPE && sb[1] == 1)
        {
            var t = System.Text.Encoding.ASCII.GetBytes("XTERM");
            var msg = new List<byte> { IAC, SB, OPT_TTYPE, 0 }; msg.AddRange(t); msg.Add(IAC); msg.Add(SE);
            Send(msg.ToArray());
        }
    }

    void SendNaws()
    {
        if (!_naws) return;
        var m = new List<byte> { IAC, SB, OPT_NAWS };
        foreach (var v in new[] { (byte)(_cols >> 8), (byte)_cols, (byte)(_rows >> 8), (byte)_rows }) { m.Add(v); if (v == IAC) m.Add(IAC); }
        m.Add(IAC); m.Add(SE);
        Send(m.ToArray());
    }

    public void Write(byte[] data)
    {
        // Escape IAC bytes in user data
        var l = new List<byte>(data.Length);
        foreach (var b in data) { l.Add(b); if (b == IAC) l.Add(IAC); }
        Send(l.ToArray());
    }

    public void Resize(int cols, int rows) { _cols = cols; _rows = rows; SendNaws(); }

    public void Dispose() { _closed = true; try { _tcp?.Close(); } catch { } }
}

// ---------------------------------------------------------------- Serial

public class SerialBackend : ITerminalBackend
{
    readonly SessionInfo _s; SerialPort _port; bool _closed;
    public event Action<byte[], int> Data;
    public event Action<string> Closed;
    public SerialBackend(SessionInfo s) { _s = s; }

    public void Start(int cols, int rows)
    {
        _port = new SerialPort(_s.SerialPort, _s.BaudRate, Enum.Parse<Parity>(_s.Parity), _s.DataBits, Enum.Parse<StopBits>(_s.StopBits));
        _port.Open();
        new Thread(() =>
        {
            var buf = new byte[4096];
            try
            {
                while (!_closed)
                {
                    int n = _port.BaseStream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    Data?.Invoke(buf, n);
                }
            }
            catch (Exception ex) { if (!_closed) { _closed = true; Closed?.Invoke(ex.Message); } return; }
            if (!_closed) { _closed = true; Closed?.Invoke(L.T("Порт закрыт")); }
        }) { IsBackground = true, Name = "serial" }.Start();
    }

    public void Write(byte[] data) { try { _port.BaseStream.Write(data, 0, data.Length); } catch { } }
    public void Resize(int cols, int rows) { }
    public void Dispose() { _closed = true; try { _port?.Close(); } catch { } }
}

// ---------------------------------------------------------------- Local shell via ConPTY

public class ConPtyBackend : ITerminalBackend
{
    readonly string _cmd, _dir;
    IntPtr _hpc = IntPtr.Zero;
    SafeFileHandle _inWrite, _outRead;
    FileStream _writer;
    IntPtr _hProcess, _hThread;
    bool _closed;
    public event Action<byte[], int> Data;
    public event Action<string> Closed;
    public int ProcessId { get; private set; }

    public ConPtyBackend(string cmd, string dir) { _cmd = cmd; _dir = string.IsNullOrWhiteSpace(dir) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : dir; }

    public void Start(int cols, int rows)
    {
        if (!CreatePipe(out var inRead, out _inWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        if (!CreatePipe(out _outRead, out var outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
        int hr = CreatePseudoConsole(new COORD { X = (short)cols, Y = (short)rows }, inRead, outWrite, 0, out _hpc);
        if (hr != 0) throw new Win32Exception(hr, "CreatePseudoConsole");
        inRead.Dispose(); outWrite.Dispose();

        var si = new STARTUPINFOEX();
        si.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        si.lpAttributeList = Marshal.AllocHGlobal(size);
        if (!InitializeProcThreadAttributeList(si.lpAttributeList, 1, 0, ref size)) throw new Win32Exception();
        if (!UpdateProcThreadAttribute(si.lpAttributeList, 0, (IntPtr)0x00020016, _hpc, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();

        var cmdLine = new System.Text.StringBuilder(_cmd);
        if (!CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false, 0x00080000 /*EXTENDED_STARTUPINFO_PRESENT*/ | 0x00000400 /*UNICODE_ENV*/,
                IntPtr.Zero, Directory.Exists(_dir) ? _dir : null, ref si, out var pi))
        {
            var err = new Win32Exception();
            DeleteProcThreadAttributeList(si.lpAttributeList); Marshal.FreeHGlobal(si.lpAttributeList);
            throw new Exception(L.F("Не удалось запустить «{0}»: {1}", _cmd, err.Message));
        }
        DeleteProcThreadAttributeList(si.lpAttributeList); Marshal.FreeHGlobal(si.lpAttributeList);
        _hProcess = pi.hProcess; _hThread = pi.hThread; ProcessId = pi.dwProcessId;

        _writer = new FileStream(_inWrite, FileAccess.Write, 1, false);
        var reader = new FileStream(_outRead, FileAccess.Read, 1, false);
        new Thread(() =>
        {
            var buf = new byte[16384];
            try
            {
                while (true)
                {
                    int n = reader.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    Data?.Invoke(buf, n);
                }
            }
            catch { }
        }) { IsBackground = true, Name = "conpty-read" }.Start();

        new Thread(() =>
        {
            WaitForSingleObject(_hProcess, -1);
            GetExitCodeProcess(_hProcess, out var code);
            Thread.Sleep(150);
            if (!_closed) { _closed = true; ClosePc(); Closed?.Invoke(L.F("Процесс завершён (код {0})", code)); }
        }) { IsBackground = true, Name = "conpty-wait" }.Start();
    }

    void ClosePc()
    {
        var h = Interlocked.Exchange(ref _hpc, IntPtr.Zero);
        if (h != IntPtr.Zero) ThreadPool.QueueUserWorkItem(_ => ClosePseudoConsole(h));
    }

    public void Write(byte[] data) { try { _writer?.Write(data, 0, data.Length); _writer?.Flush(); } catch { } }

    public void Resize(int cols, int rows)
    {
        if (_hpc != IntPtr.Zero && cols > 0 && rows > 0) ResizePseudoConsole(_hpc, new COORD { X = (short)cols, Y = (short)rows });
    }

    public void Dispose()
    {
        bool wasClosed = _closed;
        _closed = true;
        if (!wasClosed && _hProcess != IntPtr.Zero) TerminateProcess(_hProcess, 0);
        ClosePc();
        try { _writer?.Dispose(); } catch { }
        if (_hProcess != IntPtr.Zero) { CloseHandle(_hProcess); _hProcess = IntPtr.Zero; }
        if (_hThread != IntPtr.Zero) { CloseHandle(_hThread); _hThread = IntPtr.Zero; }
    }

    [StructLayout(LayoutKind.Sequential)] struct COORD { public short X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)] struct STARTUPINFOEX { public STARTUPINFO StartupInfo; public IntPtr lpAttributeList; }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out SafeFileHandle r, out SafeFileHandle w, IntPtr sa, int size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint flags, out IntPtr phPC);
    [DllImport("kernel32.dll", SetLastError = true)] static extern int ResizePseudoConsole(IntPtr hPC, COORD size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern void ClosePseudoConsole(IntPtr hPC);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attr, IntPtr value, IntPtr size, IntPtr prev, IntPtr retSize);
    [DllImport("kernel32.dll", SetLastError = true)] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string app, System.Text.StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFOEX si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, int ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
