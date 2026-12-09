using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using Vortice.DXGI;
using Vortice.Mathematics;
using D2DColor = Vortice.Mathematics.Color4;
using DFontStyle = System.Drawing.FontStyle;
using DFont = System.Drawing.Font;
using DSize = System.Drawing.Size;

namespace RemoteHub.Terminal;

/// <summary>Drawing backend for the terminal grid. Coordinates are in device pixels.</summary>
public interface ITermRenderer : IDisposable
{
    string Name { get; }
    float CellW { get; }
    int CellH { get; }
    bool Ligatures { get; set; }
    void SetFont(string family, float px);
    bool HasGlyph(int cp);
    void Begin(IntPtr hdc, Rectangle area, int bg);
    void Fill(float x, float y, float w, float h, int rgb);
    /// <summary>Draws a run of single-width characters that all come from the primary font (ligatures apply).</summary>
    void Run(float x, float y, string text, int cells, int variant, int rgb);
    /// <summary>Draws one cluster (emoji, fallback glyph, CJK) centred in its cells.</summary>
    void Cluster(float x, float y, string text, int cells, int variant, int rgb);
    void End();
}

// ======================================================================= GDI

public sealed class GdiRenderer : ITermRenderer
{
    public string Name => "GDI";
    public float CellW { get; private set; } = 8;
    public int CellH { get; private set; } = 16;
    public bool Ligatures { get; set; }
    readonly DFont[] _fonts = new DFont[4];
    readonly IntPtr[] _hf = new IntPtr[4];
    readonly Dictionary<int, IntPtr> _brushes = new();
    IntPtr _hdc; int _curFont = -1;
    int[] _dx = new int[256];

    public void SetFont(string family, float px)
    {
        Free();
        var styles = new[] { DFontStyle.Regular, DFontStyle.Bold, DFontStyle.Italic, DFontStyle.Bold | DFontStyle.Italic };
        for (int i = 0; i < 4; i++)
        {
            try { _fonts[i] = new DFont(family, px, styles[i], GraphicsUnit.Pixel); }
            catch { _fonts[i] = new DFont("Consolas", px, styles[i], GraphicsUnit.Pixel); }
            _hf[i] = _fonts[i].ToHfont();
        }
        var sz = TextRenderer.MeasureText(new string('W', 40), _fonts[0], new DSize(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
        CellW = Math.Max(1, (int)Math.Round(sz.Width / 40.0));
        CellH = Math.Max(1, _fonts[0].Height);
    }

    public bool HasGlyph(int cp) => true; // GDI does its own font linking

    public void Begin(IntPtr hdc, Rectangle area, int bg)
    {
        _hdc = hdc; _curFont = -1;
        SetBkMode(hdc, 1);
        Fill(area.X, area.Y, area.Width, area.Height, bg);
    }

    IntPtr Brush(int rgb)
    {
        if (!_brushes.TryGetValue(rgb, out var b))
        {
            if (_brushes.Count > 256) { foreach (var x in _brushes.Values) DeleteObject(x); _brushes.Clear(); }
            b = CreateSolidBrush(CR(rgb)); _brushes[rgb] = b;
        }
        return b;
    }

    static int CR(int rgb) => ((rgb >> 16) & 255) | (rgb & 0xFF00) | ((rgb & 255) << 16);

    public void Fill(float x, float y, float w, float h, int rgb)
    {
        var r = new RECT { L = (int)x, T = (int)y, R = (int)Math.Ceiling(x + w), B = (int)Math.Ceiling(y + h) };
        FillRect(_hdc, ref r, Brush(rgb));
    }

    void Font(int v) { if (v != _curFont) { SelectObject(_hdc, _hf[v]); _curFont = v; } }

    public void Run(float x, float y, string text, int cells, int variant, int rgb)
    {
        Font(variant);
        SetTextColor(_hdc, CR(rgb));
        if (_dx.Length < text.Length) _dx = new int[text.Length * 2];
        int cw = (int)CellW;
        for (int i = 0; i < text.Length; i++) _dx[i] = char.IsLowSurrogate(text[i]) ? 0 : cw;
        var rc = new RECT { L = (int)x, T = (int)y, R = (int)x + cells * cw, B = (int)y + CellH };
        ExtTextOutW(_hdc, (int)x, (int)y, 4, ref rc, text, (uint)text.Length, _dx);
    }

    public void Cluster(float x, float y, string text, int cells, int variant, int rgb)
    {
        Font(variant);
        SetTextColor(_hdc, CR(rgb));
        if (_dx.Length < text.Length) _dx = new int[text.Length * 2];
        Array.Clear(_dx, 0, text.Length);
        _dx[0] = cells * (int)CellW;
        var rc = new RECT { L = (int)x, T = (int)y, R = (int)x + cells * (int)CellW, B = (int)y + CellH };
        ExtTextOutW(_hdc, (int)x, (int)y, 4, ref rc, text, (uint)text.Length, _dx);
    }

    public void End() { _hdc = IntPtr.Zero; }

    void Free()
    {
        for (int i = 0; i < 4; i++)
        {
            if (_hf[i] != IntPtr.Zero) { DeleteObject(_hf[i]); _hf[i] = IntPtr.Zero; }
            _fonts[i]?.Dispose(); _fonts[i] = null;
        }
    }

    public void Dispose()
    {
        Free();
        foreach (var b in _brushes.Values) DeleteObject(b);
        _brushes.Clear();
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(int color);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr hdc, ref RECT r, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr hdc, int color);
    [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr hdc, int mode);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool ExtTextOutW(IntPtr hdc, int x, int y, uint options, ref RECT rect, string s, uint count, int[] dx);
}

// ======================================================================= DirectWrite / Direct2D

/// <summary>
/// DirectWrite text (ligatures, colour emoji, proper font fallback) rendered through one shared
/// Direct2D DC render target for the whole process, so each tab costs almost nothing extra.
/// </summary>
public sealed class D2DRenderer : ITermRenderer
{
    static ID2D1Factory1 _d2d;
    static IDWriteFactory _dw;
    static ID2D1DCRenderTarget _rt;
    static ID2D1SolidColorBrush _brush;
    static IDWriteTypography _noLiga;
    static readonly object Init = new();

    public string Name => "DirectWrite";
    public float CellW { get; private set; } = 8;
    public int CellH { get; private set; } = 16;
    bool _lig = true;
    public bool Ligatures { get => _lig; set { if (_lig != value) { _lig = value; ClearCache(); } } }

    readonly IDWriteTextFormat[] _fmt = new IDWriteTextFormat[4];
    IDWriteFontFace _face;
    readonly Dictionary<int, bool> _glyph = new();
    float _baselineFix;
    bool _drawing;

    // small cache of text layouts (prompts and repeated words are very common)
    readonly Dictionary<(string, int), IDWriteTextLayout> _cache = new();

    public D2DRenderer()
    {
        lock (Init)
        {
            if (_d2d == null)
            {
                _d2d = D2D1.D2D1CreateFactory<ID2D1Factory1>(Vortice.Direct2D1.FactoryType.SingleThreaded);
                _dw = DWrite.DWriteCreateFactory<IDWriteFactory>(Vortice.DirectWrite.FactoryType.Shared);
                _noLiga = _dw.CreateTypography();
                _noLiga.AddFontFeature(new FontFeature { NameTag = FontFeatureTag.StandardLigatures, Parameter = 0 });
                _noLiga.AddFontFeature(new FontFeature { NameTag = FontFeatureTag.ContextualAlternates, Parameter = 0 });
                _noLiga.AddFontFeature(new FontFeature { NameTag = FontFeatureTag.DiscretionaryLigatures, Parameter = 0 });
            }
        }
    }

    static void EnsureTarget()
    {
        if (_rt != null) return;
        var props = new RenderTargetProperties(RenderTargetType.Default, new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Ignore), 96, 96, RenderTargetUsage.GdiCompatible, FeatureLevel.Default);
        _rt = _d2d.CreateDCRenderTarget(props);
        _rt.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        _brush = _rt.CreateSolidColorBrush(new D2DColor(1, 1, 1, 1));
    }

    public void SetFont(string family, float px)
    {
        ClearCache();
        for (int i = 0; i < 4; i++) { _fmt[i]?.Dispose(); _fmt[i] = null; }
        _face?.Dispose(); _face = null;
        _glyph.Clear();
        var weights = new[] { FontWeight.Normal, FontWeight.Bold, FontWeight.Normal, FontWeight.Bold };
        var styles = new[] { Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStyle.Normal, Vortice.DirectWrite.FontStyle.Italic, Vortice.DirectWrite.FontStyle.Italic };
        using var sys = _dw.GetSystemFontCollection(false);
        if (!sys.FindFamilyName(family, out _)) family = "Consolas";
        for (int i = 0; i < 4; i++)
        {
            _fmt[i] = _dw.CreateTextFormat(family, sys, weights[i], styles[i], FontStretch.Normal, px, "ru-ru");
            _fmt[i].WordWrapping = WordWrapping.NoWrap;
        }
        sys.FindFamilyName(family, out uint idx);
        using (var fam = sys.GetFontFamily(idx))
        using (var font = fam.GetFirstMatchingFont(FontWeight.Normal, FontStretch.Normal, Vortice.DirectWrite.FontStyle.Normal))
            _face = font.CreateFontFace();

        using var probe = _dw.CreateTextLayout("0000000000", _fmt[0], 10000, 1000);
        var m = probe.Metrics;
        CellW = Math.Max(1f, m.WidthIncludingTrailingWhitespace / 10f);
        CellH = Math.Max(1, (int)Math.Ceiling(m.Height));
        _baselineFix = 0;
    }

    public bool HasGlyph(int cp)
    {
        if (cp < 0x80) return true;
        if (_glyph.TryGetValue(cp, out var ok)) return ok;
        var idx = new ushort[1];
        try { _face.GetGlyphIndices(new[] { (uint)cp }, idx); } catch { }
        ok = idx[0] != 0;
        if (_glyph.Count < 20000) _glyph[cp] = ok;
        return ok;
    }

    public void Begin(IntPtr hdc, Rectangle area, int bg)
    {
        EnsureTarget();
        _rt.BindDC(hdc, new Vortice.RawRect(area.Left, area.Top, area.Right, area.Bottom));
        _rt.BeginDraw();
        _drawing = true;
        _rt.Transform = Matrix3x2.CreateTranslation(-area.Left, -area.Top);
        _rt.Clear(C(bg));
    }

    static D2DColor C(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f);

    public void Fill(float x, float y, float w, float h, int rgb)
    {
        _brush.Color = C(rgb);
        _rt.FillRectangle(new Vortice.RawRectF(x, y, x + w, y + h), _brush);
    }

    IDWriteTextLayout Layout(string text, int variant)
    {
        var key = (text, variant);
        if (_cache.TryGetValue(key, out var l)) return l;
        if (_cache.Count > 600) ClearCache();
        l = _dw.CreateTextLayout(text, _fmt[variant], 100000, CellH * 2);
        if (!Ligatures) l.SetTypography(_noLiga, new TextRange(0, (uint)text.Length));
        _cache[key] = l;
        return l;
    }

    void ClearCache() { foreach (var l in _cache.Values) l.Dispose(); _cache.Clear(); }

    public void Run(float x, float y, string text, int cells, int variant, int rgb)
    {
        _brush.Color = C(rgb);
        var l = Layout(text, variant);
        _rt.DrawTextLayout(new Vector2(x, y + _baselineFix), l, _brush, DrawTextOptions.EnableColorFont | DrawTextOptions.Clip);
    }

    public void Cluster(float x, float y, string text, int cells, int variant, int rgb)
    {
        _brush.Color = C(rgb);
        var l = Layout(text, variant);
        float w = l.Metrics.WidthIncludingTrailingWhitespace, room = cells * CellW;
        float h = l.Metrics.Height;
        if (w > room * 1.1f && w > 0)
        {
            // scale oversized fallback glyphs into their cells
            float k = room / w;
            var t = _rt.Transform;
            _rt.Transform = Matrix3x2.CreateScale(k, k, new Vector2(x, y + CellH / 2f)) * t;
            _rt.DrawTextLayout(new Vector2(x, y + (CellH - h) / 2f), l, _brush, DrawTextOptions.EnableColorFont);
            _rt.Transform = t;
        }
        else _rt.DrawTextLayout(new Vector2(x + (room - w) / 2f, y + (CellH - h) / 2f), l, _brush, DrawTextOptions.EnableColorFont);
    }

    public void End()
    {
        if (!_drawing) return;
        _drawing = false;
        var hr = _rt.EndDraw();
        if (hr.Failure)
        {
            // device lost / recreate target
            _brush?.Dispose(); _brush = null;
            _rt?.Dispose(); _rt = null;
        }
    }

    public void Dispose()
    {
        ClearCache();
        for (int i = 0; i < 4; i++) { _fmt[i]?.Dispose(); _fmt[i] = null; }
        _face?.Dispose(); _face = null;
    }

    public static ITermRenderer Create(string kind)
    {
        if (kind == "GDI") return new GdiRenderer();
        try { return new D2DRenderer(); }
        catch { return new GdiRenderer(); }
    }
}
