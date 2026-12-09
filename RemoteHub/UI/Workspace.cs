using System.Drawing.Drawing2D;
using RemoteHub.Core;
using RemoteHub.Sessions;

namespace RemoteHub.UI;

public enum PaneLayout { Single, Cols2, Rows2, Grid4, Cols3 }

/// <summary>The tiled area holding 1-4 tab panes.</summary>
public class Workspace : Panel, IThemed
{
    readonly TabPane[] _panes = new TabPane[4];
    public PaneLayout CurrentLayout { get; private set; } = PaneLayout.Single;
    public int PaneCount => CurrentLayout switch { PaneLayout.Single => 1, PaneLayout.Cols2 or PaneLayout.Rows2 => 2, PaneLayout.Cols3 => 3, _ => 4 };
    public TabPane ActivePane { get; private set; }
    readonly List<Control> _splits = new();

    public event Action<SessionView> ActiveViewChanged;
    public event Action TabsChanged;
    public event Action<TabPane, SessionView, Point> TabContextMenu;
    public event Action<TabPane, Point> NewTabMenu;
    public event Action<TabPane> NewLocalShell;
    public event Action<TabPane, SessionInfo> SessionDropped;
    public event Action<SessionView> CloseRequested;

    public Workspace()
    {
        for (int i = 0; i < 4; i++)
        {
            var p = new TabPane(this, i);
            _panes[i] = p;
        }
        ActivePane = _panes[0];
        SetLayout(PaneLayout.Single);
    }

    public IEnumerable<TabPane> Panes => _panes.Take(PaneCount);
    public TabPane Pane(int i) => _panes[Math.Clamp(i, 0, PaneCount - 1)];
    public IEnumerable<SessionView> AllViews => _panes.SelectMany(p => p.Tabs);
    public SessionView ActiveView => ActivePane?.Active;

    public void SetLayout(PaneLayout layout)
    {
        CurrentLayout = layout;
        int n = PaneCount;
        // merge tabs from panes that disappear
        for (int i = n; i < 4; i++)
            foreach (var v in _panes[i].Tabs.ToList()) MoveTab(v, _panes[n - 1], -1, false);

        SuspendLayout();
        foreach (var p in _panes) p.Parent?.Controls.Remove(p);
        Controls.Clear();
        foreach (var s in _splits) s.Dispose();
        _splits.Clear();

        Control root = layout switch
        {
            PaneLayout.Single => _panes[0],
            PaneLayout.Cols2 => Split(Orientation.Vertical, _panes[0], _panes[1]),
            PaneLayout.Rows2 => Split(Orientation.Horizontal, _panes[0], _panes[1]),
            PaneLayout.Cols3 => Split(Orientation.Vertical, _panes[0], Split(Orientation.Vertical, _panes[1], _panes[2]), 1 / 3.0),
            _ => Grid()
        };
        root.Dock = DockStyle.Fill;
        Controls.Add(root);
        ResumeLayout(true);
        EqualizeSplits();
        if (Array.IndexOf(_panes, ActivePane) >= n) Activate(_panes[0]);
        foreach (var p in Panes) p.Refresh();
        if (IsHandleCreated) BeginInvoke(() => { foreach (var p in Panes) p.Active?.OnShown(); });
        TabsChanged?.Invoke();
    }

    SplitContainer Split(Orientation o, Control a, Control b, double ratio = 0.5)
    {
        var s = new SplitContainer { Orientation = o, Dock = DockStyle.Fill, SplitterWidth = 4, BackColor = Theme.Border };
        s.Panel1.Controls.Add(a); s.Panel2.Controls.Add(b);
        a.Dock = DockStyle.Fill; b.Dock = DockStyle.Fill;
        _splits.Add(s);
        s.HandleCreated += (_, _) => SetRatio(s, ratio);
        s.SplitterMoved += (_, _) => { foreach (var p in Panes) p.Active?.OnShown(); };
        return s;
    }

    static void SetRatio(SplitContainer s, double ratio)
    {
        int total = s.Orientation == Orientation.Vertical ? s.Width : s.Height;
        if (total > 100) try { s.SplitterDistance = (int)(total * ratio); } catch { }
    }

    Control Grid()
    {
        var top = Split(Orientation.Vertical, _panes[0], _panes[1]);
        var bottom = Split(Orientation.Vertical, _panes[2], _panes[3]);
        bool sync = false;
        top.SplitterMoved += (_, _) => { if (sync) return; sync = true; try { bottom.SplitterDistance = top.SplitterDistance; } catch { } sync = false; };
        bottom.SplitterMoved += (_, _) => { if (sync) return; sync = true; try { top.SplitterDistance = bottom.SplitterDistance; } catch { } sync = false; };
        return Split(Orientation.Horizontal, top, bottom);
    }

    /// <summary>Re-apply 50/50 (or equal) split ratios.</summary>
    public void EqualizeSplits()
    {
        foreach (var s in _splits.OfType<SplitContainer>())
        {
            bool nested3 = CurrentLayout == PaneLayout.Cols3 && s.Panel2.Controls.Count > 0 && s.Panel2.Controls[0] is SplitContainer;
            SetRatio(s, nested3 ? 1 / 3.0 : 0.5);
        }
    }

    public void Activate(TabPane p)
    {
        if (ActivePane == p) return;
        var old = ActivePane;
        ActivePane = p;
        old?.Strip.Invalidate();
        p.Strip.Invalidate();
        ActiveViewChanged?.Invoke(p.Active);
    }

    public void Add(SessionView v, TabPane pane = null)
    {
        pane ??= ActivePane;
        Wire(v);
        pane.Add(v);
        Activate(pane);
        ActiveViewChanged?.Invoke(v);
        TabsChanged?.Invoke();
    }

    void Wire(SessionView v)
    {
        v.StateChanged += (_, _) => { FindPane(v)?.Strip.Invalidate(); if (v == ActiveView) ActiveViewChanged?.Invoke(v); TabsChanged?.Invoke(); };
        v.TitleChanged += (_, _) => FindPane(v)?.Strip.Invalidate();
        v.ActivatedByUser += (_, _) => { var p = FindPane(v); if (p != null && p != ActivePane) Activate(p); };
    }

    public TabPane FindPane(SessionView v) => _panes.FirstOrDefault(p => p.Tabs.Contains(v));

    public void Close(SessionView v)
    {
        var p = FindPane(v);
        if (p == null) return;
        p.Remove(v);
        v.Dispose();
        if (p == ActivePane) ActiveViewChanged?.Invoke(p.Active);
        TabsChanged?.Invoke();
    }

    public void MoveTab(SessionView v, TabPane target, int index = -1, bool activate = true)
    {
        var src = FindPane(v);
        if (src == null) return;
        if (src == target)
        {
            if (index < 0) return;
            src.Reorder(v, index);
            return;
        }
        src.Remove(v);
        target.Add(v, index);
        if (activate) { Activate(target); ActiveViewChanged?.Invoke(v); }
        TabsChanged?.Invoke();
    }

    public void Select(SessionView v)
    {
        var p = FindPane(v);
        if (p == null) return;
        p.Select(v);
        Activate(p);
        ActiveViewChanged?.Invoke(v);
        v.FocusSession();
    }

    public void SelectRelative(int delta)
    {
        var p = ActivePane;
        if (p.Tabs.Count == 0) return;
        int i = p.Tabs.IndexOf(p.Active);
        Select(p.Tabs[(i + delta + p.Tabs.Count) % p.Tabs.Count]);
    }

    public void SelectIndex(int idx)
    {
        var p = ActivePane;
        if (idx < p.Tabs.Count) Select(p.Tabs[idx]);
    }

    internal void RaiseTabMenu(TabPane p, SessionView v, Point screen) => TabContextMenu?.Invoke(p, v, screen);
    internal void RaiseNewTabMenu(TabPane p, Point screen) => NewTabMenu?.Invoke(p, screen);
    internal void RaiseNewLocal(TabPane p) => NewLocalShell?.Invoke(p);
    internal void RaiseSessionDropped(TabPane p, SessionInfo s) => SessionDropped?.Invoke(p, s);
    internal void RaiseClose(SessionView v) => CloseRequested?.Invoke(v);
    internal void RaiseActiveChanged(TabPane p) { if (p == ActivePane) ActiveViewChanged?.Invoke(p.Active); }

    public void ApplyTheme()
    {
        BackColor = Theme.Border;
        foreach (var s in _splits) s.BackColor = Theme.Border;
        foreach (var p in _panes) p.ApplyTheme();
    }
}

public class TabPane : Panel
{
    public readonly Workspace Owner;
    public readonly int Index;
    public readonly TabStrip Strip;
    public readonly Panel Content;
    readonly Label _empty;
    public readonly List<SessionView> Tabs = new();
    public SessionView Active { get; private set; }

    public TabPane(Workspace owner, int index)
    {
        Owner = owner; Index = index;
        Strip = new TabStrip(this) { Dock = DockStyle.Top };
        Content = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
        _empty = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AllowDrop = true,
            Text = "Нет открытых сессий\n\nДвойной щелчок по сессии в списке, перетаскивание её сюда\nили адрес в строке подключения сверху (Enter)",
            Font = new Font("Segoe UI", 10f)
        };
        _empty.DoubleClick += (_, _) => Owner.RaiseNewLocal(this);
        _empty.MouseDown += (_, _) => Owner.Activate(this);
        _empty.DragEnter += (_, e) => e.Effect = e.Data.GetData(typeof(TreeNode)) is TreeNode { Tag: SessionInfo } ? DragDropEffects.Copy : DragDropEffects.None;
        _empty.DragDrop += (_, e) => { if (e.Data.GetData(typeof(TreeNode)) is TreeNode { Tag: SessionInfo s }) Owner.RaiseSessionDropped(this, s); };
        Content.Controls.Add(_empty);
        Controls.Add(Content); Controls.Add(Strip);
        ApplyTheme();
    }

    public void ApplyTheme()
    {
        _empty.BackColor = Theme.Window;
        _empty.ForeColor = Theme.TextDim;
        Strip.Invalidate();
    }

    public void Add(SessionView v, int index = -1)
    {
        if (index < 0 || index > Tabs.Count) Tabs.Add(v); else Tabs.Insert(index, v);
        v.Visible = false;
        v.Dock = DockStyle.Fill;
        Content.Controls.Add(v);
        Select(v);
    }

    public void Remove(SessionView v)
    {
        int i = Tabs.IndexOf(v);
        if (i < 0) return;
        Tabs.RemoveAt(i);
        Content.Controls.Remove(v);
        if (Active == v)
        {
            Active = null;
            if (Tabs.Count > 0) Select(Tabs[Math.Min(i, Tabs.Count - 1)]);
        }
        _empty.Visible = Tabs.Count == 0;
        Strip.Invalidate();
    }

    public void Reorder(SessionView v, int index)
    {
        int i = Tabs.IndexOf(v);
        if (i < 0) return;
        Tabs.RemoveAt(i);
        if (index > i) index--;
        Tabs.Insert(Math.Clamp(index, 0, Tabs.Count), v);
        Strip.Invalidate();
    }

    public void Select(SessionView v)
    {
        if (!Tabs.Contains(v)) return;
        if (Active != v)
        {
            var old = Active;
            Active = v;
            v.Visible = true;
            v.BringToFront();
            if (old != null && old != v) old.Visible = false;
            v.OnShown();
        }
        _empty.Visible = Tabs.Count == 0;
        Strip.Invalidate();
        Strip.EnsureVisible(v);
        Owner.RaiseActiveChanged(this);
    }
}

public class TabStrip : Control
{
    readonly TabPane _pane;
    readonly List<(SessionView v, Rectangle r, Rectangle close)> _layout = new();
    Rectangle _plus, _menu;
    int _hover = -1; bool _hoverClose;
    Point _downAt; SessionView _down;
    int _dropIndex = -1;
    int _scroll;

    public TabStrip(TabPane pane)
    {
        _pane = pane;
        Height = 30;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        AllowDrop = true;
        Font = new Font("Segoe UI", 9f);
        _bold = new Font(Font, FontStyle.Bold);
    }

    readonly Font _bold;

    void Calc(Graphics g)
    {
        _layout.Clear();
        int avail = Width - 56;
        var widths = _pane.Tabs.Select(v => Math.Clamp(TextRenderer.MeasureText(g, Label(v), _bold).Width + 46, 90, 240)).ToList();
        int total = widths.Sum();
        if (total > avail && widths.Count > 0)
        {
            int each = Math.Max(90, avail / widths.Count);
            for (int i = 0; i < widths.Count; i++) widths[i] = Math.Min(widths[i], each);
        }
        int x = 2 - _scroll;
        for (int i = 0; i < widths.Count; i++)
        {
            var r = new Rectangle(x, 3, widths[i], Height - 3);
            _layout.Add((_pane.Tabs[i], r, new Rectangle(r.Right - 20, r.Top + (r.Height - 14) / 2, 14, 14)));
            x += widths[i] + 1;
        }
        int plusX = Math.Min(x + 4, Width - 50);
        _plus = new Rectangle(plusX, 6, 22, Height - 10);
        _menu = new Rectangle(Width - 24, 6, 20, Height - 10);
    }

    string Label(SessionView v) => $"{_pane.Tabs.IndexOf(v) + 1}  {v.Title}";

    public void EnsureVisible(SessionView v)
    {
        using var g = CreateGraphics();
        Calc(g);
        var e = _layout.FirstOrDefault(t => t.v == v);
        if (e.v == null) return;
        if (e.r.Right > Width - 56) _scroll += e.r.Right - (Width - 56);
        else if (e.r.Left < 0) _scroll = Math.Max(0, _scroll + e.r.Left - 2);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Window);
        Calc(g);
        bool paneActive = _pane.Owner.ActivePane == _pane && _pane.Owner.PaneCount > 1;
        using var border = new Pen(Theme.Border);
        g.DrawLine(border, 0, Height - 1, Width, Height - 1);

        for (int i = 0; i < _layout.Count; i++)
        {
            var (v, r, close) = _layout[i];
            if (r.Right < 0 || r.Left > Width - 52) continue;
            bool act = v == _pane.Active;
            using (var b = new SolidBrush(act ? Theme.TabActive : (i == _hover ? Theme.Hover : Theme.Window)))
                g.FillRectangle(b, r);
            if (act)
            {
                g.DrawLine(border, r.Left, r.Top, r.Left, r.Bottom);
                g.DrawLine(border, r.Right, r.Top, r.Right, r.Bottom);
                using var acc = new SolidBrush(paneActive || _pane.Owner.PaneCount == 1 ? Theme.Accent : Theme.TextDim);
                g.FillRectangle(acc, r.Left, r.Top, r.Width + 1, 2);
            }
            else if (i < _layout.Count - 1 && _layout[i + 1].v != _pane.Active)
            {
                g.DrawLine(border, r.Right, r.Top + 7, r.Right, r.Bottom - 7);
            }
            var dot = v.State switch
            {
                ConnState.Connected => Color.FromArgb(46, 170, 70),
                ConnState.Connecting => Color.FromArgb(230, 160, 20),
                ConnState.Disconnected => Color.FromArgb(220, 60, 50),
                _ => Color.Gray
            };
            g.DrawImage(Icons.Dot(dot), r.Left + 8, r.Top + (r.Height - 10) / 2);
            var tr = new Rectangle(r.Left + 22, r.Top, r.Width - 46, r.Height);
            TextRenderer.DrawText(g, Label(v), act ? _bold : Font, tr, act ? Theme.Text : Theme.TextDim,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (act || i == _hover)
            {
                if (i == _hover && _hoverClose) using (var hb = new SolidBrush(Theme.Hover)) g.FillRectangle(hb, close);
                using var cp = new Pen(Theme.TextDim, 1.2f);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawLine(cp, close.Left + 4, close.Top + 4, close.Right - 4, close.Bottom - 4);
                g.DrawLine(cp, close.Right - 4, close.Top + 4, close.Left + 4, close.Bottom - 4);
                g.SmoothingMode = SmoothingMode.None;
            }
        }
        // drop marker
        if (_dropIndex >= 0)
        {
            int x = _dropIndex < _layout.Count ? _layout[_dropIndex].r.Left : (_layout.Count > 0 ? _layout[^1].r.Right : 2);
            using var dp = new Pen(Theme.Accent, 3);
            g.DrawLine(dp, x, 4, x, Height - 2);
        }
        g.DrawImage(Icons.Glyph(Icons.Add, Theme.Text, 14), _plus.Left + 4, _plus.Top + (_plus.Height - 14) / 2);
        if (paneActive) using (var ab = new SolidBrush(Theme.Accent)) g.FillRectangle(ab, Width - 4, 4, 3, Height - 8);
        TextRenderer.DrawText(g, "▾", Font, _menu, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    int HitTab(Point p) => _layout.FindIndex(t => t.r.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTab(e.Location);
        bool hc = h >= 0 && _layout[h].close.Contains(e.Location);
        if (h != _hover || hc != _hoverClose) { _hover = h; _hoverClose = hc; Invalidate(); }
        if (_down != null && e.Button == MouseButtons.Left && (Math.Abs(e.X - _downAt.X) > 8 || Math.Abs(e.Y - _downAt.Y) > 8))
        {
            var v = _down; _down = null;
            DoDragDrop(v, DragDropEffects.Move);
        }
        if (h >= 0) { var v = _layout[h].v; var tip = v.Info.Url(); if (_tip.GetToolTip(this) != tip) _tip.SetToolTip(this, tip); }
    }

    readonly ToolTip _tip = new();

    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _pane.Owner.Activate(_pane);
        int h = HitTab(e.Location);
        if (h >= 0)
        {
            var v = _layout[h].v;
            if (e.Button == MouseButtons.Left)
            {
                if (_layout[h].close.Contains(e.Location)) return;
                _pane.Owner.Select(v);
                _down = v; _downAt = e.Location;
            }
            else if (e.Button == MouseButtons.Right) { _pane.Owner.Select(v); _pane.Owner.RaiseTabMenu(_pane, v, PointToScreen(e.Location)); }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _down = null;
        int h = HitTab(e.Location);
        if (e.Button == MouseButtons.Middle && h >= 0) { _pane.Owner.RaiseClose(_layout[h].v); return; }
        if (e.Button != MouseButtons.Left) return;
        if (h >= 0 && _layout[h].close.Contains(e.Location)) { _pane.Owner.RaiseClose(_layout[h].v); return; }
        if (_plus.Contains(e.Location)) _pane.Owner.RaiseNewTabMenu(_pane, PointToScreen(new Point(_plus.Left, _plus.Bottom)));
        if (_menu.Contains(e.Location)) ShowAllTabsMenu();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && HitTab(e.Location) < 0 && !_plus.Contains(e.Location) && !_menu.Contains(e.Location))
            _pane.Owner.RaiseNewLocal(_pane);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _pane.Owner.Activate(_pane);
        _pane.Owner.SelectRelative(e.Delta > 0 ? -1 : 1);
    }

    void ShowAllTabsMenu()
    {
        var m = new ContextMenuStrip();
        foreach (var v in _pane.Tabs)
        {
            var it = new ToolStripMenuItem(v.Title, Icons.ForProtocol(v.Info.Protocol), (_, _) => _pane.Owner.Select(v)) { Checked = v == _pane.Active };
            m.Items.Add(it);
        }
        if (m.Items.Count == 0) m.Items.Add(new ToolStripMenuItem("(нет вкладок)") { Enabled = false });
        Theme.ApplyMenu(m);
        m.Show(this, new Point(_menu.Left, _menu.Bottom));
    }

    // ---- drag & drop of tabs between panes, and sessions from the tree

    int DropIndexAt(Point client)
    {
        for (int i = 0; i < _layout.Count; i++)
            if (client.X < _layout[i].r.Left + _layout[i].r.Width / 2) return i;
        return _layout.Count;
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeNode)) is TreeNode { Tag: SessionInfo }) { e.Effect = DragDropEffects.Copy; return; }
        var v = GetDragged(e);
        if (v == null) { e.Effect = DragDropEffects.None; return; }
        e.Effect = DragDropEffects.Move;
        var idx = DropIndexAt(PointToClient(new Point(e.X, e.Y)));
        if (idx != _dropIndex) { _dropIndex = idx; Invalidate(); }
    }

    protected override void OnDragLeave(EventArgs e) { _dropIndex = -1; Invalidate(); }

    protected override void OnDragDrop(DragEventArgs e)
    {
        _dropIndex = -1; Invalidate();
        if (e.Data.GetData(typeof(TreeNode)) is TreeNode { Tag: SessionInfo s }) { _pane.Owner.RaiseSessionDropped(_pane, s); return; }
        var v = GetDragged(e);
        if (v == null) return;
        _pane.Owner.MoveTab(v, _pane, DropIndexAt(PointToClient(new Point(e.X, e.Y))));
    }

    static SessionView GetDragged(DragEventArgs e)
    {
        foreach (var t in new[] { typeof(TerminalView), typeof(RdpView), typeof(VncView), typeof(FileBrowserView) })
            if (e.Data.GetData(t) is SessionView v) return v;
        return null;
    }
}
