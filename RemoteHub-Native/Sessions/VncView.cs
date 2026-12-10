using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

/// <summary>Minimal RFB 3.3/3.7/3.8 client: Raw, CopyRect, Hextile, ZRLE, DesktopSize.</summary>
public class RfbClient : IDisposable
{
    TcpClient _tcp; Stream _s; BinaryReader _r;
    readonly object _wlock = new();
    public int Width { get; private set; }
    public int Height { get; private set; }
    public string Name { get; private set; } = "";
    public int[] Fb;  // 0x00RRGGBB
    public readonly object FbLock = new();
    volatile bool _closed;

    public event Action<Rectangle> Updated;
    public event Action Resized;
    public event Action<string> Closed;
    public event Action<string> CutText;

    ZLibStream _zlib; FeedStream _zfeed;

    public void Connect(string host, int port, Func<string> password, bool shared)
    {
        _tcp = new TcpClient { NoDelay = true };
        if (!_tcp.ConnectAsync(host, port).Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException(L.T("Таймаут подключения"));
        _s = new BufferedStream(_tcp.GetStream(), 65536);
        _r = new BinaryReader(_s);

        var ver = Encoding.ASCII.GetString(ReadBytes(12));
        if (!ver.StartsWith("RFB ")) throw new Exception(L.T("Это не VNC-сервер"));
        int major = int.Parse(ver.Substring(4, 3)), minor = int.Parse(ver.Substring(8, 3));
        int useMinor = major > 3 ? 8 : Math.Min(minor, 8);
        if (useMinor != 3 && useMinor != 7 && useMinor != 8) useMinor = useMinor > 7 ? 8 : 3;
        WriteRaw(Encoding.ASCII.GetBytes($"RFB 003.00{useMinor}\n"));

        int sec;
        if (useMinor == 3) sec = (int)ReadU32();
        else
        {
            int n = _r.ReadByte();
            if (n == 0) throw new Exception(L.T("Сервер отказал: ") + ReadString());
            var types = ReadBytes(n);
            sec = types.Contains((byte)1) ? 1 : types.Contains((byte)2) ? 2 : -1;
            if (types.Contains((byte)2) && !types.Contains((byte)1)) sec = 2;
            if (sec < 0) throw new Exception(L.T("Неподдерживаемый тип безопасности VNC: ") + string.Join(",", types));
            WriteRaw(new[] { (byte)sec });
        }
        if (sec == 0) throw new Exception(L.T("Сервер отказал: ") + ReadString());
        if (sec == 2)
        {
            var challenge = ReadBytes(16);
            var pwd = password() ?? throw new OperationCanceledException(L.T("Отменено"));
            WriteRaw(VncDes(challenge, pwd));
        }
        if (sec == 2 || useMinor == 8)
        {
            var res = ReadU32();
            if (res != 0) throw new Exception(useMinor == 8 ? L.T("Ошибка аутентификации: ") + ReadString() : L.T("Неверный пароль VNC"));
        }

        WriteRaw(new[] { (byte)(shared ? 1 : 0) });
        Width = ReadU16(); Height = ReadU16();
        CheckSize(Width, Height);
        ReadBytes(16); // server pixel format
        Name = ReadString();
        if (Name.Length > 256) Name = Name[..256];
        Fb = new int[Width * Height];

        // SetPixelFormat: 32bpp, depth 24, little endian, true colour, rgb max 255, shifts 16/8/0
        var pf = new byte[20];
        pf[0] = 0; pf[4] = 32; pf[5] = 24; pf[6] = 0; pf[7] = 1;
        pf[8] = 0; pf[9] = 255; pf[10] = 0; pf[11] = 255; pf[12] = 0; pf[13] = 255;
        pf[14] = 16; pf[15] = 8; pf[16] = 0;
        WriteRaw(pf);

        int[] enc = { 16, 5, 1, 0, -223 }; // ZRLE, Hextile, CopyRect, Raw, DesktopSize
        var se = new List<byte> { 2, 0 };
        se.AddRange(BE16(enc.Length));
        foreach (var e in enc) se.AddRange(BE32(e));
        WriteRaw(se.ToArray());
        RequestUpdate(false);

        new Thread(Loop) { IsBackground = true, Name = "vnc" }.Start();
    }

    static byte[] VncDes(byte[] challenge, string password)
    {
        var key = new byte[8];
        var pb = Encoding.Latin1.GetBytes(password);
        for (int i = 0; i < 8 && i < pb.Length; i++)
        {
            byte b = pb[i], r = 0;
            for (int j = 0; j < 8; j++) if ((b & (1 << j)) != 0) r |= (byte)(0x80 >> j);
            key[i] = r;
        }
        using var des = DES.Create();
        des.Key = key; des.Mode = CipherMode.ECB; des.Padding = PaddingMode.None;
        using var enc = des.CreateEncryptor();
        return enc.TransformFinalBlock(challenge, 0, 16);
    }

    void Loop()
    {
        try
        {
            while (!_closed)
            {
                int type = _r.ReadByte();
                switch (type)
                {
                    case 0: ReadUpdate(); RequestUpdate(true); break;
                    case 1: _r.ReadByte(); ReadU16(); int n = ReadU16(); ReadBytes(n * 6); break;
                    case 2: break; // bell
                    case 3:
                        ReadBytes(3);
                        var t = Encoding.Latin1.GetString(ReadBytes(Len(ReadU32(), 4 << 20)));
                        CutText?.Invoke(t);
                        break;
                    default: throw new Exception(L.T("Неизвестное сообщение сервера: ") + type);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_closed) { _closed = true; Closed?.Invoke(ex is EndOfStreamException ? L.T("Соединение закрыто сервером") : ex.Message); }
        }
    }

    void ReadUpdate()
    {
        _r.ReadByte();
        int n = ReadU16();
        for (int i = 0; i < n; i++)
        {
            int x = ReadU16(), y = ReadU16(), w = ReadU16(), h = ReadU16();
            int enc = (int)ReadU32();
            // the server controls every number here: a rectangle outside the screen is a broken or hostile server
            if (enc != -223 && ((long)x + w > Width || (long)y + h > Height))
                throw new Exception(L.F("Сервер прислал область за пределами экрана ({0},{1} {2}x{3})", x, y, w, h));
            switch (enc)
            {
                case 0: Raw(x, y, w, h); break;
                case 1: CopyRect(x, y, w, h); break;
                case 5: Hextile(x, y, w, h); break;
                case 16: Zrle(x, y, w, h); break;
                case -223:
                    CheckSize(w, h);
                    lock (FbLock) { Width = w; Height = h; Fb = new int[w * h]; }
                    Resized?.Invoke();
                    continue;
                default: throw new Exception(L.T("Неподдерживаемая кодировка ") + enc);
            }
            Updated?.Invoke(new Rectangle(x, y, w, h));
        }
    }

    void Raw(int x, int y, int w, int h)
    {
        var data = ReadBytes(w * h * 4);
        lock (FbLock)
        {
            for (int row = 0; row < h; row++)
            {
                if (y + row >= Height) break;
                Buffer.BlockCopy(data, row * w * 4, Fb, ((y + row) * Width + x) * 4, Math.Min(w, Width - x) * 4);
            }
        }
    }

    void CopyRect(int x, int y, int w, int h)
    {
        int sx = ReadU16(), sy = ReadU16();
        if (sx + w > Width || sy + h > Height) throw new Exception(L.T("Неверная область CopyRect"));
        lock (FbLock)
        {
            var tmp = new int[w * h];
            for (int r = 0; r < h; r++) Array.Copy(Fb, (sy + r) * Width + sx, tmp, r * w, w);
            for (int r = 0; r < h; r++) Array.Copy(tmp, r * w, Fb, (y + r) * Width + x, w);
        }
    }

    void Fill(int x, int y, int w, int h, int c)
    {
        for (int r = 0; r < h; r++)
        {
            int o = (y + r) * Width + x;
            if (o < 0 || o + w > Fb.Length) continue;
            Array.Fill(Fb, c, o, w);
        }
    }

    int Pixel() { var b = ReadBytes(4); return b[0] | (b[1] << 8) | (b[2] << 16); }

    void Hextile(int x, int y, int w, int h)
    {
        int bg = 0, fg = 0;
        for (int ty = y; ty < y + h; ty += 16)
        for (int tx = x; tx < x + w; tx += 16)
        {
            int tw = Math.Min(16, x + w - tx), th = Math.Min(16, y + h - ty);
            int sub = _r.ReadByte();
            if ((sub & 1) != 0) { Raw(tx, ty, tw, th); continue; }
            if ((sub & 2) != 0) bg = Pixel();
            if ((sub & 4) != 0) fg = Pixel();
            lock (FbLock) Fill(tx, ty, tw, th, bg);
            if ((sub & 8) != 0)
            {
                int n = _r.ReadByte();
                for (int i = 0; i < n; i++)
                {
                    int c = (sub & 16) != 0 ? Pixel() : fg;
                    int xy = _r.ReadByte(), wh = _r.ReadByte();
                    lock (FbLock) Fill(tx + (xy >> 4), ty + (xy & 15), (wh >> 4) + 1, (wh & 15) + 1, c);
                }
            }
        }
    }

    // ---- ZRLE

    sealed class FeedStream : Stream
    {
        readonly Queue<byte[]> _q = new(); byte[] _cur; int _pos;
        public void Feed(byte[] b) { if (b.Length > 0) _q.Enqueue(b); }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (count > 0)
            {
                if (_cur == null || _pos >= _cur.Length) { if (_q.Count == 0) break; _cur = _q.Dequeue(); _pos = 0; }
                int n = Math.Min(count, _cur.Length - _pos);
                Buffer.BlockCopy(_cur, _pos, buffer, offset, n);
                _pos += n; offset += n; count -= n; total += n;
            }
            return total;
        }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) { }
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    byte[] _zb = new byte[1];
    void ZRead(byte[] buf, int count)
    {
        int got = 0;
        while (got < count)
        {
            int n = _zlib.Read(buf, got, count - got);
            if (n <= 0) throw new Exception(L.T("Ошибка распаковки ZRLE"));
            got += n;
        }
    }
    int ZByte() { ZRead(_zb, 1); return _zb[0]; }
    readonly byte[] _cp = new byte[3];
    int CPixel() { ZRead(_cp, 3); return _cp[0] | (_cp[1] << 8) | (_cp[2] << 16); }

    void Zrle(int x, int y, int w, int h)
    {
        var data = ReadBytes(Len(ReadU32(), 64 << 20));
        if (_zlib == null) { _zfeed = new FeedStream(); _zlib = new ZLibStream(_zfeed, CompressionMode.Decompress); }
        _zfeed.Feed(data);
        var palette = new int[128];
        var tile = new int[64 * 64];
        for (int ty = y; ty < y + h; ty += 64)
        for (int tx = x; tx < x + w; tx += 64)
        {
            int tw = Math.Min(64, x + w - tx), th = Math.Min(64, y + h - ty), cnt = tw * th;
            int sub = ZByte();
            if (sub == 0)
            {
                var raw = new byte[cnt * 3]; ZRead(raw, raw.Length);
                for (int i = 0; i < cnt; i++) tile[i] = raw[i * 3] | (raw[i * 3 + 1] << 8) | (raw[i * 3 + 2] << 16);
            }
            else if (sub == 1)
            {
                int c = CPixel(); Array.Fill(tile, c, 0, cnt);
            }
            else if (sub >= 2 && sub <= 16)
            {
                for (int i = 0; i < sub; i++) palette[i] = CPixel();
                int bits = sub == 2 ? 1 : sub <= 4 ? 2 : 4;
                int rowBytes = (tw * bits + 7) / 8;
                var row = new byte[rowBytes];
                int mask = (1 << bits) - 1;
                for (int r = 0; r < th; r++)
                {
                    ZRead(row, rowBytes);
                    for (int c = 0; c < tw; c++)
                    {
                        int bitPos = c * bits;
                        int v = (row[bitPos >> 3] >> (8 - bits - (bitPos & 7))) & mask;
                        tile[r * tw + c] = palette[v];
                    }
                }
            }
            else if (sub == 128)
            {
                int i = 0;
                while (i < cnt)
                {
                    int c = CPixel(); int run = RunLen();
                    Array.Fill(tile, c, i, Math.Min(run, cnt - i)); i += run;
                }
            }
            else if (sub >= 130)
            {
                int ps = sub - 128;
                for (int k = 0; k < ps; k++) palette[k] = CPixel();
                int i = 0;
                while (i < cnt)
                {
                    int idx = ZByte();
                    int run = 1;
                    if ((idx & 128) != 0) { idx &= 127; run = RunLen(); }
                    Array.Fill(tile, palette[idx], i, Math.Min(run, cnt - i)); i += run;
                }
            }
            else throw new Exception(L.T("Неверный ZRLE subencoding ") + sub);

            lock (FbLock)
                for (int r = 0; r < th; r++)
                    Array.Copy(tile, r * tw, Fb, (ty + r) * Width + tx, tw);
        }
    }

    int RunLen() { int len = 1, b; do { b = ZByte(); len += b; } while (b == 255); return len; }

    // ---- client messages

    public void RequestUpdate(bool incremental)
    {
        var m = new List<byte> { 3, (byte)(incremental ? 1 : 0) };
        m.AddRange(BE16(0)); m.AddRange(BE16(0)); m.AddRange(BE16(Width)); m.AddRange(BE16(Height));
        Send(m.ToArray());
    }

    public void Key(uint keysym, bool down)
    {
        var m = new List<byte> { 4, (byte)(down ? 1 : 0), 0, 0 };
        m.AddRange(BE32((int)keysym));
        Send(m.ToArray());
    }

    public void Pointer(int mask, int x, int y)
    {
        var m = new List<byte> { 5, (byte)mask };
        m.AddRange(BE16(Math.Clamp(x, 0, Width - 1))); m.AddRange(BE16(Math.Clamp(y, 0, Height - 1)));
        Send(m.ToArray());
    }

    public void SendCutText(string text)
    {
        var b = Encoding.Latin1.GetBytes(text);
        var m = new List<byte> { 6, 0, 0, 0 };
        m.AddRange(BE32(b.Length)); m.AddRange(b);
        Send(m.ToArray());
    }

    void Send(byte[] b)
    {
        if (_closed) return;
        try { lock (_wlock) { _s.Write(b, 0, b.Length); _s.Flush(); } } catch { }
    }

    void WriteRaw(byte[] b) { _s.Write(b, 0, b.Length); _s.Flush(); }

    byte[] ReadBytes(int n)
    {
        var b = _r.ReadBytes(n);
        if (b.Length != n) throw new EndOfStreamException();
        return b;
    }
    int ReadU16() { var b = ReadBytes(2); return (b[0] << 8) | b[1]; }
    uint ReadU32() { var b = ReadBytes(4); return (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]); }
    string ReadString() => Encoding.UTF8.GetString(ReadBytes(Len(ReadU32(), 64 << 10)));

    /// <summary>A length sent by the server, refused above <paramref name="max"/> (no multi-gigabyte allocations).</summary>
    static int Len(uint v, int max) => v <= (uint)max ? (int)v : throw new Exception(L.F("Сервер прислал слишком большой блок ({0} байт)", v));

    static void CheckSize(int w, int h)
    {
        if (w <= 0 || h <= 0 || w > 16384 || h > 16384 || (long)w * h > 64L << 20)
            throw new Exception(L.F("Недопустимый размер экрана VNC: {0}x{1}", w, h));
    }
    static byte[] BE16(int v) => new[] { (byte)(v >> 8), (byte)v };
    static byte[] BE32(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    public void Dispose() { _closed = true; try { _tcp?.Close(); } catch { } }
}

public class VncView : SessionView
{
    RfbClient _rfb;
    Bitmap _bmp; GCHandle _pin;
    readonly VncCanvas _canvas;
    readonly Panel _scroll;
    readonly Label _msg;
    int _buttons;
    bool _scale;
    readonly System.Windows.Forms.Timer _repaint;
    Rectangle _dirty = Rectangle.Empty;
    readonly object _dirtyLock = new();
    string _authError;

    public VncView(SessionInfo info) : base(info)
    {
        BackColor = Color.FromArgb(30, 30, 30);
        _scale = info.VncScale;
        _scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = BackColor };
        _canvas = new VncCanvas(this) { BackColor = BackColor };
        _scroll.Controls.Add(_canvas);
        _msg = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Color.Gainsboro, Font = new Font("Segoe UI", 11f), Text = L.T("Не подключено. Двойной щелчок — подключить.") };
        _msg.DoubleClick += (_, _) => Connect();
        Controls.Add(_scroll); Controls.Add(_msg);
        _msg.BringToFront();
        _repaint = new System.Windows.Forms.Timer { Interval = 20 };
        _repaint.Tick += (_, _) => FlushDirty();
        _repaint.Start();
        ApplyScale();
    }

    public bool ScaleToFit { get => _scale; set { _scale = value; ApplyScale(); } }

    void ApplyScale()
    {
        if (_scale || _rfb == null) { _canvas.Dock = DockStyle.Fill; _scroll.AutoScroll = false; }
        else { _canvas.Dock = DockStyle.None; _canvas.Location = Point.Empty; _canvas.Size = new Size(_rfb.Width, _rfb.Height); _scroll.AutoScroll = true; }
        _canvas.Invalidate();
    }

    JumpTunnel _tunnel;

    public override async void Connect()
    {
        if (State is ConnState.Connecting or ConnState.Connected) return;
        if (_authError == null && !Vault.Prepare(Info)) return;
        if (!Vault.PrepareJumps(Info)) return;
        SetState(ConnState.Connecting);
        _msg.Text = L.F("Подключение к {0}:{1}…", Info.Host, Info.Port); _msg.Visible = true; _msg.BringToFront();
        var rfb = new RfbClient();
        rfb.Updated += r => { lock (_dirtyLock) _dirty = _dirty.IsEmpty ? r : Rectangle.Union(_dirty, r); };
        rfb.Resized += () => UI(RebuildBitmap);
        rfb.Closed += reason => UI(() => { if (_rfb == rfb) OnClosed(reason); });
        rfb.CutText += t => UI(() => { try { if (!string.IsNullOrEmpty(t)) Clipboard.SetText(t); } catch { } });
        string Pwd()
        {
            var p = Info.EffectivePassword();
            if (!string.IsNullOrEmpty(p)) return p;
            var err = _authError; _authError = null;
            if (!AuthDialog.AskAndApply(Info, AuthFields.Password, err)) return null;
            return Info.RuntimePassword;
        }
        try
        {
            _tunnel?.Dispose(); _tunnel = null;
            var tunnel = await Task.Run(() => JumpTunnel.Open(Info));
            _tunnel = tunnel;
            await Task.Run(() => rfb.Connect(tunnel?.Host ?? Info.Host, tunnel?.Port ?? Info.Port, Pwd, Info.VncShared));
        }
        catch (Exception ex)
        {
            rfb.Dispose();
            Diag.Error("session", Who, ex);
            SetState(ConnState.Disconnected);
            _msg.Text = L.T("Ошибка: ") + ex.Message + L.T("\n\nДвойной щелчок — переподключить.");
            if (ex.Message.Contains("парол", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("аутентиф", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("authentic", StringComparison.OrdinalIgnoreCase))
            {
                Info.RuntimePassword = null;
                _authError = L.T("Сервер VNC отклонил пароль.");
                BeginInvoke(Connect);
            }
            return;
        }
        _rfb = rfb;
        RebuildBitmap();
        _msg.Visible = false;
        Title = Info.Name;
        Status.Ip = TerminalView.ResolveIp(Info.Host);
        Status.Os = rfb.Name;
        Info.LastConnected = DateTime.Now;
        SetState(ConnState.Connected);
        NotifyStatus();
        _canvas.Focus();
    }

    void RebuildBitmap()
    {
        if (_rfb == null) return;
        lock (_rfb.FbLock)
        {
            _bmp?.Dispose();
            if (_pin.IsAllocated) _pin.Free();
            _pin = GCHandle.Alloc(_rfb.Fb, GCHandleType.Pinned);
            _bmp = new Bitmap(_rfb.Width, _rfb.Height, _rfb.Width * 4, PixelFormat.Format32bppRgb, _pin.AddrOfPinnedObject());
        }
        Status.Size = $"{_rfb.Width}x{_rfb.Height}";
        NotifyStatus();
        ApplyScale();
    }

    void FlushDirty()
    {
        Rectangle r;
        lock (_dirtyLock) { r = _dirty; _dirty = Rectangle.Empty; }
        if (r.IsEmpty || _rfb == null) return;
        if (_scale) _canvas.Invalidate();
        else _canvas.Invalidate(r);
    }

    void OnClosed(string reason)
    {
        Diag.Warn("session", $"{Who}: closed: {reason}");
        SetState(ConnState.Disconnected);
        _msg.Text = L.T("Отключено: ") + reason + L.T("\n\nДвойной щелчок — переподключить.");
        _msg.Visible = true; _msg.BringToFront();
    }

    public override void Disconnect()
    {
        var r = _rfb; _rfb = null;
        r?.Dispose();
        _tunnel?.Dispose(); _tunnel = null;
        if (State is ConnState.Connected or ConnState.Connecting) OnClosed(L.T("пользователем"));
    }

    public override void FocusSession() => _canvas.Focus();

    public override void Paste()
    {
        try { var t = Clipboard.GetText(); if (!string.IsNullOrEmpty(t)) _rfb?.SendCutText(t); } catch { }
    }

    public void SendCtrlAltDel()
    {
        if (_rfb == null) return;
        _rfb.Key(0xffe3, true); _rfb.Key(0xffe9, true); _rfb.Key(0xffff, true);
        _rfb.Key(0xffff, false); _rfb.Key(0xffe9, false); _rfb.Key(0xffe3, false);
    }

    // ---- rendering & input

    Rectangle DestRect()
    {
        if (_rfb == null) return Rectangle.Empty;
        if (!_scale) return new Rectangle(0, 0, _rfb.Width, _rfb.Height);
        var cs = _canvas.ClientSize;
        double k = Math.Min((double)cs.Width / _rfb.Width, (double)cs.Height / _rfb.Height);
        int w = (int)(_rfb.Width * k), h = (int)(_rfb.Height * k);
        return new Rectangle((cs.Width - w) / 2, (cs.Height - h) / 2, w, h);
    }

    internal void PaintCanvas(Graphics g, Rectangle clip)
    {
        if (_bmp == null || _rfb == null) return;
        var d = DestRect();
        lock (_rfb.FbLock)
        {
            if (_scale)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(_bmp, d);
            }
            else g.DrawImage(_bmp, clip, clip, GraphicsUnit.Pixel);
        }
    }

    Point Map(Point p)
    {
        var d = DestRect();
        if (d.Width == 0) return p;
        return new Point((p.X - d.X) * _rfb.Width / d.Width, (p.Y - d.Y) * _rfb.Height / d.Height);
    }

    internal void Mouse(MouseEventArgs e, int wheelDelta = 0)
    {
        if (_rfb == null || Info.VncViewOnly) return;
        _buttons = 0;
        var mb = Control.MouseButtons;
        if ((mb & MouseButtons.Left) != 0) _buttons |= 1;
        if ((mb & MouseButtons.Middle) != 0) _buttons |= 2;
        if ((mb & MouseButtons.Right) != 0) _buttons |= 4;
        var p = Map(e.Location);
        if (wheelDelta != 0)
        {
            int wb = wheelDelta > 0 ? 8 : 16;
            for (int i = 0; i < Math.Max(1, Math.Abs(wheelDelta) / 120); i++) { _rfb.Pointer(_buttons | wb, p.X, p.Y); _rfb.Pointer(_buttons, p.X, p.Y); }
        }
        else _rfb.Pointer(_buttons, p.X, p.Y);
    }

    internal bool KeyDownUp(KeyEventArgs e, bool down)
    {
        if (_rfb == null || Info.VncViewOnly) return false;
        uint ks = SpecialKeysym(e.KeyCode);
        if (ks == 0 && (e.Control || e.Alt) && !(e.Control && e.Alt))
        {
            if (e.KeyCode >= Keys.A && e.KeyCode <= Keys.Z) ks = (uint)('a' + (e.KeyCode - Keys.A));
            else if (e.KeyCode >= Keys.D0 && e.KeyCode <= Keys.D9) ks = (uint)('0' + (e.KeyCode - Keys.D0));
        }
        if (ks == 0) return false;
        _rfb.Key(ks, down);
        return true;
    }

    internal void KeyChar(char c)
    {
        if (_rfb == null || Info.VncViewOnly || c < 32) return;
        uint ks = c < 256 ? c : 0x01000000u + c;
        _rfb.Key(ks, true); _rfb.Key(ks, false);
    }

    static uint SpecialKeysym(Keys k) => k switch
    {
        Keys.Back => 0xff08, Keys.Tab => 0xff09, Keys.Enter => 0xff0d, Keys.Escape => 0xff1b,
        Keys.Insert => 0xff63, Keys.Delete => 0xffff, Keys.Home => 0xff50, Keys.End => 0xff57,
        Keys.PageUp => 0xff55, Keys.PageDown => 0xff56, Keys.Left => 0xff51, Keys.Up => 0xff52,
        Keys.Right => 0xff53, Keys.Down => 0xff54,
        >= Keys.F1 and <= Keys.F12 => (uint)(0xffbe + (k - Keys.F1)),
        Keys.ShiftKey or Keys.LShiftKey => 0xffe1, Keys.RShiftKey => 0xffe2,
        Keys.ControlKey or Keys.LControlKey => 0xffe3, Keys.RControlKey => 0xffe4,
        Keys.Menu or Keys.LMenu => 0xffe9, Keys.RMenu => 0xffea,
        Keys.LWin => 0xffeb, Keys.RWin => 0xffec, Keys.Apps => 0xff67,
        _ => 0
    };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _repaint.Dispose();
            _rfb?.Dispose(); _rfb = null;
            _tunnel?.Dispose(); _tunnel = null;
            _bmp?.Dispose();
            if (_pin.IsAllocated) _pin.Free();
        }
        base.Dispose(disposing);
    }

    class VncCanvas : Control
    {
        readonly VncView _v; bool _suppressChar;
        public VncCanvas(VncView v)
        {
            _v = v;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            TabStop = true;
        }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(BackColor); _v.PaintCanvas(e.Graphics, e.ClipRectangle); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); _v.NotifyActivatedPublic(); _v.Mouse(e); }
        protected override void OnMouseUp(MouseEventArgs e) => _v.Mouse(e);
        protected override void OnMouseMove(MouseEventArgs e) => _v.Mouse(e);
        protected override void OnMouseWheel(MouseEventArgs e) => _v.Mouse(e, e.Delta);
        protected override bool IsInputKey(Keys keyData) => true;
        protected override bool ProcessDialogKey(Keys keyData) => false;
        protected override void OnKeyDown(KeyEventArgs e) { if (_v.KeyDownUp(e, true)) { e.Handled = true; _suppressChar = !(e.KeyCode is Keys.ShiftKey or Keys.ControlKey or Keys.Menu); } else _suppressChar = false; }
        protected override void OnKeyUp(KeyEventArgs e) { if (_v.KeyDownUp(e, false)) e.Handled = true; }
        protected override void OnKeyPress(KeyPressEventArgs e) { if (!_suppressChar) _v.KeyChar(e.KeyChar); e.Handled = true; }
        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            // release modifiers so they don't get stuck on the server
            foreach (var k in new uint[] { 0xffe1, 0xffe3, 0xffe9, 0xffeb }) _v._rfb?.Key(k, false);
        }
    }

    internal void NotifyActivatedPublic() => NotifyActivated();
}
