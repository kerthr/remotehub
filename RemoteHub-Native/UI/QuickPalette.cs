using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>
/// Quick search (Ctrl+Shift+K): type part of a name, address, login or folder, Enter connects.
/// Empty query shows the recently used sessions. Fuzzy matching: "w1" finds "web-01".
/// A row "Connect to …" appears when the text looks like an address.
/// </summary>
public sealed class QuickPalette : Form
{
    readonly TextBox _box;
    readonly ListBox _list;
    readonly Label _hint;
    readonly Action<SessionInfo, bool> _open;   // (session, sftp)
    readonly Action<string> _quick;
    readonly Action<SessionInfo> _edit;
    readonly Action<Snippet, bool> _runSnip;   // (snippet, all terminals)
    readonly Action _manage;
    bool Snips => _runSnip != null;
    readonly List<Row> _rows = new();

    sealed class Row
    {
        public SessionInfo S;
        public Snippet Snip;
        public string Quick;           // "connect to this address" row
        public string Path;
        public int[] Marks = Array.Empty<int>();   // matched character positions in the name
        public int Score;
    }

    const int MaxRows = 40;

    QuickPalette(Form owner, Action<SessionInfo, bool> open, Action<string> quick, Action<SessionInfo> edit,
                 Action<Snippet, bool> runSnip = null, Action manage = null)
    {
        _open = open; _quick = quick; _edit = edit; _runSnip = runSnip; _manage = manage;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        Font = new Font("Segoe UI", 10f);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Border;                 // 1 px frame around the inner panel
        Padding = new Padding(1);

        var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(10, 10, 10, 6) };
        var top = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Theme.Input, Padding = new Padding(8, 7, 8, 4) };
        var glyph = new PictureBox { Dock = DockStyle.Left, Width = 22, Image = Icons.Glyph(Icons.Search, Theme.TextDim), SizeMode = PictureBoxSizeMode.CenterImage, BackColor = Theme.Input };
        _box = new TextBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Input, ForeColor = Theme.Text,
            Font = new Font("Segoe UI", 11f), PlaceholderText = runSnip != null ? L.T("Название или текст команды…") : L.T("Имя, адрес, логин или папка…"),
        };
        top.Controls.Add(_box); top.Controls.Add(glyph);
        top.Paint += (_, e) => { using var p = new Pen(Theme.Accent, 2); e.Graphics.DrawLine(p, 0, top.Height - 1, top.Width, top.Height - 1); };

        _list = new ListBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false, BackColor = Theme.Panel, ForeColor = Theme.Text,
        };
        _hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 22, ForeColor = Theme.TextDim, BackColor = Theme.Panel, TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 8.5f),
            Text = runSnip != null
                ? L.T("↑↓ выбор   Enter в текущую вкладку   Shift+Enter во все терминалы   Ctrl+Enter список команд   Esc закрыть")
                : L.T("↑↓ выбор   Enter подключить   Shift+Enter SFTP   Ctrl+Enter свойства   Esc закрыть"),
        };
        var gap = new Panel { Dock = DockStyle.Top, Height = 6, BackColor = Theme.Panel };
        inner.Controls.Add(_list); inner.Controls.Add(gap); inner.Controls.Add(top); inner.Controls.Add(_hint);
        Controls.Add(inner);

        // size and place: centred near the top of the main window, like a command palette
        var w = Math.Min(owner.ClientSize.Width - 40, LogicalToDeviceUnits(640));
        Size = new Size(Math.Max(LogicalToDeviceUnits(420), w), LogicalToDeviceUnits(420));
        var o = owner.PointToScreen(Point.Empty);
        Location = new Point(o.X + (owner.ClientSize.Width - Width) / 2, o.Y + LogicalToDeviceUnits(60));
        _list.ItemHeight = LogicalToDeviceUnits(44);

        _box.TextChanged += (_, _) => Refill();
        _box.KeyDown += OnKeys;
        _list.KeyDown += OnKeys;
        _list.DrawItem += DrawRow;
        _list.MouseMove += (_, e) => { int i = _list.IndexFromPoint(e.Location); if (i >= 0 && i != _list.SelectedIndex) _list.SelectedIndex = i; };
        _list.MouseClick += (_, e) => { if (_list.IndexFromPoint(e.Location) >= 0) Go(ModifierKeys); };
        Deactivate += (_, _) => Close();
        Refill();
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; /* CS_DROPSHADOW */ return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }   // rounded corners on Windows 11
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void ShowSnippets(Form owner, Action<Snippet, bool> run, Action manage)
    {
        var f = new QuickPalette(owner, null, null, null, run, manage);
        f.FormClosed += (_, _) => f.Dispose();
        f.Show(owner);
        f._box.Focus();
    }

    public static void Show(Form owner, Action<SessionInfo, bool> open, Action<string> quick, Action<SessionInfo> edit)
    {
        var f = new QuickPalette(owner, open, quick, edit);
        f.FormClosed += (_, _) => f.Dispose();
        f.Show(owner);
        f._box.Focus();
    }

    // ------------------------------------------------------------------ search

    void Refill()
    {
        var q = _box.Text.Trim();
        _rows.Clear();
        if (Snips)
        {
            foreach (var sn in Store.Settings.Snippets)
            {
                var (score, marks) = q.Length == 0 ? (1, Array.Empty<int>()) : Match(q, sn.Name ?? "");
                int other = q.Length == 0 ? 0 : Math.Max(Match(q, sn.Text ?? "").score, Match(q, sn.Group ?? "").score) * 2 / 3;
                if (score <= 0 && other <= 0) continue;
                _rows.Add(new Row { Snip = sn, Path = sn.Group ?? "", Marks = score >= other ? marks : Array.Empty<int>(), Score = Math.Max(score, other) });
            }
            if (q.Length > 0) _rows.Sort((a, b) => b.Score.CompareTo(a.Score));
            FillList();
            return;
        }
        var all = Store.Root.AllSessions().ToList();
        if (q.Length == 0)
        {
            foreach (var s in all.OrderByDescending(s => s.LastConnected ?? DateTime.MinValue).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxRows))
                _rows.Add(new Row { S = s, Path = Store.Root.PathOf(s) ?? "" });
        }
        else
        {
            foreach (var s in all)
            {
                var path = Store.Root.PathOf(s) ?? "";
                var (score, marks) = Match(q, s.Name ?? "");
                int other = Math.Max(Math.Max(Match(q, s.Host ?? "").score, Match(q, s.Username ?? "").score), Match(q, path).score) * 2 / 3;
                if (score <= 0 && other <= 0) continue;
                var best = Math.Max(score, other);
                if (s.LastConnected is { } lc && (DateTime.Now - lc).TotalDays < 14) best += 3;   // recent ones a bit higher
                _rows.Add(new Row { S = s, Path = path, Marks = score >= other ? marks : Array.Empty<int>(), Score = best });
            }
            _rows.Sort((a, b) => b.Score != a.Score ? b.Score.CompareTo(a.Score) : string.Compare(a.S.Name, b.S.Name, StringComparison.CurrentCultureIgnoreCase));
            if (_rows.Count > MaxRows) _rows.RemoveRange(MaxRows, _rows.Count - MaxRows);
            // something that looks like an address: offer to connect to it directly
            if (!q.Contains(' ') && (q.Contains('.') || q.Contains(':') || q.Contains('@')) && !_rows.Any(r => string.Equals(r.S.Host, q, StringComparison.OrdinalIgnoreCase)))
                _rows.Add(new Row { Quick = q });
        }
        FillList();
    }

    void FillList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var r in _rows) _list.Items.Add(r);
        _list.EndUpdate();
        if (_list.Items.Count > 0) _list.SelectedIndex = 0;
    }

    /// <summary>Fuzzy match: all query characters in order. Prefix and word starts score higher, gaps lower.</summary>
    static (int score, int[] marks) Match(string q, string text)
    {
        if (text.Length == 0) return (0, Array.Empty<int>());
        int sub = text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase);
        if (sub >= 0)
        {
            int sc = 100 - Math.Min(sub, 30) + (sub == 0 ? 40 : IsWordStart(text, sub) ? 20 : 0) + (q.Length == text.Length ? 30 : 0);
            return (sc, Enumerable.Range(sub, q.Length).ToArray());
        }
        var marks = new List<int>(q.Length);
        int ti = 0, score = 40, last = -2;
        foreach (var qc in q)
        {
            if (char.IsWhiteSpace(qc)) continue;
            int found = -1;
            for (int i = ti; i < text.Length; i++)
                if (char.ToLowerInvariant(text[i]) == char.ToLowerInvariant(qc)) { found = i; break; }
            if (found < 0) return (0, Array.Empty<int>());
            if (found == last + 1) score += 4;
            else score -= Math.Min(found - ti, 6);
            if (IsWordStart(text, found)) score += 5;
            marks.Add(found); last = found; ti = found + 1;
        }
        return (Math.Max(1, score), marks.ToArray());
    }

    static bool IsWordStart(string t, int i) => i == 0 || !char.IsLetterOrDigit(t[i - 1]) || (char.IsUpper(t[i]) && char.IsLower(t[i - 1]));

    // ------------------------------------------------------------------ keys and drawing

    void OnKeys(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape: Close(); e.Handled = e.SuppressKeyPress = true; break;
            case Keys.Down: Step(1); e.Handled = e.SuppressKeyPress = true; break;
            case Keys.Up: Step(-1); e.Handled = e.SuppressKeyPress = true; break;
            case Keys.PageDown: Step(8); e.Handled = e.SuppressKeyPress = true; break;
            case Keys.PageUp: Step(-8); e.Handled = e.SuppressKeyPress = true; break;
            case Keys.Enter: Go(e.Modifiers); e.Handled = e.SuppressKeyPress = true; break;
        }
    }

    void Step(int d)
    {
        if (_list.Items.Count == 0) return;
        _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + d, 0, _list.Items.Count - 1);
    }

    void Go(Keys mods)
    {
        if (Snips && (mods & Keys.Control) != 0) { Close(); _manage?.Invoke(); return; }
        if (_list.SelectedItem is not Row r) return;
        Close();
        if (r.Snip != null) { _runSnip(r.Snip, (mods & Keys.Shift) != 0); return; }
        if (r.Quick != null) { _quick(r.Quick); return; }
        if ((mods & Keys.Control) != 0) _edit(r.S);
        else _open(r.S, (mods & Keys.Shift) != 0);
    }

    void DrawRow(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var r = (Row)_list.Items[e.Index];
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        bool sel = (e.State & DrawItemState.Selected) != 0;
        using (var bg = new SolidBrush(Theme.Panel)) g.FillRectangle(bg, e.Bounds);
        var box = Rectangle.Inflate(e.Bounds, -2, -2);
        if (sel)
        {
            using var path = Rounded(box, LogicalToDeviceUnits(6));
            using var b = new SolidBrush(Theme.Selected);
            g.FillPath(b, path);
            using var bar = new SolidBrush(Theme.Accent);
            g.FillRectangle(bar, box.X, box.Y + LogicalToDeviceUnits(8), LogicalToDeviceUnits(3), box.Height - LogicalToDeviceUnits(16));
        }
        int pad = LogicalToDeviceUnits(12), icon = LogicalToDeviceUnits(16);
        int x = box.X + pad;
        var nameFont = new Font("Segoe UI", 10f);
        var subFont = new Font("Segoe UI", 8.5f);
        var dim = Theme.TextDim;
        try
        {
            if (r.Quick != null)
            {
                g.DrawImage(Icons.Glyph(Icons.Link, Theme.Accent), x, box.Y + (box.Height - icon) / 2, icon, icon);
                x += icon + pad;
                TextRenderer.DrawText(g, L.F("Подключиться к «{0}»", r.Quick), nameFont, new Point(x, box.Y + LogicalToDeviceUnits(4)), Theme.Text, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, L.T("как в адресной строке: ssh://, rdp://, user@host:port…"), subFont, new Point(x, box.Y + LogicalToDeviceUnits(23)), dim, TextFormatFlags.NoPrefix);
                return;
            }
            if (r.Snip != null)
            {
                g.DrawImage(Icons.Glyph(Icons.Terminal, Theme.TextDim), x, box.Y + (box.Height - icon) / 2, icon, icon);
                x += icon + pad;
                DrawMarked(g, string.IsNullOrWhiteSpace(r.Snip.Name) ? r.Snip.Text : r.Snip.Name, r.Marks, nameFont, x, box.Y + LogicalToDeviceUnits(4), sel);
                var cmd = (r.Snip.Text ?? "").Replace("\r", "").Replace("\n", "  ⏎  ");
                using var mono = new Font("Consolas", 8.5f);
                TextRenderer.DrawText(g, cmd, mono, new Rectangle(x, box.Y + LogicalToDeviceUnits(23), box.Right - x - LogicalToDeviceUnits(90), LogicalToDeviceUnits(16)), dim, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                if (!string.IsNullOrWhiteSpace(r.Snip.Group)) Badge(g, r.Snip.Group, subFont, box, pad, dim);
                return;
            }
            var s = r.S;
            g.DrawImage(Icons.ForProtocol(s.Protocol), x, box.Y + (box.Height - icon) / 2, icon, icon);
            x += icon + pad;

            DrawMarked(g, s.Name ?? "", r.Marks, nameFont, x, box.Y + LogicalToDeviceUnits(4), sel);
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

            // second line: login@address:port · folder
            var addr = s.Protocol == Protocol.Local ? (s.LocalShell ?? "")
                     : s.Protocol == Protocol.Serial ? $"{s.SerialPort} · {s.BaudRate}"
                     : (string.IsNullOrEmpty(s.Username) ? "" : s.Username + "@") + s.Host + (s.Port > 0 && s.Port != ProtocolInfo.DefaultPort(s.Protocol) ? ":" + s.Port : "");
            var sub = string.IsNullOrEmpty(r.Path) ? addr : $"{addr}   ·   {r.Path}";
            TextRenderer.DrawText(g, sub, subFont, new Rectangle(x, box.Y + LogicalToDeviceUnits(23), box.Right - x - LogicalToDeviceUnits(70), LogicalToDeviceUnits(16)), dim, flags | TextFormatFlags.EndEllipsis);

            // right: protocol badge
            Badge(g, s.Protocol.ToString().ToUpperInvariant(), subFont, box, pad, dim);
        }
        finally { nameFont.Dispose(); subFont.Dispose(); }
    }

    /// <summary>Text with the matched letters bold in the accent colour.</summary>
    void DrawMarked(Graphics g, string name, int[] marks, Font font0, int x, int y, bool sel)
    {
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        // the accent is too dark on the dark theme's selection; use a lighter blue there
        var markColor = Theme.Dark ? (sel ? Color.FromArgb(150, 205, 255) : Color.FromArgb(110, 170, 240)) : Theme.Accent;
        int cx = x;
        for (int i = 0; i < name.Length;)
        {
            bool m = Array.IndexOf(marks, i) >= 0;
            int j = i + 1;
            while (j < name.Length && (Array.IndexOf(marks, j) >= 0) == m) j++;
            var part = name[i..j];
            using var f = m ? new Font(font0, FontStyle.Bold) : null;
            var font = f ?? font0;
            TextRenderer.DrawText(g, part, font, new Point(cx, y), m ? markColor : Theme.Text, flags);
            cx += TextRenderer.MeasureText(g, part, font, Size.Empty, flags).Width;
            i = j;
        }
    }

    void Badge(Graphics g, string tag, Font font, Rectangle box, int pad, Color color)
    {
        var flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var ts = TextRenderer.MeasureText(g, tag, font, Size.Empty, flags);
        var badge = new Rectangle(box.Right - pad - ts.Width - LogicalToDeviceUnits(10), box.Y + (box.Height - ts.Height - LogicalToDeviceUnits(4)) / 2, ts.Width + LogicalToDeviceUnits(10), ts.Height + LogicalToDeviceUnits(4));
        using (var bp = Rounded(badge, LogicalToDeviceUnits(4)))
        using (var pen = new Pen(Theme.Border))
            g.DrawPath(pen, bp);
        TextRenderer.DrawText(g, tag, font, new Point(badge.X + LogicalToDeviceUnits(5), badge.Y + LogicalToDeviceUnits(2)), color, flags);
    }

    static GraphicsPath Rounded(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        int d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
