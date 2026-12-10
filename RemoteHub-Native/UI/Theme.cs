using System.Drawing.Drawing2D;
using System.Drawing.Text;
using RemoteHub.Core;

namespace RemoteHub.UI;

public static class Theme
{
    public static bool Dark { get; private set; }

    public static Color Window, Panel, PanelAlt, Border, Text, TextDim, Accent, AccentText, Hover, Selected, TabActive, TabInactive, Input;

    public static event Action Changed;

    static Theme() => Set("Light");

    public static void Set(string name)
    {
        Dark = name == "Dark";
        if (Dark)
        {
            Window = Color.FromArgb(32, 32, 32);
            Panel = Color.FromArgb(43, 43, 43);
            PanelAlt = Color.FromArgb(37, 37, 38);
            Border = Color.FromArgb(62, 62, 66);
            Text = Color.FromArgb(225, 225, 225);
            TextDim = Color.FromArgb(150, 150, 150);
            Accent = Color.FromArgb(76, 145, 225);
            AccentText = Color.White;
            Hover = Color.FromArgb(62, 62, 64);
            Selected = Color.FromArgb(9, 71, 113);
            TabActive = Color.FromArgb(20, 20, 20);
            TabInactive = Color.FromArgb(45, 45, 48);
            Input = Color.FromArgb(30, 30, 30);
        }
        else
        {
            Window = Color.FromArgb(243, 243, 243);
            Panel = Color.FromArgb(250, 250, 250);
            PanelAlt = Color.FromArgb(238, 238, 238);
            Border = Color.FromArgb(210, 210, 210);
            Text = Color.FromArgb(30, 30, 30);
            TextDim = Color.FromArgb(110, 110, 110);
            Accent = Color.FromArgb(43, 87, 154);
            AccentText = Color.White;
            Hover = Color.FromArgb(225, 230, 238);
            Selected = Color.FromArgb(204, 222, 245);
            TabActive = Color.White;
            TabInactive = Color.FromArgb(230, 230, 230);
            Input = Color.White;
        }
        // .NET 9 dark mode for the standard controls (check boxes, scroll bars, list boxes, dialogs)
        try { Application.SetColorMode(Dark ? SystemColorMode.Dark : SystemColorMode.Classic); } catch { }
        Icons.ClearCache();
        Changed?.Invoke();
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Dark or light window caption (Windows 10 2004+ / 11).</summary>
    public static void TitleBar(Form f)
    {
        if (!f.IsHandleCreated) return;
        int v = Dark ? 1 : 0;
        try
        {
            if (DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
        }
        catch { }
    }

    static void OnFormHandle(object sender, EventArgs e) => TitleBar((Form)sender);

    public static void Apply(Control root)
    {
        // Session views manage their own colours (terminal, RDP, VNC) unless they opt in.
        if (root is Sessions.SessionView && root is not IThemed) return;
        ApplyOne(root);
        foreach (Control c in root.Controls) Apply(c);
    }

    static void ApplyOne(Control c)
    {
        switch (c)
        {
            case ToolStrip ts:
                ts.Renderer = new FlatRenderer();
                ts.BackColor = Window;
                ts.ForeColor = Text;
                foreach (ToolStripItem it in ts.Items) ApplyItem(it);
                break;
            case TextBox tb:
                tb.ForeColor = Text; tb.BorderStyle = BorderStyle.FixedSingle;
                InputBack(tb);
                break;
            case ComboBox cb:
                // Flat ComboBoxes paint their border badly (editable ones overlap it); use the native control
                // and switch it to the system dark theme when needed.
                cb.FlatStyle = FlatStyle.Standard;
                cb.BackColor = Input; cb.ForeColor = Text;
                if (cb.IsHandleCreated) NativeTheme(cb);
                else { cb.HandleCreated -= OnComboHandle; cb.HandleCreated += OnComboHandle; }
                // native combos don't repaint fully after a resize inside layout panels (stale "ghost" left part)
                cb.SizeChanged -= OnComboResize; cb.SizeChanged += OnComboResize;
                // the wheel over a closed list silently changed settings while scrolling a page — scroll the page instead
                cb.MouseWheel -= OnComboWheel; cb.MouseWheel += OnComboWheel;
                break;
            case NumericUpDown nu:
                nu.ForeColor = Text;
                InputBack(nu);
                break;
            case TreeView tv:
                tv.BackColor = Panel; tv.ForeColor = Text; tv.LineColor = TextDim;
                break;
            case ListView lv:
                lv.BackColor = Panel; lv.ForeColor = Text;
                // SetColorMode themes a list only when its window is made: one already open keeps a light header
                if (lv.IsHandleCreated) ListViewTheme(lv);
                break;
            case ListBox lb:
                lb.BackColor = lb.BorderStyle == BorderStyle.None ? (lb.Parent?.BackColor ?? Panel) : Input;
                lb.ForeColor = Text;
                if (lb.BorderStyle == BorderStyle.Fixed3D) lb.BorderStyle = BorderStyle.FixedSingle;
                break;
            case CheckBox chk:
                chk.BackColor = chk.Parent?.BackColor ?? Window; chk.ForeColor = Text;
                // classic check boxes stay white in dark mode; flat ones take the theme colours
                chk.FlatStyle = Dark ? FlatStyle.Flat : FlatStyle.Standard;
                chk.FlatAppearance.BorderColor = Border;
                chk.FlatAppearance.CheckedBackColor = Input;
                chk.FlatAppearance.MouseOverBackColor = chk.BackColor;
                break;
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderColor = Border;
                b.BackColor = Panel; b.ForeColor = Text;
                break;
            case TabControl:
                break;
            case IThemed t:
                t.ApplyTheme();
                break;
            default:
                if (c is Form || c is Panel || c is SplitContainer || c is Label || c is CheckBox || c is RadioButton || c is GroupBox || c is TableLayoutPanel || c is FlowLayoutPanel || c is UserControl || c is TabPage)
                {
                    c.BackColor = c is Form ? Window : (c is TabPage ? Panel : c.Parent?.BackColor ?? Window);
                    c.ForeColor = Text;
                }
                if (c is LinkLabel ll) ll.LinkColor = ll.ActiveLinkColor = ll.VisitedLinkColor = Accent;
                if (c is Form f)
                {
                    if (f.IsHandleCreated) TitleBar(f);
                    f.HandleCreated -= OnFormHandle; f.HandleCreated += OnFormHandle;
                }
                break;
        }
    }

    /// <summary>An explicit BackColor hides the disabled look of a text field: switched off fields take the window colour.</summary>
    static void InputBack(Control c)
    {
        c.BackColor = c.Enabled ? Input : Window;
        c.EnabledChanged -= OnInputEnabled; c.EnabledChanged += OnInputEnabled;
    }
    static void OnInputEnabled(object sender, EventArgs e) { var c = (Control)sender; c.BackColor = c.Enabled ? Input : Window; }

    static void OnComboHandle(object sender, EventArgs e) => NativeTheme((Control)sender);
    static void OnComboResize(object sender, EventArgs e) => ((Control)sender).Invalidate(true);

    static void OnComboWheel(object sender, MouseEventArgs e)
    {
        var cb = (ComboBox)sender;
        if (cb.DroppedDown) return;                       // an open list scrolls as usual
        if (e is HandledMouseEventArgs h) h.Handled = true;
        for (var p = cb.Parent; p != null; p = p.Parent)
        {
            if (p is ScrollableControl sc && sc.AutoScroll && sc.VerticalScroll.Visible)
            {
                int y = Math.Max(0, -sc.AutoScrollPosition.Y - e.Delta);
                sc.AutoScrollPosition = new Point(-sc.AutoScrollPosition.X, y);
                break;
            }
        }
    }

    /// <summary>Gives labels, check boxes and layout panels the background of their container.</summary>
    public static void MatchBackground(Control root, Color bg)
    {
        root.BackColor = bg;
        foreach (Control c in root.Controls)
        {
            if (c is Label or CheckBox or RadioButton or TableLayoutPanel or FlowLayoutPanel or System.Windows.Forms.Panel or GroupBox) MatchBackground(c, bg);
            if (c is CheckBox chk) chk.FlatAppearance.MouseOverBackColor = bg;
        }
    }

    [System.Runtime.InteropServices.DllImport("uxtheme.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    static void ListViewTheme(ListView lv)
    {
        try
        {
            SetWindowTheme(lv.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
            var header = SendMessage(lv.Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero) SetWindowTheme(header, Dark ? "DarkMode_ItemsView" : null, null);
            lv.Invalidate(true);
        }
        catch { }
    }

    static void NativeTheme(Control c)
    {
        try { SetWindowTheme(c.Handle, Dark ? "DarkMode_CFD" : "Explorer", null); } catch { }
    }

    public static void ApplyItem(ToolStripItem it)
    {
        it.ForeColor = Text;
        // "Text\tShortcut": a menu draws the tab as a narrow gap, so the key ran into the text; use the shortcut column
        if (it is ToolStripMenuItem mi && mi.Text is { } t && t.IndexOf('\t') is var tab and > 0)
        {
            mi.ShortcutKeyDisplayString = t[(tab + 1)..];
            mi.Text = t[..tab];
        }
        if (it is ToolStripDropDownItem dd)
        {
            dd.DropDown.BackColor = Panel;
            dd.DropDown.ForeColor = Text;
            dd.DropDown.Renderer = new FlatRenderer();
            foreach (ToolStripItem sub in dd.DropDownItems) ApplyItem(sub);
        }
        if (it is ToolStripComboBox cb) { cb.BackColor = Input; cb.ForeColor = Text; cb.FlatStyle = FlatStyle.Standard; }
        if (it is ToolStripTextBox tb) { tb.BackColor = Input; tb.ForeColor = Text; tb.BorderStyle = BorderStyle.FixedSingle; }
    }

    public static void ApplyMenu(ContextMenuStrip m)
    {
        m.Renderer = new FlatRenderer();
        m.BackColor = Panel; m.ForeColor = Text;
        foreach (ToolStripItem it in m.Items) ApplyItem(it);
    }

    /// <summary>
    /// Shows a menu at a screen point and keeps it on the monitor that point is on. WinForms moves a menu only at the
    /// edge of the whole desktop, so near the right edge of the left monitor it opened on the next one.
    /// <paramref name="alignRight"/>: the menu's right edge is placed at the point (for buttons at the right end).
    /// </summary>
    public static void ShowMenu(ContextMenuStrip m, Point screenPt, bool alignRight = false)
    {
        var wa = Screen.FromPoint(screenPt).WorkingArea;
        Point Fit(Size sz)
        {
            int x = alignRight ? screenPt.X - sz.Width : screenPt.X, y = screenPt.Y;
            if (x + sz.Width > wa.Right) x = wa.Right - sz.Width;
            if (x < wa.Left) x = wa.Left;
            // no room below: open upwards from the point, or pin to the top (a too tall menu scrolls)
            if (y + sz.Height > wa.Bottom) y = sz.Height <= screenPt.Y - wa.Top ? screenPt.Y - sz.Height : Math.Max(wa.Top, wa.Bottom - sz.Height);
            return new Point(x, y);
        }
        m.Show(Fit(m.GetPreferredSize(Size.Empty)));
        // the real size is known only once shown (DPI of that monitor): correct the position if it is off
        var p = Fit(m.Size);
        if (p != m.Location) m.Location = p;
    }
}

public interface IThemed { void ApplyTheme(); }

public class FlatColors : ProfessionalColorTable
{
    public override Color ToolStripGradientBegin => Theme.Window;
    public override Color ToolStripGradientMiddle => Theme.Window;
    public override Color ToolStripGradientEnd => Theme.Window;
    public override Color ToolStripBorder => Theme.Window;
    public override Color MenuStripGradientBegin => Theme.Window;
    public override Color MenuStripGradientEnd => Theme.Window;
    public override Color MenuItemSelected => Theme.Hover;
    public override Color MenuItemSelectedGradientBegin => Theme.Hover;
    public override Color MenuItemSelectedGradientEnd => Theme.Hover;
    public override Color MenuItemPressedGradientBegin => Theme.Panel;
    public override Color MenuItemPressedGradientMiddle => Theme.Panel;
    public override Color MenuItemPressedGradientEnd => Theme.Panel;
    public override Color MenuItemBorder => Theme.Border;
    public override Color MenuBorder => Theme.Border;
    public override Color ToolStripDropDownBackground => Theme.Panel;
    public override Color ImageMarginGradientBegin => Theme.Panel;
    public override Color ImageMarginGradientMiddle => Theme.Panel;
    public override Color ImageMarginGradientEnd => Theme.Panel;
    public override Color ButtonSelectedHighlight => Theme.Hover;
    public override Color ButtonSelectedGradientBegin => Theme.Hover;
    public override Color ButtonSelectedGradientMiddle => Theme.Hover;
    public override Color ButtonSelectedGradientEnd => Theme.Hover;
    public override Color ButtonSelectedBorder => Theme.Border;
    public override Color ButtonPressedGradientBegin => Theme.Selected;
    public override Color ButtonPressedGradientMiddle => Theme.Selected;
    public override Color ButtonPressedGradientEnd => Theme.Selected;
    public override Color ButtonCheckedGradientBegin => Theme.Selected;
    public override Color ButtonCheckedGradientMiddle => Theme.Selected;
    public override Color ButtonCheckedGradientEnd => Theme.Selected;
    public override Color ButtonCheckedHighlight => Theme.Selected;
    public override Color CheckBackground => Theme.Selected;
    public override Color CheckSelectedBackground => Theme.Selected;
    public override Color CheckPressedBackground => Theme.Selected;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Window;
    public override Color StatusStripGradientBegin => Theme.Window;
    public override Color StatusStripGradientEnd => Theme.Window;
    public override Color GripDark => Theme.Border;
    public override Color GripLight => Theme.Window;
}

public class FlatRenderer : ToolStripProfessionalRenderer
{
    public FlatRenderer() : base(new FlatColors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? (e.Item.ForeColor.IsEmpty ? Theme.Text : e.Item.ForeColor) : Theme.TextDim;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.TextDim;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip is ToolStripDropDown)
        {
            using var p = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }
        else if (e.ToolStrip is StatusStrip)
        {
            using var p = new Pen(Theme.Border);
            e.Graphics.DrawLine(p, 0, 0, e.ToolStrip.Width, 0);
        }
    }
}

/// <summary>Monochrome icons rendered from the Windows icon font plus a few hand-drawn ones.</summary>
public static class Icons
{
    static readonly Dictionary<string, Bitmap> Cache = new();
    static string _font;

    public static void ClearCache() { Cache.Clear(); }

    static string FontName
    {
        get
        {
            if (_font != null) return _font;
            using var fc = new InstalledFontCollection();
            var names = fc.Families.Select(f => f.Name).ToHashSet();
            _font = names.Contains("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
            return _font;
        }
    }

    public const string Add = "", Settings = "", Link = "", Search = "", Refresh = "",
        Lock = "", Delete = "", Save = "", Terminal = "", Edit = "", Paste = "",
        Copy = "", Folder = "", FolderOpen = "", NewFolder = "", Upload = "",
        Download = "", Monitor = "", Remote = "", Globe = "", FullScreen = "",
        Stop = "", Play = "", Up = "", Back = "", Home = "", Info = "",
        Document = "", Close = "", Send = "", People = "", Plug = "",
        Import = "", Export = "", Keyboard = "", Page = "", Help = "", Broadcast = "",
        Record = "", Clear = "", Rename = "", Serial = "";

    public static Bitmap Glyph(string glyph, Color color, int size = 16)
    {
        var key = $"{glyph}|{color.ToArgb()}|{size}";
        if (Cache.TryGetValue(key, out var bmp)) return bmp;
        bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        using (var f = new Font(FontName, size * 0.72f, GraphicsUnit.Pixel))
        using (var b = new SolidBrush(color))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var sz = g.MeasureString(glyph, f, PointF.Empty, StringFormat.GenericTypographic);
            g.DrawString(glyph, f, b, (size - sz.Width) / 2f, (size - sz.Height) / 2f, StringFormat.GenericTypographic);
        }
        Cache[key] = bmp;
        return bmp;
    }

    public static Bitmap Tool(string glyph) => Glyph(glyph, Theme.Text);

    public static Color ProtocolColor(Protocol p) => p switch
    {
        Protocol.SSH => Color.FromArgb(46, 160, 67),
        Protocol.Telnet => Color.FromArgb(120, 120, 120),
        Protocol.RDP => Color.FromArgb(0, 120, 212),
        Protocol.VNC => Color.FromArgb(200, 80, 40),
        Protocol.SFTP => Color.FromArgb(150, 90, 200),
        Protocol.FTP => Color.FromArgb(180, 130, 20),
        Protocol.Local => Color.FromArgb(90, 90, 90),
        Protocol.Serial => Color.FromArgb(0, 150, 150),
        _ => Theme.Text
    };

    public static string ProtocolGlyph(Protocol p) => p switch
    {
        Protocol.RDP => Monitor,
        Protocol.VNC => Remote,
        Protocol.SFTP or Protocol.FTP => FolderOpen,
        Protocol.Serial => Plug,
        _ => Terminal
    };

    public static Bitmap ForProtocol(Protocol p) => Glyph(ProtocolGlyph(p), ProtocolColor(p));

    public static Bitmap FolderIcon() => Glyph(Folder, Color.FromArgb(220, 160, 30));

    /// <summary>Layout icon: cols x rows grid.</summary>
    public static Bitmap Layout(int cols, int rows)
    {
        var key = $"layout{cols}x{rows}|{Theme.Text.ToArgb()}";
        if (Cache.TryGetValue(key, out var bmp)) return bmp;
        bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        using (var p = new Pen(Theme.Text, 1))
        {
            g.DrawRectangle(p, 1, 2, 13, 11);
            for (int c = 1; c < cols; c++) { int x = 1 + 13 * c / cols; g.DrawLine(p, x, 2, x, 13); }
            for (int r = 1; r < rows; r++) { int y = 2 + 11 * r / rows; g.DrawLine(p, 1, y, 14, y); }
        }
        Cache[key] = bmp;
        return bmp;
    }

    /// <summary>Icon of a layout preset: its panes drawn in a 16 × 16 frame.</summary>
    public static Bitmap LayoutPreset(PaneLayout l)
    {
        var key = $"layoutp{l}|{Theme.Text.ToArgb()}";
        if (Cache.TryGetValue(key, out var bmp)) return bmp;
        bmp = new Bitmap(16, 16);
        using (var g = Graphics.FromImage(bmp))
        using (var p = new Pen(Theme.Text, 1))
        {
            var frame = new RectangleF(1, 2, 13, 11);
            foreach (var r in Workspace.PresetRects(l))
                g.DrawRectangle(p, (int)Math.Round(frame.X + r.X * frame.Width), (int)Math.Round(frame.Y + r.Y * frame.Height),
                    (int)Math.Round(r.Width * frame.Width), (int)Math.Round(r.Height * frame.Height));
        }
        Cache[key] = bmp;
        return bmp;
    }

    public static Bitmap Dot(Color c)
    {
        var key = "dot" + c.ToArgb();
        if (Cache.TryGetValue(key, out var bmp)) return bmp;
        bmp = new Bitmap(10, 10);
        using (var g = Graphics.FromImage(bmp))
        using (var b = new SolidBrush(c))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(b, 1, 1, 8, 8);
        }
        Cache[key] = bmp;
        return bmp;
    }

    public static Icon AppIcon()
    {
        var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var b = new SolidBrush(Color.FromArgb(43, 87, 154));
            using var path = new GraphicsPath();
            path.AddArc(1, 1, 10, 10, 180, 90); path.AddArc(21, 1, 10, 10, 270, 90);
            path.AddArc(21, 21, 10, 10, 0, 90); path.AddArc(1, 21, 10, 10, 90, 90);
            g.FillPath(b, path);
            using var f = new Font("Consolas", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.DrawString(">_", f, Brushes.White, 3, 6);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }
}
