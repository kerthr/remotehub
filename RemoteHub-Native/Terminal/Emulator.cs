using System.Globalization;
using System.Text;

namespace RemoteHub.Terminal;

/// <summary>One screen cell. Colors: -1 = default, 0..255 = palette, TrueColor flag | 0xRRGGBB.</summary>
public struct Cell
{
    public int Ch;      // code point, or ClusterBase + id for multi-codepoint graphemes
    public int Fg;
    public int Bg;
    public int Ul;      // underline colour: 0 = same as text, palette+1, or TrueColor|rgb
    public ushort Fl;
    public ushort Link; // OSC 8 hyperlink id (0 = none)

    public const int TrueColor = 0x1000000;
    public const int ClusterBase = 0x110000;
    public static readonly Cell Blank = new() { Ch = 0, Fg = -1, Bg = -1, Fl = 0 };
}

public static class CF
{
    public const ushort Bold = 1, Dim = 2, Italic = 4, Underline = 8, Blink = 16, Inverse = 32, Invisible = 64, Strike = 128, Wide = 256, WideCont = 512;
    public const int UlShift = 10;
    public const ushort UlMask = 7 << UlShift;   // 1 single, 2 double, 3 curly, 4 dotted, 5 dashed
    public const ushort StyleMask = Bold | Dim | Italic | Underline | Blink | Inverse | Invisible | Strike | UlMask;
    public static int UlStyle(ushort fl) => (fl & Underline) == 0 ? 0 : Math.Max(1, (fl & UlMask) >> UlShift);
}

public sealed class Line
{
    public Cell[] C;
    public bool Wrapped;
    public Line(int cols, in Cell blank) { C = new Cell[cols]; Array.Fill(C, blank); }
}

/// <summary>Scrollback line stored compactly: text + attribute runs (≈ 3-5x smaller than raw cells).</summary>
public sealed class StoredLine
{
    public string Text;
    public Run[] Runs;
    public bool Wrapped;

    public readonly struct Run
    {
        public readonly ushort Start; public readonly ushort Fl; public readonly ushort Link; public readonly int Fg, Bg, Ul;
        public Run(int start, int fg, int bg, ushort fl, int ul, ushort link) { Start = (ushort)start; Fg = fg; Bg = bg; Fl = fl; Ul = ul; Link = link; }
    }

    static readonly Run[] NoRuns = Array.Empty<Run>();

    public static StoredLine From(Line l)
    {
        var c = l.C;
        int end = c.Length;
        while (end > 0 && (c[end - 1].Ch == 0 || c[end - 1].Ch == ' ') && c[end - 1].Bg == -1 && c[end - 1].Link == 0 && (c[end - 1].Fl & (CF.Inverse | CF.Underline | CF.Strike)) == 0) end--;
        var sb = new StringBuilder(end);
        List<Run> runs = null;
        int pf = -1, pb = -1, pu = 0; ushort pl = 0, pk = 0;
        for (int i = 0; i < end; i++)
        {
            ref var x = ref c[i];
            if ((x.Fl & CF.WideCont) != 0) sb.Append('￿');
            else if (x.Ch == 0) sb.Append(' ');
            else if (x.Ch >= Cell.ClusterBase) { sb.Append('\uFFFE'); sb.Append((char)(x.Ch - Cell.ClusterBase)); }
            else if (x.Ch > 0xFFFF) sb.Append(char.ConvertFromUtf32(x.Ch));
            else sb.Append((char)x.Ch);
            ushort fl = (ushort)(x.Fl & CF.StyleMask);
            if (x.Fg != pf || x.Bg != pb || fl != pl || x.Ul != pu || x.Link != pk)
            {
                (runs ??= new List<Run>()).Add(new Run(i, x.Fg, x.Bg, fl, x.Ul, x.Link));
                pf = x.Fg; pb = x.Bg; pl = fl; pu = x.Ul; pk = x.Link;
            }
        }
        return new StoredLine { Text = sb.ToString(), Runs = runs?.ToArray() ?? NoRuns, Wrapped = l.Wrapped };
    }

    /// <summary>Expands into dest (length = cols). Returns nothing; unused cells become blank.</summary>
    public void Expand(Cell[] dest)
    {
        Array.Fill(dest, Cell.Blank);
        int col = 0, ri = -1;
        int fg = -1, bg = -1, ul = 0; ushort fl = 0, lk = 0;
        var t = Text;
        void Adv() { while (ri + 1 < Runs.Length && Runs[ri + 1].Start <= col) { ri++; fg = Runs[ri].Fg; bg = Runs[ri].Bg; fl = Runs[ri].Fl; ul = Runs[ri].Ul; lk = Runs[ri].Link; } }
        for (int i = 0; i < t.Length && col < dest.Length; i++)
        {
            Adv();
            char ch = t[i];
            int cp = ch;
            if (ch == '\uFFFE' && i + 1 < t.Length) { cp = Cell.ClusterBase + t[i + 1]; i++; }
            else if (char.IsHighSurrogate(ch) && i + 1 < t.Length) { cp = char.ConvertToUtf32(ch, t[i + 1]); i++; }
            if (ch == '\uFFFF')
            {
                dest[col] = new Cell { Ch = 0, Fg = fg, Bg = bg, Ul = ul, Link = lk, Fl = (ushort)(fl | CF.WideCont) };
                if (col > 0) dest[col - 1].Fl |= CF.Wide;
            }
            else dest[col] = new Cell { Ch = cp == ' ' ? 0 : cp, Fg = fg, Bg = bg, Ul = ul, Link = lk, Fl = fl };
            col++;
        }
        for (; col < dest.Length && ri + 1 < Runs.Length; col++)
        {
            Adv();
            dest[col] = new Cell { Ch = 0, Fg = fg, Bg = bg, Ul = ul, Link = lk, Fl = fl };
        }
    }
}

public sealed class Scrollback
{
    StoredLine[] _a; int _start;
    public int Count { get; private set; }
    public long Evicted { get; private set; }
    public int Capacity => _a.Length;

    public Scrollback(int cap) { _a = new StoredLine[Math.Max(1, cap)]; }

    public void Add(StoredLine l)
    {
        if (Count < _a.Length) { _a[(_start + Count) % _a.Length] = l; Count++; }
        else { _a[_start] = l; _start = (_start + 1) % _a.Length; Evicted++; }
    }

    public StoredLine this[int i] => _a[(_start + i) % _a.Length];

    public StoredLine RemoveLast()
    {
        if (Count == 0) return null;
        int idx = (_start + Count - 1) % _a.Length;
        var l = _a[idx]; _a[idx] = null; Count--;
        return l;
    }

    public void Clear() { Array.Clear(_a); _start = 0; Count = 0; }
}

/// <summary>xterm-compatible terminal state machine (VT100/VT220/xterm subset used by real-world software).</summary>
public sealed class Emulator
{
    public readonly object Sync = new();
    public int Cols { get; private set; }
    public int Rows { get; private set; }
    Line[] _main, _alt;
    public bool AltActive { get; private set; }
    public Line[] Screen => AltActive ? _alt : _main;
    public readonly Scrollback Scroll;

    public int X, Y;
    bool _wrapPending;
    Cell _pen = Cell.Blank;
    int _top, _bottom;
    bool[] _tabs;

    // modes
    public bool AppCursor, AppKeypad, CursorVisible = true, BracketedPaste, FocusEvents, SgrMouse, ReverseVideo;
    /// <summary>
    /// Win32 input mode (?9001), asked for by the Windows console host (ConPTY). Keys may then be sent with their
    /// virtual key code, which keeps Ctrl+letter working with a non-Latin keyboard layout. Not reset by RIS:
    /// conhost asks only once, at start.
    /// </summary>
    public bool Win32Input;
    public int MouseMode; // 0, 9 (X10), 1000, 1002, 1003
    bool _origin, _autoWrap = true, _insert;
    public int CursorShape; // 0 = default (from settings), 1/2 block, 3/4 underline, 5/6 bar

    // charsets
    readonly char[] _g = { 'B', 'B' };
    int _gl;

    // saved cursor
    struct Saved { public int X, Y; public Cell Pen; public bool Origin, Wrap; public char G0, G1; public int Gl; }
    Saved _saved, _savedAlt;

    /// <summary>Bumped on every change; the renderer repaints when it differs.</summary>
    public int Version;
    public event Action<string> Respond;
    public event Action<string> TitleChanged;
    public event Action Bell;
    int _lastPrinted = ' ';

    // grapheme clusters (emoji ZWJ sequences, skin tones, flags, combining marks) and OSC 8 links
    readonly List<string> _clusters = new();
    readonly Dictionary<string, int> _clusterIds = new();
    readonly List<string> _links = new() { "" };
    readonly Dictionary<string, int> _linkIds = new();

    public string CellText(int ch) => ch >= Cell.ClusterBase
        ? (ch - Cell.ClusterBase < _clusters.Count ? _clusters[ch - Cell.ClusterBase] : "?")
        : ch == 0 ? " " : char.ConvertFromUtf32(ch);

    public string LinkUri(int id) => id > 0 && id < _links.Count ? _links[id] : null;

    int InternCluster(string s)
    {
        if (_clusterIds.TryGetValue(s, out var id)) return Cell.ClusterBase + id;
        if (_clusters.Count >= 65000) return -1;
        id = _clusters.Count; _clusters.Add(s); _clusterIds[s] = id;
        return Cell.ClusterBase + id;
    }

    const int MaxCluster = 32, MaxLinks = 8192, MaxLinkLength = 2048;

    ushort InternLink(string uri)
    {
        if (string.IsNullOrEmpty(uri) || uri.Length > MaxLinkLength) return 0;
        if (_linkIds.TryGetValue(uri, out var id)) return (ushort)id;
        if (_links.Count >= MaxLinks) return 0;
        id = _links.Count; _links.Add(uri); _linkIds[uri] = id;
        return (ushort)id;
    }

    // last printed glyph (for attaching combining marks / ZWJ / modifiers)
    int _lpX = -1, _lpY, _lpAfterX, _lpAfterY; bool _lpWrap, _zwj, _lpRI;
    bool LastValid => _lpX >= 0 && X == _lpAfterX && Y == _lpAfterY && _wrapPending == _lpWrap && _lpY < Rows && _lpX < Cols;

    public Emulator(int cols, int rows, int scrollback)
    {
        Cols = Math.Max(2, cols); Rows = Math.Max(2, rows);
        Scroll = new Scrollback(scrollback);
        _main = NewScreen(); _alt = NewScreen();
        _top = 0; _bottom = Rows - 1;
        ResetTabs();
    }

    Line[] NewScreen()
    {
        var s = new Line[Rows];
        for (int i = 0; i < Rows; i++) s[i] = new Line(Cols, Cell.Blank);
        return s;
    }

    void ResetTabs()
    {
        _tabs = new bool[Cols];
        for (int i = 8; i < Cols; i += 8) _tabs[i] = true;
    }

    Cell EraseCell => new() { Ch = 0, Fg = -1, Bg = _pen.Bg, Fl = 0 };

    // ================================================================ parser

    enum St { Ground, Esc, EscInter, Csi, CsiIgnore, Osc, OscEsc, Str, StrEsc }
    St _st;
    readonly int[] _p = new int[32];
    readonly bool[] _sub = new bool[32];
    int _pc; bool _pHas;
    char _prefix, _inter;
    readonly StringBuilder _osc = new();
    char _pendingHigh;

    public void Feed(string s)
    {
        lock (Sync)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                int cp = c;
                if (_pendingHigh != 0)
                {
                    if (char.IsLowSurrogate(c)) cp = char.ConvertToUtf32(_pendingHigh, c);
                    _pendingHigh = '\0';
                }
                else if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { cp = char.ConvertToUtf32(c, s[i + 1]); i++; }
                    else { _pendingHigh = c; continue; }
                }
                Step(cp);
            }
            Version++;
        }
    }

    void Step(int c)
    {
        // C0 controls are executed in most states
        if (c < 0x20 || c == 0x7f)
        {
            if (_st == St.Osc || _st == St.OscEsc)
            {
                if (c == 7) { EndOsc(); return; }
                if (c == 0x1b) { _st = St.OscEsc; return; }
                return;
            }
            if (_st == St.Str || _st == St.StrEsc)
            {
                if (c == 0x1b) _st = St.StrEsc; else if (c == 7) _st = St.Ground;
                return;
            }
            if (c == 0x1b) { _st = St.Esc; _inter = '\0'; return; }
            if (c == 0x18 || c == 0x1a) { _st = St.Ground; return; }
            Control(c);
            return;
        }
        switch (_st)
        {
            case St.Ground: Print(c); break;
            case St.Esc:
                if (c >= 0x20 && c <= 0x2f) { _inter = (char)c; _st = St.EscInter; }
                else if (c == '[') { _st = St.Csi; _pc = 0; _pHas = false; _prefix = '\0'; _inter = '\0'; Array.Clear(_p); Array.Clear(_sub); }
                else if (c == ']') { _st = St.Osc; _osc.Clear(); }
                else if (c is 'P' or 'X' or '^' or '_') _st = St.Str;
                else { _st = St.Ground; EscDispatch((char)c); }
                break;
            case St.EscInter:
                if (c >= 0x20 && c <= 0x2f) break;
                _st = St.Ground;
                EscInterDispatch(_inter, (char)c);
                break;
            case St.Csi:
                if (c >= '0' && c <= '9')
                {
                    if (_pc == 0) _pc = 1;
                    _p[_pc - 1] = Math.Min(_p[_pc - 1] * 10 + (c - '0'), 99999);
                    _pHas = true;
                }
                else if (c == ';' || c == ':')
                {
                    if (_pc == 0) _pc = 1;
                    if (_pc < _p.Length) { _pc++; _sub[_pc - 1] = c == ':'; }
                }
                else if (c >= 0x3c && c <= 0x3f) { if (_pc == 0 && !_pHas) _prefix = (char)c; else _st = St.CsiIgnore; }
                else if (c >= 0x20 && c <= 0x2f) _inter = (char)c;
                else if (c >= 0x40 && c <= 0x7e) { _st = St.Ground; CsiDispatch((char)c); }
                else _st = St.CsiIgnore;
                break;
            case St.CsiIgnore:
                if (c >= 0x40 && c <= 0x7e) _st = St.Ground;
                break;
            case St.Osc:
                if (_osc.Length < 4096) { if (c > 0xFFFF) _osc.Append(char.ConvertFromUtf32(c)); else _osc.Append((char)c); }
                break;
            case St.OscEsc:
                EndOsc();
                if (c != '\\') { _st = St.Esc; Step(c); }
                break;
            case St.Str: break;
            case St.StrEsc: _st = c == '\\' ? St.Ground : St.Str; break;
        }
    }

    void EndOsc()
    {
        _st = St.Ground;
        var s = _osc.ToString();
        int semi = s.IndexOf(';');
        if (semi <= 0) return;
        var code = s[..semi];
        if (code is "0" or "2")
        {
            var t = new string(s[(semi + 1)..].Where(ch => !char.IsControl(ch)).Take(256).ToArray());
            TitleChanged?.Invoke(t);
        }
        else if (code == "8")
        {
            var rest = s[(semi + 1)..];
            int p2 = rest.IndexOf(';');
            _pen.Link = InternLink(p2 >= 0 ? rest[(p2 + 1)..] : "");
        }
    }

    int P(int i, int def) => i < _pc && _p[i] != 0 ? _p[i] : def;
    int P0(int i) => i < _pc ? _p[i] : 0;

    void Control(int c)
    {
        switch (c)
        {
            case 7: Bell?.Invoke(); break;
            case 8: if (X > 0) { if (_wrapPending) _wrapPending = false; else X--; } else _wrapPending = false; break;
            case 9: Tab(1); break;
            case 10: case 11: case 12: LineFeed(); break;
            case 13: X = 0; _wrapPending = false; break;
            case 14: _gl = 1; break;
            case 15: _gl = 0; break;
        }
    }

    // ================================================================ printing

    static readonly int[] DecGraphics =
    {
        0x00A0, 0x25C6, 0x2592, 0x2409, 0x240C, 0x240D, 0x240A, 0x00B0, 0x00B1, 0x2424, 0x240B, 0x2518, 0x2510, 0x250C, 0x2514, 0x253C,
        0x23BA, 0x23BB, 0x2500, 0x23BC, 0x23BD, 0x251C, 0x2524, 0x2534, 0x252C, 0x2502, 0x2264, 0x2265, 0x03C0, 0x2260, 0x00A3, 0x00B7
    };

    static readonly HashSet<int> WideBmpEmoji = new()
    {
        0x231A, 0x231B, 0x23E9, 0x23EA, 0x23EB, 0x23EC, 0x23F0, 0x23F3, 0x25FD, 0x25FE, 0x2614, 0x2615,
        0x2648, 0x2649, 0x264A, 0x264B, 0x264C, 0x264D, 0x264E, 0x264F, 0x2650, 0x2651, 0x2652, 0x2653,
        0x267F, 0x2693, 0x26A1, 0x26AA, 0x26AB, 0x26BD, 0x26BE, 0x26C4, 0x26C5, 0x26CE, 0x26D4, 0x26EA,
        0x26F2, 0x26F3, 0x26F5, 0x26FA, 0x26FD, 0x2705, 0x270A, 0x270B, 0x2728, 0x274C, 0x274E, 0x2753,
        0x2754, 0x2755, 0x2757, 0x2795, 0x2796, 0x2797, 0x27B0, 0x27BF, 0x2B1B, 0x2B1C, 0x2B50, 0x2B55
    };

    public static int CharWidth(int cp)
    {
        if (cp < 0x300) return 1;
        if (cp is 0x200D or >= 0xFE00 and <= 0xFE0F or >= 0x1F3FB and <= 0x1F3FF or >= 0xE0020 and <= 0xE007F) return 0;
        if (cp < 0x10000 ? WideBmpEmoji.Contains(cp) : cp is 0x1F004 or 0x1F0CF or 0x1F18E or >= 0x1F191 and <= 0x1F19A or >= 0x1F200 and <= 0x1F2FF
            or >= 0x1F7E0 and <= 0x1F7EB or >= 0x1F90C and <= 0x1F9FF or >= 0x1FA70 and <= 0x1FAFF) return 2;
        if (cp is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0x303E or >= 0x3041 and <= 0x33FF or >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0x9FFF or >= 0xA000 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF
            or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F300 and <= 0x1F64F
            or >= 0x1F680 and <= 0x1F6FF or >= 0x1F900 and <= 0x1F9FF or >= 0x20000 and <= 0x3FFFD) return 2;
        if (cp is >= 0x200B and <= 0x200F or >= 0xFE00 and <= 0xFE0F) return 0;
        var cat = CharUnicodeInfo.GetUnicodeCategory(cp);
        return cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format ? 0 : 1;
    }

    void Print(int cp)
    {
        if (_g[_gl] == '0' && cp >= 0x5f && cp <= 0x7e) cp = DecGraphics[cp - 0x5f];
        int w = CharWidth(cp);
        bool ri = cp is >= 0x1F1E6 and <= 0x1F1FF;
        if ((w == 0 || _zwj || (ri && _lpRI)) && LastValid)
        {
            AttachToLast(cp, ri);
            return;
        }
        if (w == 0) return;
        _zwj = false;
        _lastPrinted = cp;
        var scr = Screen;
        if (_wrapPending)
        {
            if (_autoWrap) { scr[Y].Wrapped = true; X = 0; LineFeed(); }
            _wrapPending = false;
        }
        if (w == 2 && X >= Cols - 1)
        {
            if (!_autoWrap) return;
            scr[Y].C[X] = EraseCell; scr[Y].Wrapped = true; X = 0; LineFeed();
        }
        var line = Screen[Y].C;
        if (_insert)
        {
            Array.Copy(line, X, line, X + w, Cols - X - w);
        }
        FixWide(line, X);
        if (w == 2) FixWide(line, X + 1);
        line[X] = new Cell { Ch = cp, Fg = _pen.Fg, Bg = _pen.Bg, Ul = _pen.Ul, Link = _pen.Link, Fl = (ushort)(_pen.Fl | (w == 2 ? CF.Wide : 0)) };
        if (w == 2) line[X + 1] = new Cell { Ch = 0, Fg = _pen.Fg, Bg = _pen.Bg, Ul = _pen.Ul, Link = _pen.Link, Fl = (ushort)(_pen.Fl | CF.WideCont) };
        _lpX = X; _lpY = Y; _lpRI = ri;
        X += w;
        if (X >= Cols) { X = Cols - 1; _wrapPending = true; }
        _lpAfterX = X; _lpAfterY = Y; _lpWrap = _wrapPending;
    }

    void AttachToLast(int cp, bool ri)
    {
        ref var cell = ref Screen[_lpY].C[_lpX];
        // a real grapheme is a handful of code points; without a cap "a" + 60 000 combining marks makes 60 000
        // ever longer cluster strings (gigabytes) and a server could crash the program with one `cat`
        var cur = CellText(cell.Ch);
        if (cur.Length >= MaxCluster) { _zwj = false; _lpRI = false; return; }
        int id = InternCluster(cur + char.ConvertFromUtf32(cp));
        if (id > 0) cell.Ch = id;
        _zwj = cp == 0x200D;
        bool widen = cp == 0xFE0F || (ri && _lpRI);
        _lpRI = false;
        if (widen && (cell.Fl & CF.Wide) == 0 && _lpX + 1 < Cols)
        {
            var line = Screen[_lpY].C;
            FixWide(line, _lpX + 1);
            cell.Fl |= CF.Wide;
            line[_lpX + 1] = new Cell { Ch = 0, Fg = cell.Fg, Bg = cell.Bg, Ul = cell.Ul, Link = cell.Link, Fl = (ushort)((cell.Fl & ~CF.Wide) | CF.WideCont) };
            if (!_wrapPending && X == _lpX + 1)
            {
                X = _lpX + 2;
                if (X >= Cols) { X = Cols - 1; _wrapPending = true; }
            }
            _lpAfterX = X; _lpAfterY = Y; _lpWrap = _wrapPending;
        }
    }

    void FixWide(Cell[] line, int x)
    {
        if (x < 0 || x >= line.Length) return;
        if ((line[x].Fl & CF.WideCont) != 0 && x > 0) line[x - 1] = EraseCell;
        if ((line[x].Fl & CF.Wide) != 0 && x + 1 < line.Length) line[x + 1] = EraseCell;
    }

    // ================================================================ movement & scrolling

    void LineFeed()
    {
        _wrapPending = false;
        if (Y == _bottom) ScrollUp(1);
        else if (Y < Rows - 1) Y++;
    }

    void ReverseIndex()
    {
        _wrapPending = false;
        if (Y == _top) ScrollDown(1);
        else if (Y > 0) Y--;
    }

    void ScrollUp(int n)
    {
        var scr = Screen;
        n = Math.Min(n, _bottom - _top + 1);
        for (int k = 0; k < n; k++)
        {
            var removed = scr[_top];
            if (!AltActive && _top == 0) Scroll.Add(StoredLine.From(removed));
            Array.Copy(scr, _top + 1, scr, _top, _bottom - _top);
            removed.Wrapped = false;
            Array.Fill(removed.C, EraseCell);
            scr[_bottom] = removed;
        }
    }

    void ScrollDown(int n)
    {
        var scr = Screen;
        n = Math.Min(n, _bottom - _top + 1);
        for (int k = 0; k < n; k++)
        {
            var removed = scr[_bottom];
            Array.Copy(scr, _top, scr, _top + 1, _bottom - _top);
            removed.Wrapped = false;
            Array.Fill(removed.C, EraseCell);
            scr[_top] = removed;
        }
    }

    void Tab(int n)
    {
        for (int k = 0; k < n; k++)
        {
            int x = X + 1;
            while (x < Cols - 1 && !_tabs[x]) x++;
            X = Math.Min(x, Cols - 1);
        }
        _wrapPending = false;
    }

    void BackTab(int n)
    {
        for (int k = 0; k < n; k++)
        {
            int x = X - 1;
            while (x > 0 && !_tabs[x]) x--;
            X = Math.Max(0, x);
        }
    }

    void Goto(int x, int y)
    {
        _wrapPending = false;
        X = Math.Clamp(x, 0, Cols - 1);
        if (_origin) Y = Math.Clamp(y + _top, _top, _bottom);
        else Y = Math.Clamp(y, 0, Rows - 1);
    }

    // ================================================================ ESC

    void EscDispatch(char c)
    {
        switch (c)
        {
            case '7': SaveCursor(); break;
            case '8': RestoreCursor(); break;
            case 'D': LineFeed(); break;
            case 'E': X = 0; LineFeed(); break;
            case 'H': if (X < Cols) _tabs[X] = true; break;
            case 'M': ReverseIndex(); break;
            case 'c': FullReset(); break;
            case '=': AppKeypad = true; break;
            case '>': AppKeypad = false; break;
        }
    }

    void EscInterDispatch(char inter, char c)
    {
        switch (inter)
        {
            case '(': _g[0] = c; break;
            case ')': _g[1] = c; break;
            case '#':
                if (c == '8') foreach (var l in Screen) for (int i = 0; i < Cols; i++) l.C[i] = new Cell { Ch = 'E', Fg = -1, Bg = -1 };
                break;
        }
    }

    void SaveCursor()
    {
        var s = new Saved { X = X, Y = Y, Pen = _pen, Origin = _origin, Wrap = _wrapPending, G0 = _g[0], G1 = _g[1], Gl = _gl };
        if (AltActive) _savedAlt = s; else _saved = s;
    }

    void RestoreCursor()
    {
        var s = AltActive ? _savedAlt : _saved;
        X = Math.Min(s.X, Cols - 1); Y = Math.Min(s.Y, Rows - 1);
        _pen = s.Pen.Fg == 0 && s.Pen.Bg == 0 && s.Pen.Fl == 0 && s.Pen.Ch == 0 ? Cell.Blank : s.Pen;
        _origin = s.Origin; _wrapPending = s.Wrap;
        _g[0] = s.G0 == 0 ? 'B' : s.G0; _g[1] = s.G1 == 0 ? 'B' : s.G1; _gl = s.Gl;
    }

    void FullReset()
    {
        _pen = Cell.Blank;
        if (AltActive) AltActive = false;
        _main = NewScreen(); _alt = NewScreen();
        _top = 0; _bottom = Rows - 1;
        X = Y = 0; _wrapPending = false;
        AppCursor = AppKeypad = BracketedPaste = FocusEvents = SgrMouse = ReverseVideo = _origin = _insert = false;
        _autoWrap = true; CursorVisible = true; MouseMode = 0; CursorShape = 0;
        _g[0] = _g[1] = 'B'; _gl = 0;
        ResetTabs();
    }

    // ================================================================ CSI

    void CsiDispatch(char f)
    {
        if (_prefix == '?') { if (f is 'h' or 'l') { for (int i = 0; i < Math.Max(1, _pc); i++) DecMode(P0(i), f == 'h'); } return; }
        if (_prefix == '>')
        {
            if (f == 'c') Respond?.Invoke("\x1b[>0;276;0c");
            return;
        }
        if (_prefix != '\0') return;
        if (_inter == ' ' && f == 'q') { CursorShape = P0(0); return; }
        if (_inter == '!' && f == 'p') { SoftReset(); return; }
        if (_inter != '\0') return;

        var scr = Screen;
        int n = P(0, 1);
        switch (f)
        {
            case '@': { var l = scr[Y].C; int k = Math.Min(n, Cols - X); Array.Copy(l, X, l, X + k, Cols - X - k); for (int i = 0; i < k; i++) l[X + i] = EraseCell; _wrapPending = false; break; }
            case 'A': Y = Math.Max(Y >= _top ? _top : 0, Y - n); _wrapPending = false; break;
            case 'B': Y = Math.Min(Y <= _bottom ? _bottom : Rows - 1, Y + n); _wrapPending = false; break;
            case 'C': case 'a': X = Math.Min(Cols - 1, X + n); _wrapPending = false; break;
            case 'D': X = Math.Max(0, X - n); _wrapPending = false; break;
            case 'E': X = 0; Y = Math.Min(Y <= _bottom ? _bottom : Rows - 1, Y + n); _wrapPending = false; break;
            case 'F': X = 0; Y = Math.Max(Y >= _top ? _top : 0, Y - n); _wrapPending = false; break;
            case 'G': case '`': X = Math.Clamp(n - 1, 0, Cols - 1); _wrapPending = false; break;
            case 'H': case 'f': Goto(P(1, 1) - 1, P(0, 1) - 1); break;
            case 'I': Tab(n); break;
            case 'Z': BackTab(n); break;
            case 'J': EraseDisplay(P0(0)); break;
            case 'K': EraseLine(P0(0)); break;
            case 'L': if (Y >= _top && Y <= _bottom) { int t = _top; _top = Y; ScrollDown(n); _top = t; X = 0; } break;
            case 'M': if (Y >= _top && Y <= _bottom) { int t = _top; _top = Y; ScrollUp(n); _top = t; X = 0; } break;
            case 'P': { var l = scr[Y].C; int k = Math.Min(n, Cols - X); Array.Copy(l, X + k, l, X, Cols - X - k); for (int i = Cols - k; i < Cols; i++) l[i] = EraseCell; _wrapPending = false; break; }
            case 'S': ScrollUp(n); break;
            case 'T': if (_pc <= 1) ScrollDown(n); break;
            case 'X': { var l = scr[Y].C; for (int i = X; i < Math.Min(Cols, X + n); i++) l[i] = EraseCell; _wrapPending = false; break; }
            case 'b': for (int i = 0; i < Math.Min(n, 65535); i++) Print(_lastPrinted); break;
            case 'c': if (P0(0) == 0) Respond?.Invoke("\x1b[?62;22c"); break;
            case 'd': Y = _origin ? Math.Clamp(_top + n - 1, _top, _bottom) : Math.Clamp(n - 1, 0, Rows - 1); _wrapPending = false; break;
            case 'e': Y = Math.Min(Rows - 1, Y + n); _wrapPending = false; break;
            case 'g': if (P0(0) == 0) { if (X < Cols) _tabs[X] = false; } else if (P0(0) == 3) Array.Clear(_tabs); break;
            case 'h': case 'l': for (int i = 0; i < Math.Max(1, _pc); i++) if (P0(i) == 4) _insert = f == 'h'; break;
            case 'm': Sgr(); break;
            case 'n':
                if (P0(0) == 5) Respond?.Invoke("\x1b[0n");
                else if (P0(0) == 6) Respond?.Invoke($"\x1b[{(_origin ? Y - _top : Y) + 1};{X + 1}R");
                break;
            case 'r':
                {
                    int t = P(0, 1) - 1, b = P(1, Rows) - 1;
                    b = Math.Min(b, Rows - 1);
                    if (t < b) { _top = t; _bottom = b; Goto(0, 0); }
                    break;
                }
            case 's': SaveCursor(); break;
            case 'u': RestoreCursor(); break;
            case 't': break;
        }
    }

    void SoftReset()
    {
        CursorVisible = true; _insert = false; _origin = false; _autoWrap = true; AppCursor = AppKeypad = false;
        _top = 0; _bottom = Rows - 1; _pen = Cell.Blank; _g[0] = _g[1] = 'B'; _gl = 0;
    }

    void EraseDisplay(int mode)
    {
        var scr = Screen;
        switch (mode)
        {
            case 0:
                EraseLine(0);
                for (int y = Y + 1; y < Rows; y++) { Array.Fill(scr[y].C, EraseCell); scr[y].Wrapped = false; }
                break;
            case 1:
                EraseLine(1);
                for (int y = 0; y < Y; y++) { Array.Fill(scr[y].C, EraseCell); scr[y].Wrapped = false; }
                break;
            case 2:
                // keep the screen content in scrollback (like xterm/Windows Terminal) when clearing the main screen
                if (!AltActive)
                {
                    int last = Rows - 1;
                    while (last >= 0 && IsBlank(scr[last])) last--;
                    for (int y = 0; y <= last; y++) Scroll.Add(StoredLine.From(scr[y]));
                }
                foreach (var l in scr) { Array.Fill(l.C, EraseCell); l.Wrapped = false; }
                break;
            case 3:
                Scroll.Clear();
                break;
        }
        _wrapPending = false;
    }

    static bool IsBlank(Line l)
    {
        foreach (ref readonly var c in l.C.AsSpan()) if ((c.Ch != 0 && c.Ch != ' ') || c.Bg != -1) return false;
        return true;
    }

    void EraseLine(int mode)
    {
        var l = Screen[Y];
        int from = mode == 0 ? X : 0, to = mode == 1 ? X + 1 : Cols;
        for (int i = from; i < Math.Min(to, Cols); i++) l.C[i] = EraseCell;
        if (mode != 1) l.Wrapped = false;
        _wrapPending = false;
    }

    void DecMode(int m, bool on)
    {
        switch (m)
        {
            case 1: AppCursor = on; break;
            case 5: ReverseVideo = on; break;
            case 6: _origin = on; Goto(0, 0); break;
            case 7: _autoWrap = on; break;
            case 25: CursorVisible = on; break;
            case 9: MouseMode = on ? 9 : 0; break;
            case 1000: case 1002: case 1003: MouseMode = on ? m : 0; break;
            case 1004: FocusEvents = on; break;
            case 1006: SgrMouse = on; break;
            case 2004: BracketedPaste = on; break;
            case 9001: Win32Input = on; break;
            case 47: case 1047: SwitchAlt(on, false, m == 1047); break;
            case 1048: if (on) SaveCursor(); else RestoreCursor(); break;
            case 1049: SwitchAlt(on, true, true); break;
        }
    }

    void SwitchAlt(bool on, bool saveCursor, bool clear)
    {
        if (on == AltActive) return;
        if (on)
        {
            if (saveCursor) SaveCursor();
            AltActive = true;
            if (clear) foreach (var l in _alt) { Array.Fill(l.C, Cell.Blank); l.Wrapped = false; }
        }
        else
        {
            if (clear) foreach (var l in _alt) Array.Fill(l.C, Cell.Blank);
            AltActive = false;
            if (saveCursor) RestoreCursor();
        }
        _wrapPending = false;
    }

    void Sgr()
    {
        if (_pc == 0) { _pen = Cell.Blank; return; }
        for (int i = 0; i < _pc; i++)
        {
            int v = _p[i];
            switch (v)
            {
                case 0: _pen = Cell.Blank; break;
                case 1: _pen.Fl |= CF.Bold; break;
                case 2: _pen.Fl |= CF.Dim; break;
                case 3: _pen.Fl |= CF.Italic; break;
                case 4:
                    {
                        int st = 1;
                        if (i + 1 < _pc && _sub[i + 1]) { st = _p[i + 1]; i++; }
                        SetUnderline(st);
                        break;
                    }
                case 21: SetUnderline(2); break;
                case 5: case 6: _pen.Fl |= CF.Blink; break;
                case 7: _pen.Fl |= CF.Inverse; break;
                case 8: _pen.Fl |= CF.Invisible; break;
                case 9: _pen.Fl |= CF.Strike; break;
                case 22: _pen.Fl &= unchecked((ushort)~(CF.Bold | CF.Dim)); break;
                case 23: _pen.Fl &= unchecked((ushort)~CF.Italic); break;
                case 24: SetUnderline(0); break;
                case 59: _pen.Ul = 0; break;
                case 25: _pen.Fl &= unchecked((ushort)~CF.Blink); break;
                case 27: _pen.Fl &= unchecked((ushort)~CF.Inverse); break;
                case 28: _pen.Fl &= unchecked((ushort)~CF.Invisible); break;
                case 29: _pen.Fl &= unchecked((ushort)~CF.Strike); break;
                case >= 30 and <= 37: _pen.Fg = v - 30; break;
                case 39: _pen.Fg = -1; break;
                case >= 40 and <= 47: _pen.Bg = v - 40; break;
                case 49: _pen.Bg = -1; break;
                case >= 90 and <= 97: _pen.Fg = v - 90 + 8; break;
                case >= 100 and <= 107: _pen.Bg = v - 100 + 8; break;
                case 38: case 48: case 58:
                    {
                        int col = -1;
                        if (i + 1 < _pc && _sub[i + 1])
                        {
                            // colon form: 38:5:n  or  38:2:[colorspace]:r:g:b
                            int k = 0; while (i + 1 + k < _pc && _sub[i + 1 + k]) k++;
                            int mode = _p[i + 1];
                            if (mode == 5 && k >= 2) col = _p[i + 2] & 255;
                            else if (mode == 2 && k >= 4) { int o = k >= 5 ? i + 3 : i + 2; col = Cell.TrueColor | ((_p[o] & 255) << 16) | ((_p[o + 1] & 255) << 8) | (_p[o + 2] & 255); }
                            i += k;
                        }
                        else if (i + 1 < _pc && _p[i + 1] == 5 && i + 2 < _pc) { col = _p[i + 2] & 255; i += 2; }
                        else if (i + 1 < _pc && _p[i + 1] == 2 && i + 4 < _pc) { col = Cell.TrueColor | ((_p[i + 2] & 255) << 16) | ((_p[i + 3] & 255) << 8) | (_p[i + 4] & 255); i += 4; }
                        else i = _pc;
                        if (col != -1)
                        {
                            if (v == 38) _pen.Fg = col;
                            else if (v == 48) _pen.Bg = col;
                            else _pen.Ul = (col & Cell.TrueColor) != 0 ? col : col + 1;
                        }
                        break;
                    }
            }
        }
    }

    void SetUnderline(int style)
    {
        _pen.Fl = (ushort)(_pen.Fl & ~(CF.Underline | CF.UlMask));
        if (style > 0) _pen.Fl |= (ushort)(CF.Underline | (Math.Min(style, 5) << CF.UlShift));
    }

    // ================================================================ resize & access

    public void Resize(int cols, int rows)
    {
        lock (Sync)
        {
            cols = Math.Max(2, cols); rows = Math.Max(2, rows);
            if (cols == Cols && rows == Rows) return;
            _main = ResizeScreen(_main, cols, rows, true);
            _alt = ResizeScreen(_alt, cols, rows, false);
            Cols = cols; Rows = rows;
            _top = 0; _bottom = Rows - 1;
            X = Math.Min(X, Cols - 1); Y = Math.Clamp(Y, 0, Rows - 1);
            _wrapPending = false;
            var nt = new bool[Cols];
            for (int i = 8; i < Cols; i += 8) nt[i] = true;
            _tabs = nt;
            Version++;
        }
    }

    Line[] ResizeScreen(Line[] scr, int cols, int rows, bool main)
    {
        bool active = main != AltActive;
        foreach (var l in scr)
        {
            if (l.C.Length == cols) continue;
            int old = l.C.Length;
            var a = l.C;
            Array.Resize(ref a, cols);
            for (int i = old; i < cols; i++) a[i] = Cell.Blank;
            if (cols < old && (a[cols - 1].Fl & CF.Wide) != 0) a[cols - 1] = Cell.Blank;
            l.C = a;
        }
        var list = new List<Line>(scr);
        int curY = active ? Y : Math.Min(Y, scr.Length - 1);
        if (rows < list.Count)
        {
            // drop blank lines below the cursor first, then push top lines to scrollback
            int excess = list.Count - rows;
            for (int i = list.Count - 1; i > curY && excess > 0; i--)
            {
                if (IsBlank(list[i])) { list.RemoveAt(i); excess--; }
                else break;
            }
            while (excess > 0)
            {
                if (main) Scroll.Add(StoredLine.From(list[0]));
                list.RemoveAt(0); excess--;
                if (active) curY--;
            }
        }
        else if (rows > list.Count)
        {
            int add = rows - list.Count;
            // pull lines back from scrollback so content stays anchored to the bottom
            while (main && add > 0 && Scroll.Count > 0 && active)
            {
                var sl = Scroll.RemoveLast();
                var l = new Line(cols, Cell.Blank);
                sl.Expand(l.C); l.Wrapped = sl.Wrapped;
                list.Insert(0, l); add--; curY++;
            }
            for (int i = 0; i < add; i++) list.Add(new Line(cols, Cell.Blank));
        }
        if (active) Y = Math.Clamp(curY, 0, rows - 1);
        return list.ToArray();
    }

    /// <summary>Number of addressable lines (scrollback + screen). Alt screen has no scrollback.</summary>
    public int TotalLines => AltActive ? Rows : Scroll.Count + Rows;
    public int ScreenStart => AltActive ? 0 : Scroll.Count;

    /// <summary>Returns cells for an absolute line. Scratch is used for scrollback lines.</summary>
    public Cell[] GetLine(int abs, Cell[] scratch, out bool wrapped)
    {
        int start = ScreenStart;
        if (abs >= start)
        {
            var l = Screen[Math.Clamp(abs - start, 0, Rows - 1)];
            wrapped = l.Wrapped;
            return l.C;
        }
        var sl = Scroll[Math.Max(0, abs)];
        if (scratch.Length != Cols) scratch = new Cell[Cols];
        sl.Expand(scratch);
        wrapped = sl.Wrapped;
        return scratch;
    }

    public string LineText(int abs, int from = 0, int to = int.MaxValue)
    {
        var cells = GetLine(abs, new Cell[Cols], out _);
        var sb = new StringBuilder();
        to = Math.Min(to, cells.Length);
        for (int i = Math.Max(0, from); i < to; i++)
        {
            ref var c = ref cells[i];
            if ((c.Fl & CF.WideCont) != 0) continue;
            if (c.Ch == 0) sb.Append(' ');
            else if (c.Ch >= Cell.ClusterBase) sb.Append(CellText(c.Ch));
            else if (c.Ch > 0xFFFF) sb.Append(char.ConvertFromUtf32(c.Ch));
            else sb.Append((char)c.Ch);
        }
        return sb.ToString();
    }

    public bool IsWrapped(int abs) { GetLine(abs, new Cell[Cols], out var w); return w; }

    public void ClearAll()
    {
        lock (Sync)
        {
            Scroll.Clear();
            foreach (var l in Screen) { Array.Fill(l.C, Cell.Blank); l.Wrapped = false; }
            X = 0; Y = 0;
            Version++;
        }
    }
}
