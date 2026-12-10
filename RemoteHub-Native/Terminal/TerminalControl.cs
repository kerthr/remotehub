using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace RemoteHub.Terminal;

public sealed class ColorScheme
{
    public int Bg, Fg, Cursor, SelBg, SelFg = -1;
    public int[] Pal = new int[256];

    public static readonly string[] Names = { "Xshell", "Dark", "Light", "Solarized", "Monokai", "Green" };

    static ColorScheme Make(int bg, int fg, int cursor, int sel, params int[] p16)
    {
        var s = new ColorScheme { Bg = bg, Fg = fg, Cursor = cursor, SelBg = sel };
        Array.Copy(p16, s.Pal, 16);
        int[] lv = { 0, 95, 135, 175, 215, 255 };
        for (int i = 0; i < 216; i++) s.Pal[16 + i] = (lv[i / 36] << 16) | (lv[i / 6 % 6] << 8) | lv[i % 6];
        for (int i = 0; i < 24; i++) { int v = 8 + i * 10; s.Pal[232 + i] = (v << 16) | (v << 8) | v; }
        return s;
    }

    static readonly int[] Vs = { 0x000000, 0xcd3131, 0x0dbc79, 0xe5e510, 0x2472c8, 0xbc3fbc, 0x11a8cd, 0xe5e5e5, 0x666666, 0xf14c4c, 0x23d18b, 0xf5f543, 0x3b8eea, 0xd670d6, 0x29b8db, 0xffffff };

    public static ColorScheme Get(string name) => name switch
    {
        "Dark" => Make(0x1e1e1e, 0xcccccc, 0xaeafad, 0x264f78, Vs),
        "Light" => Make(0xffffff, 0x1e1e1e, 0x000000, 0xadd6ff, 0x000000, 0xcd3131, 0x00bc00, 0x949800, 0x0451a5, 0xbc05bc, 0x0598bc, 0x555555, 0x666666, 0xcd3131, 0x14ce14, 0xb5ba00, 0x0451a5, 0xbc05bc, 0x0598bc, 0xa5a5a5),
        "Solarized" => Make(0x002b36, 0x839496, 0x93a1a1, 0x073642, 0x073642, 0xdc322f, 0x859900, 0xb58900, 0x268bd2, 0xd33682, 0x2aa198, 0xeee8d5, 0x586e75, 0xcb4b16, 0x586e75, 0x657b83, 0x839496, 0x6c71c4, 0x93a1a1, 0xfdf6e3),
        "Monokai" => Make(0x272822, 0xf8f8f2, 0xf8f8f0, 0x49483e, 0x272822, 0xf92672, 0xa6e22e, 0xf4bf75, 0x66d9ef, 0xae81ff, 0xa1efe4, 0xf8f8f2, 0x75715e, 0xf92672, 0xa6e22e, 0xf4bf75, 0x66d9ef, 0xae81ff, 0xa1efe4, 0xf9f8f5),
        "Green" => Make(0x000000, 0x00ff66, 0x00ff66, 0x005522, 0x000000, 0xff5555, 0x00ff66, 0xccff66, 0x33ccff, 0xff66cc, 0x66ffcc, 0xccffcc, 0x336633, 0xff7777, 0x66ff99, 0xeeff99, 0x77ddff, 0xff99dd, 0x99ffdd, 0xffffff),
        _ => Make(0x000000, 0xd4d4d4, 0x00ff00, 0x264f78, Vs),
    };
}

/// <summary>Native terminal surface: GDI rendering, keyboard/mouse input, selection, search. No browser involved.</summary>
public sealed class TerminalControl : Control
{
    public readonly Emulator Emu;
    ColorScheme _s;
    string _fontFamily; float _fontPx;
    readonly ITermRenderer _r;
    float _cw = 8; int _ch = 16;
    ushort _hoverLink;
    const int PadX = 4, PadY = 2;
    readonly VScrollBar _sb;
    int _offset;         // lines scrolled back from the live bottom
    int _lastTotal; long _lastEvicted;
    int _pendingInvalidate;
    readonly System.Windows.Forms.Timer _blink, _resizeDebounce;
    bool _blinkOn = true;
    Cell[] _scratch = new Cell[80];
    readonly StringBuilder _run = new();

    // selection (global line = abs + evicted, so it survives scrollback trimming)
    long _selA = -1, _selB = -1; int _selAc, _selBc;
    bool _selecting; int _clickCount; DateTime _lastClick; Point _lastClickPt;
    int _mouseButtonDown = -1;

    // find
    readonly Panel _findPanel; readonly TextBox _findBox;

    public string CursorStyle = "block";
    public bool CopyOnSelect = true, RightClickPaste;

    public event Action<string> Input;
    public event Action<int, int> TerminalResized;
    public event Action<bool> ContextMenuRequested;
    public event Action UserActivated;
    /// <summary>Ctrl+click on a link: (target address, text shown on screen — null for a plain URL in the text).</summary>
    public event Action<string, string> LinkClicked;

    public int Cols => Emu.Cols;
    public int Rows => Emu.Rows;

    public TerminalControl(string fontFamily, float fontPx, string scheme, int scrollback, string renderer = "DirectWrite", bool ligatures = true)
    {
        _r = D2DRenderer.Create(renderer);
        _r.Ligatures = ligatures;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        TabStop = true;
        Cursor = Cursors.IBeam;
        Emu = new Emulator(80, 24, scrollback);
        _s = ColorScheme.Get(scheme);
        BackColor = ToColor(_s.Bg);
        _sb = new VScrollBar { Dock = DockStyle.Right, Minimum = 0, Maximum = 0, LargeChange = 1, SmallChange = 1, Cursor = Cursors.Default, TabStop = false };
        _sb.Scroll += (_, e) => { _offset = Math.Max(0, Emu.TotalLines - Emu.Rows - e.NewValue); Invalidate(); };
        Controls.Add(_sb);

        _findPanel = new Panel { Visible = false, Size = new Size(320, 30), BackColor = Color.FromArgb(45, 45, 48), Anchor = AnchorStyles.Top | AnchorStyles.Right, Cursor = Cursors.Default };
        _findBox = new TextBox { Location = new Point(5, 4), Width = 200, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(30, 30, 30), ForeColor = Color.Gainsboro, PlaceholderText = L.T("Поиск…") };
        Button B(string t, int x, Action a) { var b = new Button { Text = t, Location = new Point(x, 3), Size = new Size(34, 24), FlatStyle = FlatStyle.Flat, ForeColor = Color.Gainsboro, TabStop = false }; b.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80); b.Click += (_, _) => a(); _findPanel.Controls.Add(b); return b; }
        B("↑", 210, () => FindNext(true)); B("↓", 246, () => FindNext(false)); B("✕", 282, HideFind);
        _findBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { FindNext(!e.Shift); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) { HideFind(); e.SuppressKeyPress = true; }
        };
        _findBox.TextChanged += (_, _) => { _findPos = -1; FindNext(true); };
        _findPanel.Controls.Add(_findBox);
        Controls.Add(_findPanel);

        _blink = new System.Windows.Forms.Timer { Interval = 530 };
        _blink.Tick += (_, _) => { _blinkOn = !_blinkOn; InvalidateCursor(); };
        _resizeDebounce = new System.Windows.Forms.Timer { Interval = 60 };
        _resizeDebounce.Tick += (_, _) => { _resizeDebounce.Stop(); TerminalResized?.Invoke(Emu.Cols, Emu.Rows); };

        SetFont(fontFamily, fontPx);
    }

    // ================================================================ settings

    public void SetScheme(string name) { _s = ColorScheme.Get(name); BackColor = ToColor(_s.Bg); Invalidate(); }

    public float FontPx => _fontPx;
    public string RendererName => _r.Name;

    public bool Ligatures { get => _r.Ligatures; set { _r.Ligatures = value; Invalidate(); } }

    public void SetFont(string family, float px)
    {
        _fontFamily = string.IsNullOrWhiteSpace(family) ? "Consolas" : family;
        _fontPx = Math.Clamp(px, 6, 48);
        _r.SetFont(_fontFamily, _fontPx * DeviceDpi / 96f);
        _cw = _r.CellW;
        _ch = _r.CellH;
        Recalc();
        Invalidate();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); SetFont(_fontFamily, _fontPx); }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Recalc();
        _findPanel.Location = new Point(Math.Max(0, ClientSize.Width - _sb.Width - _findPanel.Width - 10), 6);
    }

    void Recalc()
    {
        int w = ClientSize.Width - _sb.Width - PadX * 2, h = ClientSize.Height - PadY * 2;
        if (w < _cw * 2 || h < _ch * 2) return;
        int cols = Math.Max(2, (int)(w / _cw)), rows = Math.Max(2, h / _ch);
        if (cols == Emu.Cols && rows == Emu.Rows) return;
        Emu.Resize(cols, rows);
        ClearSelection();
        _resizeDebounce.Stop(); _resizeDebounce.Start();
        UpdateScrollbar();
    }

    // ================================================================ output

    /// <summary>Thread-safe: parse text and schedule a repaint (coalesced).</summary>
    public void Feed(string text)
    {
        Emu.Feed(text);
        if (Interlocked.Exchange(ref _pendingInvalidate, 1) == 0)
        {
            try { if (IsHandleCreated) BeginInvoke(OnEmuChanged); else _pendingInvalidate = 0; }
            catch { _pendingInvalidate = 0; }
        }
    }

    void OnEmuChanged()
    {
        _pendingInvalidate = 0;
        int total; long ev;
        lock (Emu.Sync) { total = Emu.TotalLines; ev = Emu.Scroll.Evicted; }
        if (_offset > 0) _offset = Math.Max(0, _offset + (total - _lastTotal) + (int)(ev - _lastEvicted));
        _lastTotal = total; _lastEvicted = ev;
        if (!Visible) return;
        _blinkOn = true;
        UpdateScrollbar();
        Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) { Recalc(); OnEmuChanged(); }
    }

    void UpdateScrollbar()
    {
        int total, rows;
        lock (Emu.Sync) { total = Emu.TotalLines; rows = Emu.Rows; }
        _offset = Math.Clamp(_offset, 0, Math.Max(0, total - rows));
        _sb.Maximum = Math.Max(0, total - 1);
        _sb.LargeChange = Math.Max(1, rows);
        _sb.Value = Math.Clamp(total - rows - _offset, 0, Math.Max(0, _sb.Maximum - _sb.LargeChange + 1));
    }

    void ScrollView(int deltaLines)
    {
        _offset = Math.Max(0, _offset + deltaLines);
        UpdateScrollbar();
        Invalidate();
    }

    void InvalidateCursor()
    {
        Invalidate(new Rectangle(0, PadY + (Emu.Y + _offset) * _ch - 2, ClientSize.Width, _ch + 4));
    }

    // ================================================================ rendering

    int Rgb(int c, bool fg, bool bold)
    {
        if (c < 0) return fg ? _s.Fg : _s.Bg;
        if ((c & Cell.TrueColor) != 0) return c & 0xFFFFFF;
        if (bold && c < 8) c += 8;
        return _s.Pal[c & 255];
    }

    void Resolve(in Cell c, bool sel, out int fg, out int bg)
    {
        bool bold = (c.Fl & CF.Bold) != 0;
        fg = Rgb(c.Fg, true, bold);
        bg = Rgb(c.Bg, false, false);
        if (((c.Fl & CF.Inverse) != 0) ^ Emu.ReverseVideo) (fg, bg) = (bg, fg);
        if (sel) { bg = _s.SelBg; if (_s.SelFg >= 0) fg = _s.SelFg; }
        if ((c.Fl & CF.Dim) != 0) fg = Blend(fg, bg);
        if ((c.Fl & CF.Invisible) != 0) fg = bg;
    }

    int UlColor(in Cell c, int fg)
    {
        if (c.Ul == 0) return fg;
        if ((c.Ul & Cell.TrueColor) != 0) return c.Ul & 0xFFFFFF;
        return _s.Pal[(c.Ul - 1) & 255];
    }

    static int Blend(int a, int b) => ((((a >> 16) & 255) + ((b >> 16) & 255)) / 2 << 16) | ((((a >> 8) & 255) + ((b >> 8) & 255)) / 2 << 8) | (((a & 255) + (b & 255)) / 2);
    static Color ToColor(int rgb) => Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    float Cx(int col) => PadX + col * _cw;

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        IntPtr hdc = g.GetHdc();
        try
        {
            _r.Begin(hdc, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height), Emu.ReverseVideo ? _s.Fg : _s.Bg);
            try
            {
                lock (Emu.Sync)
                {
                    int rows = Emu.Rows, total = Emu.TotalLines;
                    _offset = Math.Clamp(_offset, 0, Math.Max(0, total - rows));
                    int first = total - rows - _offset;
                    if (_scratch.Length != Emu.Cols) _scratch = new Cell[Emu.Cols];
                    int clipTop = e.ClipRectangle.Top, clipBottom = e.ClipRectangle.Bottom;
                    for (int r = 0; r < rows; r++)
                    {
                        int y = PadY + r * _ch;
                        if (y + _ch < clipTop || y > clipBottom) continue;
                        DrawRow(first + r, y);
                    }
                    DrawCursor(first);
                }
            }
            finally { _r.End(); }
        }
        finally { g.ReleaseHdc(hdc); }
    }

    static int Variant(in Cell c) => ((c.Fl & CF.Bold) != 0 ? 1 : 0) | ((c.Fl & CF.Italic) != 0 ? 2 : 0);

    /// <summary>Output colour rules (regex → RGB), set from the settings; applied to default-coloured text only.</summary>
    public static (Regex rx, int rgb)[] Highlights = Array.Empty<(Regex, int)>();
    int[] _hl = Array.Empty<int>();

    /// <summary>Per-column colour from <see cref="Highlights"/> for one row, or null when nothing matched.</summary>
    int[] HighlightRow(Cell[] cells, int cols)
    {
        var rules = Highlights;
        if (rules.Length == 0 || cols == 0) return null;
        var sb = new StringBuilder(cols);
        for (int i = 0; i < cols; i++)
        {
            int ch = cells[i].Ch;
            sb.Append(ch is > 0 and < 0xD800 ? (char)ch : ' ');
        }
        var text = sb.ToString();
        if (string.IsNullOrWhiteSpace(text)) return null;
        bool any = false;
        if (_hl.Length < cols) _hl = new int[Math.Max(cols, 256)];
        Array.Fill(_hl, -1, 0, cols);
        foreach (var (rx, rgb) in rules)
        {
            try
            {
                foreach (Match m in rx.Matches(text))
                    for (int i = m.Index; i < m.Index + m.Length && i < cols; i++)
                        if (_hl[i] < 0) { _hl[i] = rgb; any = true; }
            }
            catch (RegexMatchTimeoutException) { }
        }
        return any ? _hl : null;
    }

    void DrawRow(int abs, int y)
    {
        var cells = Emu.GetLine(abs, _scratch, out _);
        int cols = Math.Min(cells.Length, Emu.Cols);
        var hl = HighlightRow(cells, cols);
        long gl = abs + Emu.Scroll.Evicted;
        bool rowSel = HasSelection && gl >= SelStart.line && gl <= SelEnd.line;
        int defBg = Emu.ReverseVideo ? _s.Fg : _s.Bg;

        // backgrounds
        int x = 0;
        while (x < cols)
        {
            Resolve(cells[x], rowSel && IsSel(gl, x), out _, out int bg);
            int x2 = x + 1;
            while (x2 < cols) { Resolve(cells[x2], rowSel && IsSel(gl, x2), out _, out int b2); if (b2 != bg) break; x2++; }
            if (bg != defBg) _r.Fill(Cx(x), y, (x2 - x) * _cw + 0.5f, _ch, bg);
            x = x2;
        }

        // text: runs of primary-font single-width glyphs (ligatures), clusters drawn one by one
        int runX = -1, runFg = 0, runVar = 0, next = 0;
        _run.Clear();
        void Flush()
        {
            if (runX < 0) return;
            _r.Run(Cx(runX), y, _run.ToString(), next - runX, runVar, runFg);
            _run.Clear(); runX = -1;
        }
        for (x = 0; x < cols; x++)
        {
            ref readonly var c = ref cells[x];
            if ((c.Fl & CF.WideCont) != 0) continue;
            int ch = c.Ch;
            if (ch == 0 || ch == ' ' || (c.Fl & CF.Invisible) != 0) { Flush(); continue; }
            bool cellSel = rowSel && IsSel(gl, x);
            Resolve(c, cellSel, out int fg, out int cbg);
            if (hl != null && hl[x] >= 0 && c.Fg < 0 && !cellSel && ((c.Fl & CF.Inverse) == 0)) fg = hl[x];
            if (ch >= 0x2500 && ch <= 0x259F && DrawSpecial(ch, Cx(x), y, fg, cbg)) { Flush(); continue; }
            int v = Variant(c);
            int w = (c.Fl & CF.Wide) != 0 ? 2 : 1;
            bool runnable = w == 1 && ch < Cell.ClusterBase && _r.HasGlyph(ch);
            if (!runnable)
            {
                Flush();
                _r.Cluster(Cx(x), y, Emu.CellText(ch), w, v, fg);
                continue;
            }
            if (runX >= 0 && (fg != runFg || v != runVar || x != next)) Flush();
            if (runX < 0) { runX = x; runFg = fg; runVar = v; }
            if (ch > 0xFFFF) _run.Append(char.ConvertFromUtf32(ch)); else _run.Append((char)ch);
            next = x + 1;
        }
        Flush();

        // decorations: underline styles, strike-through, hovered hyperlinks
        for (x = 0; x < cols; x++)
        {
            ref readonly var c = ref cells[x];
            bool hoverLink = c.Link != 0 && c.Link == _hoverLink;
            if ((c.Fl & (CF.Underline | CF.Strike)) == 0 && !hoverLink) continue;
            Resolve(c, rowSel && IsSel(gl, x), out int fg, out _);
            float cx = Cx(x), w = _cw;
            int style = hoverLink ? 1 : CF.UlStyle(c.Fl);
            if (style > 0) DrawUnderline(style, cx, y, w, UlColor(c, fg));
            if ((c.Fl & CF.Strike) != 0) _r.Fill(cx, y + _ch / 2, w, 1, fg);
        }
    }

    void DrawUnderline(int style, float x, int y, float w, int col)
    {
        int t = Math.Max(1, _ch / 16);
        int uy = y + _ch - 2 - t;
        switch (style)
        {
            case 2: _r.Fill(x, uy - 2, w, t, col); _r.Fill(x, uy + 1, w, t, col); break;
            case 3: // curly
                {
                    int amp = Math.Max(1, _ch / 10);
                    for (int i = 0; i < (int)Math.Ceiling(w); i++)
                    {
                        double ph = ((x + i) / Math.Max(4.0, _cw)) * Math.PI * 2;
                        _r.Fill(x + i, uy - amp / 2 + (float)Math.Round(Math.Sin(ph) * amp), 1, t + 0.5f, col);
                    }
                    break;
                }
            case 4: for (float i = 0; i < w; i += 2 * t) _r.Fill(x + i, uy, t, t, col); break;
            case 5: for (float i = 0; i < w; i += 5 * t) _r.Fill(x + i, uy, Math.Min(3 * t, w - i), t, col); break;
            default: _r.Fill(x, uy, w, t, col); break;
        }
    }

    // ---- box drawing & block elements drawn geometrically so lines join seamlessly (mc, htop, tmux)

    static readonly Dictionary<int, int> Box = BuildBox();

    static Dictionary<int, int> BuildBox()
    {
        // packed weights: L | R<<2 | U<<4 | D<<6 ; 1 = light, 2 = heavy, 3 = double
        var d = new Dictionary<int, int>();
        void A(int cp, int l, int r, int u, int dn) => d[cp] = l | (r << 2) | (u << 4) | (dn << 6);
        A(0x2500, 1, 1, 0, 0); A(0x2501, 2, 2, 0, 0); A(0x2502, 0, 0, 1, 1); A(0x2503, 0, 0, 2, 2);
        foreach (var c in new[] { 0x2504, 0x2508, 0x254C }) A(c, 1, 1, 0, 0);
        foreach (var c in new[] { 0x2505, 0x2509, 0x254D }) A(c, 2, 2, 0, 0);
        foreach (var c in new[] { 0x2506, 0x250A, 0x254E }) A(c, 0, 0, 1, 1);
        foreach (var c in new[] { 0x2507, 0x250B, 0x254F }) A(c, 0, 0, 2, 2);
        A(0x250C, 0, 1, 0, 1); A(0x250F, 0, 2, 0, 2); A(0x2510, 1, 0, 0, 1); A(0x2513, 2, 0, 0, 2);
        A(0x2514, 0, 1, 1, 0); A(0x2517, 0, 2, 2, 0); A(0x2518, 1, 0, 1, 0); A(0x251B, 2, 0, 2, 0);
        A(0x251C, 0, 1, 1, 1); A(0x2523, 0, 2, 2, 2); A(0x2524, 1, 0, 1, 1); A(0x252B, 2, 0, 2, 2);
        A(0x252C, 1, 1, 0, 1); A(0x2533, 2, 2, 0, 2); A(0x2534, 1, 1, 1, 0); A(0x253B, 2, 2, 2, 0);
        A(0x253C, 1, 1, 1, 1); A(0x254B, 2, 2, 2, 2);
        A(0x2550, 3, 3, 0, 0); A(0x2551, 0, 0, 3, 3);
        A(0x2552, 0, 3, 0, 1); A(0x2553, 0, 1, 0, 3); A(0x2554, 0, 3, 0, 3);
        A(0x2555, 3, 0, 0, 1); A(0x2556, 1, 0, 0, 3); A(0x2557, 3, 0, 0, 3);
        A(0x2558, 0, 3, 1, 0); A(0x2559, 0, 1, 3, 0); A(0x255A, 0, 3, 3, 0);
        A(0x255B, 3, 0, 1, 0); A(0x255C, 1, 0, 3, 0); A(0x255D, 3, 0, 3, 0);
        A(0x255E, 0, 3, 1, 1); A(0x255F, 0, 1, 3, 3); A(0x2560, 0, 3, 3, 3);
        A(0x2561, 3, 0, 1, 1); A(0x2562, 1, 0, 3, 3); A(0x2563, 3, 0, 3, 3);
        A(0x2564, 3, 3, 0, 1); A(0x2565, 1, 1, 0, 3); A(0x2566, 3, 3, 0, 3);
        A(0x2567, 3, 3, 1, 0); A(0x2568, 1, 1, 3, 0); A(0x2569, 3, 3, 3, 0);
        A(0x256A, 3, 3, 1, 1); A(0x256B, 1, 1, 3, 3); A(0x256C, 3, 3, 3, 3);
        A(0x256D, 0, 1, 0, 1); A(0x256E, 1, 0, 0, 1); A(0x256F, 1, 0, 1, 0); A(0x2570, 0, 1, 1, 0);
        A(0x2574, 1, 0, 0, 0); A(0x2575, 0, 0, 1, 0); A(0x2576, 0, 1, 0, 0); A(0x2577, 0, 0, 0, 1);
        A(0x2578, 2, 0, 0, 0); A(0x2579, 0, 0, 2, 0); A(0x257A, 0, 2, 0, 0); A(0x257B, 0, 0, 0, 2);
        return d;
    }

    bool DrawSpecial(int cp, float x, int y, int fg, int bg)
    {
        float w = _cw; int h = _ch;
        if (cp >= 0x2580)
        {
            switch (cp)
            {
                case 0x2580: _r.Fill(x, y, w, h / 2, fg); return true;
                case >= 0x2581 and <= 0x2588: { int hh = h * (cp - 0x2580) / 8; _r.Fill(x, y + h - hh, w, hh, fg); return true; }
                case >= 0x2589 and <= 0x258F: { float ww = Math.Max(1, w * (8 - (cp - 0x2588)) / 8); _r.Fill(x, y, ww, h, fg); return true; }
                case 0x2590: _r.Fill(x + w / 2, y, w - w / 2, h, fg); return true;
                case 0x2591: _r.Fill(x, y, w, h, Mix(fg, bg, 1)); return true;
                case 0x2592: _r.Fill(x, y, w, h, Mix(fg, bg, 2)); return true;
                case 0x2593: _r.Fill(x, y, w, h, Mix(fg, bg, 3)); return true;
                case 0x2594: _r.Fill(x, y, w, Math.Max(1, h / 8), fg); return true;
                case 0x2595: { float ww = Math.Max(1, w / 8); _r.Fill(x + w - ww, y, ww, h, fg); return true; }
            }
            return false;
        }
        if (!Box.TryGetValue(cp, out int pk)) return false;
        int L = pk & 3, R = (pk >> 2) & 3, U = (pk >> 4) & 3, D = (pk >> 6) & 3;
        int t1 = Math.Max(1, (int)Math.Round(w / 8.0)), t2 = Math.Max(t1 + 1, t1 * 2);
        int g = Math.Max(2, t1 + 1);
        int x0 = (int)Math.Round(x), x1 = (int)Math.Round(x + w);
        int cx = (x0 + x1) / 2, cy = y + h / 2;
        int T(int wt) => wt == 2 ? t2 : t1;
        if (L is 1 or 2) { int t = T(L); _r.Fill(x0, cy - t / 2, cx - x0 + (t + 1) / 2, t, fg); }
        if (R is 1 or 2) { int t = T(R); _r.Fill(cx - t / 2, cy - t / 2, x1 - (cx - t / 2), t, fg); }
        if (U is 1 or 2) { int t = T(U); _r.Fill(cx - t / 2, y, t, cy - y + (t + 1) / 2, fg); }
        if (D is 1 or 2) { int t = T(D); _r.Fill(cx - t / 2, cy - t / 2, t, y + h - (cy - t / 2), fg); }
        if (R == 3)
        {
            int s1 = U != 0 ? cx + g : cx - g, s2 = D != 0 ? cx + g : cx - g;
            _r.Fill(s1, cy - g, x1 - s1, t1, fg); _r.Fill(s2, cy + g, x1 - s2, t1, fg);
        }
        if (L == 3)
        {
            int e1 = U != 0 ? cx - g : cx + g, e2 = D != 0 ? cx - g : cx + g;
            _r.Fill(x0, cy - g, e1 - x0 + t1, t1, fg); _r.Fill(x0, cy + g, e2 - x0 + t1, t1, fg);
        }
        if (D == 3)
        {
            int s1 = L != 0 ? cy + g : cy - g, s2 = R != 0 ? cy + g : cy - g;
            _r.Fill(cx - g, s1, t1, y + h - s1, fg); _r.Fill(cx + g, s2, t1, y + h - s2, fg);
        }
        if (U == 3)
        {
            int e1 = L != 0 ? cy - g : cy + g, e2 = R != 0 ? cy - g : cy + g;
            _r.Fill(cx - g, y, t1, e1 - y + t1, fg); _r.Fill(cx + g, y, t1, e2 - y + t1, fg);
        }
        return true;
    }

    static int Mix(int fg, int bg, int quarters)
    {
        int M(int a, int b) => (a * quarters + b * (4 - quarters)) / 4;
        return (M((fg >> 16) & 255, (bg >> 16) & 255) << 16) | (M((fg >> 8) & 255, (bg >> 8) & 255) << 8) | M(fg & 255, bg & 255);
    }

    void DrawCursor(int first)
    {
        if (!Emu.CursorVisible) return;
        int r = Emu.ScreenStart + Emu.Y - first;
        if (r < 0 || r >= Emu.Rows) return;
        float x = Cx(Emu.X); int y = PadY + r * _ch;
        var line = Emu.Screen[Emu.Y].C;
        var cell = Emu.X < line.Length ? line[Emu.X] : Cell.Blank;
        int cells = (cell.Fl & CF.Wide) != 0 ? 2 : 1;
        float w = cells * _cw;
        string shape = Emu.CursorShape switch { 1 or 2 => "block", 3 or 4 => "underline", 5 or 6 => "bar", _ => CursorStyle };
        int col = _s.Cursor;
        if (!Focused)
        {
            _r.Fill(x, y, w, 1, col); _r.Fill(x, y + _ch - 1, w, 1, col);
            _r.Fill(x, y, 1, _ch, col); _r.Fill(x + w - 1, y, 1, _ch, col);
            return;
        }
        if (!_blinkOn) return;
        switch (shape)
        {
            case "underline": _r.Fill(x, y + _ch - 2, w, 2, col); break;
            case "bar": _r.Fill(x, y, 2, _ch, col); break;
            default:
                _r.Fill(x, y, w, _ch, col);
                if (cell.Ch != 0 && cell.Ch != ' ')
                {
                    Resolve(cell, false, out _, out int bg);
                    int textCol = bg == col ? _s.Bg : bg;
                    if (cell.Ch >= 0x2500 && cell.Ch <= 0x259F && DrawSpecial(cell.Ch, x, y, textCol, col)) break;
                    _r.Cluster(x, y, Emu.CellText(cell.Ch), cells, Variant(cell), textCol);
                }
                break;
        }
    }

    // ================================================================ focus

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        _blinkOn = true; _blink.Start();
        if (Emu.FocusEvents) Send("\x1b[I", false);
        UserActivated?.Invoke();
        Invalidate();
    }

    protected override void OnLostFocus(EventArgs e)
    {
        base.OnLostFocus(e);
        _blink.Stop();
        if (Emu.FocusEvents) Send("\x1b[O", false);
        Invalidate();
    }

    // ================================================================ keyboard

    void Send(string s, bool scrollToBottom = true)
    {
        if (string.IsNullOrEmpty(s)) return;
        if (scrollToBottom && _offset != 0) { _offset = 0; UpdateScrollbar(); Invalidate(); }
        _blinkOn = true;
        Input?.Invoke(s);
    }

    protected override bool IsInputKey(Keys keyData) => true;

    /// <summary>Set by the main window: true if the key is an application hotkey (it then bypasses the terminal).</summary>
    public static Func<Keys, bool> IsAppHotkey;

    static bool IsAppShortcut(Keys keyData)
    {
        var k = keyData & Keys.KeyCode; var mods = keyData & Keys.Modifiers;
        if (mods == (Keys.Control | Keys.Shift) && k is >= Keys.A and <= Keys.Z && k is not (Keys.C or Keys.V or Keys.F)) return true;
        if ((mods & Keys.Control) != 0 && k is Keys.Tab or Keys.PageUp or Keys.PageDown or Keys.F4) return true;
        if (mods == Keys.Alt && k is >= Keys.D1 and <= Keys.D9) return true;
        if (k == Keys.F11 && mods == Keys.None) return true;
        if (mods == Keys.Alt && k is Keys.Enter or Keys.F4) return true;
        return false;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_findBox.Focused) return base.ProcessCmdKey(ref msg, keyData);
        if (IsAppHotkey?.Invoke(keyData) ?? IsAppShortcut(keyData)) return base.ProcessCmdKey(ref msg, keyData);
        var k = keyData & Keys.KeyCode; var mods = keyData & Keys.Modifiers;
        // local clipboard / view keys
        if ((mods == (Keys.Control | Keys.Shift) && k == Keys.C) || (mods == Keys.Control && k == Keys.Insert)) { Copy(); return true; }
        if ((mods == (Keys.Control | Keys.Shift) && k == Keys.V) || (mods == Keys.Shift && k == Keys.Insert)) { PasteRequested?.Invoke(); return true; }
        if (mods == (Keys.Control | Keys.Shift) && k == Keys.F) { ShowFind(); return true; }
        if (mods == Keys.Control && k is Keys.Oemplus or Keys.Add) { ChangeFontSize(1); return true; }
        if (mods == Keys.Control && k is Keys.OemMinus or Keys.Subtract) { ChangeFontSize(-1); return true; }
        if (mods == Keys.Shift && k == Keys.PageUp) { ScrollView(Emu.Rows - 1); return true; }
        if (mods == Keys.Shift && k == Keys.PageDown) { ScrollView(-(Emu.Rows - 1)); return true; }
        if (mods == (Keys.Control | Keys.Shift) && k == Keys.Home) { ScrollView(int.MaxValue / 2); return true; }
        if (mods == (Keys.Control | Keys.Shift) && k == Keys.End) { _offset = 0; ScrollView(0); return true; }

        // ConPTY turns a bare control character back into a key using the current layout (Ctrl+L became "д" with
        // the Russian one); in win32 input mode the key goes with its code, as conhost expects.
        if (Emu.Win32Input && mods == Keys.Control && k is >= Keys.A and <= Keys.Z)
        {
            int vk = (int)k, sc = (int)MapVirtualKey((uint)vk, 0), uc = vk - (int)Keys.A + 1;
            const int LeftCtrl = 0x0008;
            Send($"\x1b[{vk};{sc};{uc};1;{LeftCtrl};1_\x1b[{vk};{sc};{uc};0;{LeftCtrl};1_");
            return true;
        }
        var seq = KeySequence(keyData);
        if (seq != null) { Send(seq); return true; }
        // Everything else (printable chars, AltGr) arrives via WM_CHAR → OnKeyPress.
        // Do not call base: menu shortcuts like Ctrl+N must not steal terminal keys.
        if ((mods & Keys.Alt) != 0 && (mods & Keys.Control) == 0) return true;
        return false;
    }

    public event Action PasteRequested;
    public event Action<int> FontSizeChanged;

    public void ChangeFontSize(int delta)
    {
        SetFont(_fontFamily, _fontPx + delta);
        FontSizeChanged?.Invoke((int)_fontPx);
    }

    string KeySequence(Keys keyData)
    {
        var k = keyData & Keys.KeyCode;
        bool sh = (keyData & Keys.Shift) != 0, ct = (keyData & Keys.Control) != 0, al = (keyData & Keys.Alt) != 0;
        int m = 1 + (sh ? 1 : 0) + (al ? 2 : 0) + (ct ? 4 : 0);
        string Cur(char f) => m > 1 ? $"\x1b[1;{m}{f}" : (Emu.AppCursor ? $"\x1bO{f}" : $"\x1b[{f}");
        string Tilde(int n) => m > 1 ? $"\x1b[{n};{m}~" : $"\x1b[{n}~";
        string Fn(char f) => m > 1 ? $"\x1b[1;{m}{f}" : $"\x1bO{f}";
        switch (k)
        {
            case Keys.Up: return Cur('A');
            case Keys.Down: return Cur('B');
            case Keys.Right: return Cur('C');
            case Keys.Left: return Cur('D');
            case Keys.Home: return Cur('H');
            case Keys.End: return Cur('F');
            case Keys.Insert: return Tilde(2);
            case Keys.Delete: return Tilde(3);
            case Keys.PageUp: return Tilde(5);
            case Keys.PageDown: return Tilde(6);
            case Keys.F1: return Fn('P');
            case Keys.F2: return Fn('Q');
            case Keys.F3: return Fn('R');
            case Keys.F4: return Fn('S');
            case Keys.F5: return Tilde(15);
            case Keys.F6: return Tilde(17);
            case Keys.F7: return Tilde(18);
            case Keys.F8: return Tilde(19);
            case Keys.F9: return Tilde(20);
            case Keys.F10: return Tilde(21);
            case Keys.F12: return Tilde(24);
            case Keys.Back: return (al ? "\x1b" : "") + (ct ? "\x08" : "\x7f");
            case Keys.Tab: return sh ? "\x1b[Z" : null;
            case Keys.Enter: return al ? "\x1b\r" : null;
            case Keys.Escape: return "\x1b";
        }
        if (ct && !al)
        {
            if (k is >= Keys.A and <= Keys.Z && !sh) return ((char)(k - Keys.A + 1)).ToString();
            switch (k)
            {
                case Keys.Space: case Keys.D2: return "\0";
                case Keys.OemOpenBrackets: return "\x1b";
                case Keys.OemPipe: case Keys.OemBackslash: return "\x1c";
                case Keys.OemCloseBrackets: return "\x1d";
                case Keys.D6: return "\x1e";
                case Keys.OemQuestion: case Keys.OemMinus when sh: return "\x1f";
            }
        }
        if (al && !ct)
        {
            var ch = CharFromKey(keyData & ~Keys.Alt);
            if (ch != null) return "\x1b" + ch;
        }
        return null;
    }

    static string CharFromKey(Keys keyData)
    {
        var state = new byte[256];
        if ((keyData & Keys.Shift) != 0) state[0x10] = 0x80;
        if (Control.IsKeyLocked(Keys.CapsLock)) state[0x14] = 1;
        var sb = new StringBuilder(4);
        int vk = (int)(keyData & Keys.KeyCode);
        int r = ToUnicodeEx((uint)vk, MapVirtualKey((uint)vk, 0), state, sb, sb.Capacity, 0, GetKeyboardLayout(0));
        return r > 0 ? sb.ToString(0, r) : null;
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        e.Handled = true;
        char c = e.KeyChar;
        if (c == '\b') return; // handled as DEL in ProcessCmdKey
        Send(c.ToString());
    }

    public void Paste(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        text = SanitizePaste(text.Replace("\r\n", "\r").Replace('\n', '\r'));
        if (text.Length == 0) return;
        if (Emu.BracketedPaste) text = "\x1b[200~" + text + "\x1b[201~";
        Send(text);
    }

    /// <summary>
    /// Drops control characters (ESC, C1, etc.) from pasted text, keeping tab and Enter. Without this a copied
    /// "\e[201~" (even split as "\e[20\e[201~1~") ends bracketed paste early and the rest runs as typed commands.
    /// </summary>
    public static string SanitizePaste(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (c is '\t' or '\r' || (c >= 0x20 && c != 0x7f && !(c >= 0x80 && c <= 0x9f))) sb.Append(c);
        return sb.ToString();
    }

    // ================================================================ selection

    bool HasSelection => _selA >= 0 && (_selA != _selB || _selAc != _selBc);
    (long line, int col) SelStart => (_selA < _selB || (_selA == _selB && _selAc <= _selBc)) ? (_selA, _selAc) : (_selB, _selBc);
    (long line, int col) SelEnd => (_selA < _selB || (_selA == _selB && _selAc <= _selBc)) ? (_selB, _selBc) : (_selA, _selAc);

    bool IsSel(long gl, int x)
    {
        var s = SelStart; var e = SelEnd;
        if (gl < s.line || gl > e.line) return false;
        if (s.line == e.line) return x >= s.col && x < e.col;
        if (gl == s.line) return x >= s.col;
        if (gl == e.line) return x < e.col;
        return true;
    }

    public void ClearSelection() { if (_selA >= 0) { _selA = _selB = -1; Invalidate(); } }

    public string SelectedText()
    {
        if (!HasSelection) return "";
        lock (Emu.Sync)
        {
            var s = SelStart; var e = SelEnd;
            long ev = Emu.Scroll.Evicted;
            var sb = new StringBuilder();
            for (long gl = s.line; gl <= e.line; gl++)
            {
                int abs = (int)(gl - ev);
                if (abs < 0 || abs >= Emu.TotalLines) continue;
                int from = gl == s.line ? s.col : 0, to = gl == e.line ? e.col : Emu.Cols;
                var t = Emu.LineText(abs, from, to);
                bool wrapped = Emu.IsWrapped(abs);
                sb.Append(wrapped && gl != e.line ? t : t.TrimEnd());
                if (gl != e.line && !wrapped) sb.Append("\r\n");
            }
            return sb.ToString();
        }
    }

    public void Copy()
    {
        var t = SelectedText();
        if (t.Length > 0) try { Clipboard.SetText(t); } catch { }
    }

    public void SelectAll()
    {
        lock (Emu.Sync)
        {
            long ev = Emu.Scroll.Evicted;
            _selA = ev; _selAc = 0; _selB = ev + Emu.TotalLines - 1; _selBc = Emu.Cols;
        }
        Invalidate();
    }

    public void ClearScreen() { Emu.ClearAll(); Send("\x0c", true); OnEmuChanged(); }

    (long gl, int col, int abs) CellAt(Point p)
    {
        int col = Math.Clamp((int)((p.X - PadX + _cw / 3) / _cw), 0, Emu.Cols);
        int row = Math.Clamp((p.Y - PadY) / _ch, 0, Emu.Rows - 1);
        int abs = Emu.TotalLines - Emu.Rows - _offset + row;
        return (abs + Emu.Scroll.Evicted, col, abs);
    }

    static bool IsWordChar(char c) => !char.IsWhiteSpace(c) && "\"'()[]{}<>|,;`".IndexOf(c) < 0;

    void SelectWord(long gl, int abs, int col)
    {
        var t = Emu.LineText(abs);
        if (col >= t.Length || !IsWordChar(t[Math.Min(col, t.Length - 1)])) return;
        int a = col, b = col;
        while (a > 0 && IsWordChar(t[a - 1])) a--;
        while (b < t.Length && IsWordChar(t[b])) b++;
        _selA = _selB = gl; _selAc = a; _selBc = b;
    }

    // ================================================================ mouse

    bool MouseReporting => Emu.MouseMode != 0 && (ModifierKeys & Keys.Shift) == 0;

    void ReportMouse(int button, bool press, Point p, bool motion)
    {
        int col = Math.Clamp((int)((p.X - PadX) / _cw), 0, Emu.Cols - 1), row = Math.Clamp((p.Y - PadY) / _ch, 0, Emu.Rows - 1);
        int b = button;
        if (motion) b += 32;
        var mods = ModifierKeys;
        if ((mods & Keys.Shift) != 0) b += 4;
        if ((mods & Keys.Alt) != 0) b += 8;
        if ((mods & Keys.Control) != 0) b += 16;
        if (Emu.SgrMouse) Send($"\x1b[<{b};{col + 1};{row + 1}{(press ? 'M' : 'm')}", false);
        else
        {
            if (!press) b = 3 + (b & ~3 & ~32) + (motion ? 32 : 0);
            if (col > 222 || row > 222) return;
            Send("\x1b[M" + (char)(32 + b) + (char)(33 + col) + (char)(33 + row), false);
        }
    }

    static int Btn(MouseButtons b) => b switch { MouseButtons.Left => 0, MouseButtons.Middle => 1, MouseButtons.Right => 2, _ => -1 };

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (!Focused) Focus();
        UserActivated?.Invoke();
        if (MouseReporting && Btn(e.Button) >= 0)
        {
            _mouseButtonDown = Btn(e.Button);
            ReportMouse(_mouseButtonDown, true, e.Location, false);
            return;
        }
        if (e.Button == MouseButtons.Left)
        {
            var (gl, col, abs) = CellAt(e.Location);
            if ((ModifierKeys & Keys.Control) != 0) { TryOpenLink(abs, (int)((e.X - PadX) / _cw)); return; }
            bool near = Math.Abs(e.X - _lastClickPt.X) < 4 && Math.Abs(e.Y - _lastClickPt.Y) < 4;
            _clickCount = (DateTime.Now - _lastClick).TotalMilliseconds < SystemInformation.DoubleClickTime && near ? _clickCount + 1 : 1;
            _lastClick = DateTime.Now; _lastClickPt = e.Location;
            lock (Emu.Sync)
            {
                if (_clickCount == 2) SelectWord(gl, abs, (int)((e.X - PadX) / _cw));
                else if (_clickCount >= 3) { _selA = _selB = gl; _selAc = 0; _selBc = Emu.Cols; }
                else if ((ModifierKeys & Keys.Shift) != 0 && _selA >= 0) { _selB = gl; _selBc = col; }
                else { _selA = _selB = gl; _selAc = _selBc = col; }
            }
            _selecting = _clickCount == 1;
            if (_clickCount >= 2 && CopyOnSelect) Copy();
            Invalidate();
        }
        else if (e.Button == MouseButtons.Middle) PasteRequested?.Invoke();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (MouseReporting)
        {
            if ((Emu.MouseMode == 1002 && _mouseButtonDown >= 0) || Emu.MouseMode == 1003)
                ReportMouse(_mouseButtonDown >= 0 ? _mouseButtonDown : 3, true, e.Location, true);
            return;
        }
        if (_selecting && e.Button == MouseButtons.Left)
        {
            if (e.Y < 0) ScrollView(1);
            else if (e.Y > ClientSize.Height) ScrollView(-1);
            var (gl, col, _) = CellAt(new Point(e.X, Math.Clamp(e.Y, 0, ClientSize.Height - 1)));
            if (gl != _selB || col != _selBc) { _selB = gl; _selBc = col; Invalidate(); }
        }
        bool ctrl = (ModifierKeys & Keys.Control) != 0;
        var hl = ctrl ? LinkAt(e.Location) : (ushort)0;
        if (hl != _hoverLink) { _hoverLink = hl; Invalidate(); }
        Cursor = ctrl ? Cursors.Hand : Cursors.IBeam;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (MouseReporting && _mouseButtonDown >= 0)
        {
            ReportMouse(_mouseButtonDown, false, e.Location, false);
            _mouseButtonDown = -1;
            return;
        }
        _mouseButtonDown = -1;
        if (e.Button == MouseButtons.Left && _selecting)
        {
            _selecting = false;
            if (HasSelection && CopyOnSelect) Copy();
        }
        else if (e.Button == MouseButtons.Right)
        {
            if (RightClickPaste && !HasSelection) PasteRequested?.Invoke();
            else ContextMenuRequested?.Invoke(HasSelection);
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int lines = Math.Max(1, Math.Abs(e.Delta) / 120) * 3;
        if (MouseReporting)
        {
            for (int i = 0; i < lines / 3; i++) ReportMouse(e.Delta > 0 ? 64 : 65, true, e.Location, false);
            return;
        }
        if (Emu.AltActive)
        {
            var seq = Emu.AppCursor ? (e.Delta > 0 ? "\x1bOA" : "\x1bOB") : (e.Delta > 0 ? "\x1b[A" : "\x1b[B");
            Send(string.Concat(Enumerable.Repeat(seq, lines)), false);
            return;
        }
        ScrollView(e.Delta > 0 ? lines : -lines);
    }

    static readonly Regex UrlRx = new(@"(https?|ftp)://[^\s""'<>()\[\]]+", RegexOptions.Compiled);

    ushort LinkAt(Point p)
    {
        lock (Emu.Sync)
        {
            var (_, col, abs) = CellAt(p);
            if (abs < 0 || abs >= Emu.TotalLines) return 0;
            var cells = Emu.GetLine(abs, new Cell[Emu.Cols], out _);
            int c = Math.Clamp((int)((p.X - PadX) / _cw), 0, cells.Length - 1);
            return cells[c].Link;
        }
    }

    void TryOpenLink(int abs, int col)
    {
        string t;
        lock (Emu.Sync)
        {
            var cells = Emu.GetLine(abs, new Cell[Emu.Cols], out _);
            if (col >= 0 && col < cells.Length && cells[col].Link != 0)
            {
                var id = cells[col].Link;
                var uri = Emu.LinkUri(id);
                if (!string.IsNullOrEmpty(uri))
                {
                    // the text the server shows for this link (cells of the line carrying the same link id)
                    int a = col, b = col;
                    while (a > 0 && cells[a - 1].Link == id) a--;
                    while (b + 1 < cells.Length && cells[b + 1].Link == id) b++;
                    var shown = Emu.LineText(abs, a, b + 1).Trim();
                    LinkClicked?.Invoke(uri, shown);
                    return;
                }
            }
            t = Emu.LineText(abs);
        }
        foreach (Match m in UrlRx.Matches(t))
            if (col >= m.Index && col < m.Index + m.Length) { LinkClicked?.Invoke(m.Value.TrimEnd('.', ','), null); return; }
    }

    // ================================================================ find

    int _findPos = -1;

    public void ShowFind()
    {
        _findPanel.Visible = true;
        _findPanel.BringToFront();
        var sel = SelectedText();
        if (sel.Length > 0 && !sel.Contains('\n')) _findBox.Text = sel;
        _findBox.Focus(); _findBox.SelectAll();
    }

    void HideFind() { _findPanel.Visible = false; Focus(); }

    void FindNext(bool up)
    {
        var q = _findBox.Text;
        if (q.Length == 0) return;
        lock (Emu.Sync)
        {
            int total = Emu.TotalLines;
            int start = _findPos >= 0 ? _findPos + (up ? -1 : 1) : (up ? total - 1 : 0);
            for (int i = 0; i < total; i++)
            {
                int abs = up ? start - i : start + i;
                if (abs < 0 || abs >= total) break;
                var t = Emu.LineText(abs);
                int idx = t.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
                if (idx < 0) continue;
                _findPos = abs;
                long ev = Emu.Scroll.Evicted;
                _selA = _selB = abs + ev; _selAc = idx; _selBc = idx + q.Length;
                int first = total - Emu.Rows - _offset;
                if (abs < first || abs >= first + Emu.Rows) _offset = Math.Clamp(total - Emu.Rows - abs + Emu.Rows / 2, 0, Math.Max(0, total - Emu.Rows));
                break;
            }
        }
        UpdateScrollbar();
        Invalidate();
    }

    // ================================================================ cleanup & interop

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _blink.Dispose(); _resizeDebounce.Dispose();
            _r.Dispose();
        }
        base.Dispose(disposing);
    }

    [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, StringBuilder buf, int size, uint flags, IntPtr hkl);
}
