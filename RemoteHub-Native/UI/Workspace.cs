using System.Drawing.Drawing2D;
using System.Globalization;
using RemoteHub.Core;
using RemoteHub.Sessions;

namespace RemoteHub.UI;

/// <summary>Ready-made arrangements of panes; <see cref="Custom"/> = built by dragging tabs.</summary>
public enum PaneLayout { Single, Cols2, Rows2, Cols3, Rows3, Grid4, Grid6, Grid9, Grid16, LeftBig, RightBig, TopBig, BottomBig, Custom }

/// <summary>Where a dragged tab lands relative to a pane (or, with Root, to the whole work area).</summary>
public enum DockZone { None, Strip, Center, Left, Right, Top, Bottom }

/// <summary>A node of the pane tree: a pane, or a row/column of nodes with relative sizes.</summary>
abstract class PaneNode { public SplitNode Parent; public double Size = 1; }

sealed class LeafNode : PaneNode
{
    public readonly TabPane Pane;
    /// <summary>Order in which a preset hands out panes (the "main" pane of a layout gets the existing tabs).</summary>
    public int Order;
    public LeafNode(TabPane p) { Pane = p; }
}

sealed class SplitNode : PaneNode
{
    /// <summary>True: children side by side (left → right); false: stacked (top → bottom).</summary>
    public bool Horizontal;
    public readonly List<PaneNode> Kids = new();
    public void Insert(int i, PaneNode n) { n.Parent = this; Kids.Insert(i, n); }
    public void Normalize()
    {
        double sum = Kids.Sum(k => Math.Max(0.01, k.Size));
        foreach (var k in Kids) k.Size = Math.Max(0.01, k.Size) / sum;
    }
}

/// <summary>
/// The work area: any number of tab panes in a tree of rows and columns (like Xshell / an IDE).
/// A tab dragged to the edge of a pane splits it; dragged to the edge of the whole area it gets a full-height
/// column / full-width row; a pane whose last tab leaves disappears. Presets build common arrangements.
/// The splitters between panes are drawn and dragged by the workspace itself.
/// </summary>
public class Workspace : Panel, IThemed
{
    PaneNode _root;
    public PaneLayout CurrentLayout { get; private set; } = PaneLayout.Single;
    public TabPane ActivePane { get; private set; }
    readonly List<(SplitNode split, int index, Rectangle r)> _gaps = new();
    readonly Panel _splitPreview = new() { Visible = false };
    (SplitNode split, int index, Rectangle r)? _dragGap;
    int _dragStart, _dragPos;

    public event Action<SessionView> ActiveViewChanged;
    public event Action TabsChanged;
    /// <summary>The arrangement changed (preset, drag-split, pane removed, splitter moved).</summary>
    public event Action LayoutChanged;
    public event Action<TabPane, SessionView, Point> TabContextMenu;
    public event Action<TabPane, Point> NewTabMenu;
    public event Action<TabPane> NewLocalShell;
    public event Action<TabPane, SessionInfo> SessionDropped;
    public event Action<SessionView> CloseRequested;

    int Gap => Math.Max(4, LogicalToDeviceUnits(5));
    int MinPane => LogicalToDeviceUnits(90);

    public Workspace()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        var p = NewPane();
        _root = new LeafNode(p);
        Controls.Add(p);
        Controls.Add(_splitPreview);
        ActivePane = p;
        PerformLayout();
    }

    TabPane NewPane() => new(this);

    // ------------------------------------------------------------------ tree queries

    static IEnumerable<LeafNode> Leaves(PaneNode n)
    {
        if (n is LeafNode l) { yield return l; yield break; }
        foreach (var k in ((SplitNode)n).Kids)
            foreach (var x in Leaves(k)) yield return x;
    }

    LeafNode LeafOf(TabPane p) => Leaves(_root).FirstOrDefault(l => l.Pane == p);

    /// <summary>Panes in reading order (left to right, top to bottom within each split).</summary>
    public IEnumerable<TabPane> Panes => Leaves(_root).Select(l => l.Pane);
    public int PaneCount => Leaves(_root).Count();
    public int IndexOf(TabPane p) => Panes.ToList().IndexOf(p);
    public TabPane Pane(int i) { var l = Panes.ToList(); return l[Math.Clamp(i, 0, l.Count - 1)]; }
    public IEnumerable<SessionView> AllViews => Panes.SelectMany(p => p.Tabs);
    public SessionView ActiveView => ActivePane?.Active;
    public TabPane FindPane(SessionView v) => Panes.FirstOrDefault(p => p.Tabs.Contains(v));

    // ------------------------------------------------------------------ presets and the layout string

    /// <summary>
    /// Layout spec: "L" = a pane (optional number = which existing pane it reuses first), "H[…]" = side by side,
    /// "V[…]" = stacked; children "size:node" with relative sizes (left out = equal share).
    /// </summary>
    static string PresetSpec(PaneLayout l) => l switch
    {
        PaneLayout.Cols2 => "H[L,L]",
        PaneLayout.Rows2 => "V[L,L]",
        PaneLayout.Cols3 => "H[L,L,L]",
        PaneLayout.Rows3 => "V[L,L,L]",
        PaneLayout.Grid4 => Grid(2, 2),
        PaneLayout.Grid6 => Grid(3, 2),
        PaneLayout.Grid9 => Grid(3, 3),
        PaneLayout.Grid16 => Grid(4, 4),
        PaneLayout.LeftBig => "H[0.6:L0,0.4:V[L1,L2]]",
        PaneLayout.RightBig => "H[0.4:V[L1,L2],0.6:L0]",
        PaneLayout.TopBig => "V[0.6:L0,0.4:H[L1,L2]]",
        PaneLayout.BottomBig => "V[0.4:H[L1,L2],0.6:L0]",
        _ => "L"
    };

    static string Grid(int cols, int rows) =>
        "V[" + string.Join(",", Enumerable.Range(0, rows).Select(_ => "H[" + string.Join(",", Enumerable.Repeat("L", cols)) + "]")) + "]";

    public static string Title(PaneLayout l) => l switch
    {
        PaneLayout.Single => L.T("Одна панель"),
        PaneLayout.Cols2 => L.T("2 рядом"),
        PaneLayout.Rows2 => L.T("2 друг под другом"),
        PaneLayout.Cols3 => L.T("3 рядом"),
        PaneLayout.Rows3 => L.T("3 друг под другом"),
        PaneLayout.Grid4 => "2 × 2",
        PaneLayout.Grid6 => "3 × 2",
        PaneLayout.Grid9 => "3 × 3",
        PaneLayout.Grid16 => "4 × 4",
        PaneLayout.LeftBig => L.T("Большая слева, две справа"),
        PaneLayout.RightBig => L.T("Большая справа, две слева"),
        PaneLayout.TopBig => L.T("Большая сверху, две снизу"),
        PaneLayout.BottomBig => L.T("Большая снизу, две сверху"),
        _ => L.T("Своя раскладка")
    };

    /// <summary>Pane rectangles of a preset in a unit square (for menu icons).</summary>
    public static List<RectangleF> PresetRects(PaneLayout l)
    {
        var res = new List<RectangleF>();
        void Walk(PaneNode n, RectangleF r)
        {
            if (n is LeafNode) { res.Add(r); return; }
            var s = (SplitNode)n; float pos = 0;
            foreach (var k in s.Kids)
            {
                float len = (float)k.Size;
                Walk(k, s.Horizontal ? new RectangleF(r.X + pos * r.Width, r.Y, len * r.Width, r.Height)
                                     : new RectangleF(r.X, r.Y + pos * r.Height, r.Width, len * r.Height));
                pos += len;
            }
        }
        Walk(Parse(PresetSpec(l), () => null), new RectangleF(0, 0, 1, 1));
        return res;
    }

    static PaneNode Parse(string spec, Func<TabPane> make)
    {
        int i = 0;
        PaneNode Node()
        {
            char c = spec[i];
            if (c == 'L')
            {
                i++;
                int st = i; while (i < spec.Length && char.IsDigit(spec[i])) i++;
                return new LeafNode(make()) { Order = i > st ? int.Parse(spec[st..i]) : 1000 };
            }
            if (c is not ('H' or 'V') || i + 1 >= spec.Length || spec[i + 1] != '[') throw new FormatException("layout");
            i += 2;
            var s = new SplitNode { Horizontal = c == 'H' };
            var given = new List<double?>();
            while (true)
            {
                double? size = null;
                int colon = spec.IndexOf(':', i), stop = spec.IndexOfAny(new[] { 'L', 'H', 'V' }, i);
                if (colon >= 0 && colon < stop) { size = double.Parse(spec[i..colon], CultureInfo.InvariantCulture); i = colon + 1; }
                s.Insert(s.Kids.Count, Node());
                given.Add(size);
                if (spec[i] == ',') { i++; continue; }
                if (spec[i] == ']') { i++; break; }
                throw new FormatException("layout");
            }
            double known = given.Where(g => g != null).Sum(g => g.Value);
            int unknown = given.Count(g => g == null);
            for (int k = 0; k < s.Kids.Count; k++) s.Kids[k].Size = given[k] ?? Math.Max(0.05, (1 - known) / Math.Max(1, unknown));
            if (unknown == given.Count) foreach (var k in s.Kids) k.Size = 1.0 / s.Kids.Count;
            s.Normalize();
            if (s.Kids.Count == 0) throw new FormatException("layout");
            return s;
        }
        var root = Node();
        if (i != spec.Length) throw new FormatException("layout");
        return root;
    }

    /// <summary>The current arrangement as a spec string (saved in the settings).</summary>
    public string Spec()
    {
        string S(PaneNode n) => n is LeafNode ? "L"
            : (((SplitNode)n).Horizontal ? "H[" : "V[") + string.Join(",", ((SplitNode)n).Kids.Select(k => k.Size.ToString("0.###", CultureInfo.InvariantCulture) + ":" + S(k))) + "]";
        return S(_root);
    }

    /// <summary>Applies a preset. Existing panes are reused (the main pane first); tabs of panes that disappear go to the last one.</summary>
    public void SetLayout(PaneLayout layout)
    {
        if (layout == PaneLayout.Custom) return;
        Apply(PresetSpec(layout));
        CurrentLayout = layout;
        LayoutChanged?.Invoke();
    }

    /// <summary>Restores a saved spec; false if it can't be read.</summary>
    public bool SetLayoutSpec(string spec)
    {
        try { Parse(spec, () => null); } catch { return false; }
        Apply(spec);
        CurrentLayout = PaneLayout.Custom;
        LayoutChanged?.Invoke();
        return true;
    }

    void Apply(string spec)
    {
        // panes holding tabs are reused first (in reading order), so a smaller layout keeps them
        var old = Panes.OrderByDescending(p => p.Tabs.Count > 0).ToList();
        var root = Parse(spec, () => null);
        // panes are handed out by Order (the preset's main pane gets the current first pane, which holds the tabs)
        var ordered = Leaves(root).OrderBy(l => l.Order).ToList();
        var rebuilt = Rebuild(root, ordered, old);
        var now = Leaves(rebuilt).Select(l => l.Pane).ToList();
        foreach (var gone in old.Where(p => !now.Contains(p)))
        {
            var target = now.Contains(ActivePane) ? ActivePane : now.First();
            foreach (var v in gone.Tabs.ToList()) MoveTabRaw(v, target, -1);
            DropPane(gone);
        }
        _root = rebuilt;
        if (!now.Contains(ActivePane)) Activate(now.First());
        AfterChange();
    }

    /// <summary>Replaces the placeholder leaves of a parsed tree with real panes, reusing <paramref name="old"/> in order.</summary>
    PaneNode Rebuild(PaneNode parsed, List<LeafNode> order, List<TabPane> old)
    {
        var map = new Dictionary<LeafNode, TabPane>();
        for (int i = 0; i < order.Count; i++) map[order[i]] = i < old.Count ? old[i] : NewPane();
        PaneNode Copy(PaneNode n)
        {
            if (n is LeafNode l) return new LeafNode(map[l]) { Size = l.Size };
            var s = (SplitNode)n;
            var c = new SplitNode { Horizontal = s.Horizontal, Size = s.Size };
            foreach (var k in s.Kids) c.Insert(c.Kids.Count, Copy(k));
            return c;
        }
        var root = Copy(parsed);
        foreach (var p in Leaves(root).Select(x => x.Pane)) if (p.Parent != this) Controls.Add(p);
        return root;
    }

    void DropPane(TabPane p)
    {
        if (ActivePane == p) ActivePane = null;
        Controls.Remove(p);
        p.Dispose();
    }

    void AfterChange()
    {
        PerformLayout();
        Invalidate();
        foreach (var p in Panes) p.Strip.Invalidate();
        if (IsHandleCreated) BeginInvoke(() => { foreach (var p in Panes) p.Active?.OnShown(); });
        TabsChanged?.Invoke();
    }

    /// <summary>All splits back to equal shares.</summary>
    public void EqualizeSplits()
    {
        void Eq(PaneNode n) { if (n is SplitNode s) { foreach (var k in s.Kids) { k.Size = 1.0 / s.Kids.Count; Eq(k); } } }
        Eq(_root);
        AfterChange();
        LayoutChanged?.Invoke();
    }

    // ------------------------------------------------------------------ splitting and merging

    /// <summary>Adds a new empty pane next to <paramref name="target"/> (null = at the edge of the whole area).</summary>
    public TabPane SplitPane(TabPane target, DockZone zone)
    {
        if (zone is not (DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom)) return target;
        bool horiz = zone is DockZone.Left or DockZone.Right;
        bool before = zone is DockZone.Left or DockZone.Top;
        var p = NewPane();
        Controls.Add(p);
        var leaf = new LeafNode(p);
        PaneNode at = target == null ? _root : LeafOf(target);
        if (at == null) at = _root;
        double share = target == null ? 0.3 : 0.5;

        if (at.Parent is { } par && par.Horizontal == horiz && target != null)
        {
            // same direction as the existing row/column: the target gives half of its room
            int i = par.Kids.IndexOf(at);
            leaf.Size = at.Size * share; at.Size -= leaf.Size;
            par.Insert(before ? i : i + 1, leaf);
        }
        else if (at == _root && _root is SplitNode rs && rs.Horizontal == horiz)
        {
            // a new full-height column / full-width row at the edge
            foreach (var k in rs.Kids) k.Size *= 1 - share;
            leaf.Size = share;
            rs.Insert(before ? 0 : rs.Kids.Count, leaf);
        }
        else
        {
            var par2 = at.Parent;
            var s = new SplitNode { Horizontal = horiz, Size = at.Size };
            if (par2 != null) { int i = par2.Kids.IndexOf(at); par2.Kids[i] = s; s.Parent = par2; }
            else _root = s;
            at.Parent = null;
            at.Size = 1 - share; leaf.Size = share;
            s.Insert(0, before ? leaf : at);
            s.Insert(1, before ? at : leaf);
        }
        CurrentLayout = PaneLayout.Custom;
        AfterChange();
        LayoutChanged?.Invoke();
        return p;
    }

    /// <summary>Removes an empty pane (never the last one); its room goes to its neighbours.</summary>
    public void RemovePane(TabPane p)
    {
        var leaf = LeafOf(p);
        if (leaf == null || leaf == _root || p.Tabs.Count > 0) return;
        var par = leaf.Parent;
        par.Kids.Remove(leaf);
        par.Normalize();
        if (par.Kids.Count == 1)
        {
            // a row with one child is just that child
            var only = par.Kids[0];
            only.Size = par.Size;
            var gp = par.Parent;
            if (gp == null) { _root = only; only.Parent = null; }
            else
            {
                int i = gp.Kids.IndexOf(par);
                if (only is SplitNode os && os.Horizontal == gp.Horizontal)
                {
                    // same direction as the grandparent: flatten
                    gp.Kids.RemoveAt(i);
                    foreach (var k in os.Kids.ToList().AsEnumerable().Reverse()) { k.Size *= par.Size; gp.Insert(i, k); }
                }
                else { gp.Kids[i] = only; only.Parent = gp; }
            }
        }
        bool wasActive = ActivePane == p;
        DropPane(p);
        if (wasActive || ActivePane == null) Activate(Panes.First());
        CurrentLayout = PaneLayout.Custom;
        AfterChange();
        LayoutChanged?.Invoke();
    }

    void CollapseIfEmpty(TabPane p)
    {
        if (p != null && p.Tabs.Count == 0 && PaneCount > 1 && LeafOf(p) != null) RemovePane(p);
    }

    // ------------------------------------------------------------------ geometry and splitters

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        _gaps.Clear();
        if (_root != null && ClientSize.Width > 0 && ClientSize.Height > 0) Place(_root, ClientRectangle);
    }

    void Place(PaneNode n, Rectangle r)
    {
        if (n is LeafNode l) { if (l.Pane.Bounds != r) l.Pane.Bounds = r; return; }
        var s = (SplitNode)n;
        int gap = Gap, count = s.Kids.Count;
        int total = (s.Horizontal ? r.Width : r.Height) - gap * (count - 1);
        int pos = s.Horizontal ? r.Left : r.Top;
        for (int i = 0; i < count; i++)
        {
            int len = i == count - 1 ? (s.Horizontal ? r.Right : r.Bottom) - pos : Math.Max(0, (int)Math.Round(total * s.Kids[i].Size));
            var kr = s.Horizontal ? new Rectangle(pos, r.Top, len, r.Height) : new Rectangle(r.Left, pos, r.Width, len);
            Place(s.Kids[i], kr);
            pos += len;
            if (i < count - 1)
            {
                _gaps.Add((s, i, s.Horizontal ? new Rectangle(pos, r.Top, gap, r.Height) : new Rectangle(r.Left, pos, r.Width, gap)));
                pos += gap;
            }
        }
    }

    (SplitNode split, int index, Rectangle r)? GapAt(Point p)
    {
        foreach (var g in _gaps) { var r = g.r; r.Inflate(1, 1); if (r.Contains(p)) return g; }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragGap is { } d)
        {
            // the panes are resized on release; meanwhile a bar shows where the splitter goes
            var (lo, hi) = DragLimits(d);
            _dragPos = Math.Clamp(d.split.Horizontal ? e.X : e.Y, lo, hi);
            _splitPreview.Bounds = d.split.Horizontal ? new Rectangle(_dragPos - Gap / 2, d.r.Top, Gap, d.r.Height) : new Rectangle(d.r.Left, _dragPos - Gap / 2, d.r.Width, Gap);
            return;
        }
        var g = GapAt(e.Location);
        Cursor = g == null ? Cursors.Default : g.Value.split.Horizontal ? Cursors.VSplit : Cursors.HSplit;
    }

    (int lo, int hi) DragLimits((SplitNode split, int index, Rectangle r) d)
    {
        // between the far edges of the two neighbouring children, keeping each at least MinPane
        int a = d.split.Horizontal ? _gaps.Where(x => x.split == d.split && x.index == d.index - 1).Select(x => x.r.Right).DefaultIfEmpty(PaneStart(d.split)).First()
                                   : _gaps.Where(x => x.split == d.split && x.index == d.index - 1).Select(x => x.r.Bottom).DefaultIfEmpty(PaneStart(d.split)).First();
        int b = d.split.Horizontal ? _gaps.Where(x => x.split == d.split && x.index == d.index + 1).Select(x => x.r.Left).DefaultIfEmpty(PaneEnd(d.split)).First()
                                   : _gaps.Where(x => x.split == d.split && x.index == d.index + 1).Select(x => x.r.Top).DefaultIfEmpty(PaneEnd(d.split)).First();
        return (a + MinPane, Math.Max(a + MinPane, b - MinPane));
    }

    Rectangle NodeRect(PaneNode n)
    {
        var ls = Leaves(n).Select(l => l.Pane.Bounds).ToList();
        if (ls.Count == 0) return Rectangle.Empty;
        return Rectangle.FromLTRB(ls.Min(r => r.Left), ls.Min(r => r.Top), ls.Max(r => r.Right), ls.Max(r => r.Bottom));
    }

    int PaneStart(SplitNode s) { var r = NodeRect(s); return s.Horizontal ? r.Left : r.Top; }
    int PaneEnd(SplitNode s) { var r = NodeRect(s); return s.Horizontal ? r.Right : r.Bottom; }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || GapAt(e.Location) is not { } g) return;
        _dragGap = g;
        _dragStart = _dragPos = g.split.Horizontal ? g.r.Left + g.r.Width / 2 : g.r.Top + g.r.Height / 2;
        _splitPreview.BackColor = Theme.Accent;
        _splitPreview.Bounds = g.r;
        _splitPreview.Visible = true;
        _splitPreview.BringToFront();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragGap is not { } d) return;
        _dragGap = null;
        _splitPreview.Visible = false;
        if (_dragPos == _dragStart) return;
        // move the room between the two neighbours of the gap
        var a = d.split.Kids[d.index]; var b = d.split.Kids[d.index + 1];
        var ra = NodeRect(a); var rb = NodeRect(b);
        int lenA = d.split.Horizontal ? ra.Width : ra.Height, lenB = d.split.Horizontal ? rb.Width : rb.Height;
        int delta = _dragPos - _dragStart;
        double pair = a.Size + b.Size;
        int sum = Math.Max(1, lenA + lenB);
        a.Size = pair * Math.Clamp(lenA + delta, 1, sum - 1) / sum;
        b.Size = pair - a.Size;
        AfterChange();
        LayoutChanged?.Invoke();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        // double-click on a splitter: equal shares in that row / column
        if (GapAt(e.Location) is not { } g) return;
        foreach (var k in g.split.Kids) k.Size = 1.0 / g.split.Kids.Count;
        AfterChange();
        LayoutChanged?.Invoke();
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (_dragGap == null) Cursor = Cursors.Default; }

    // ------------------------------------------------------------------ tabs

    public void Activate(TabPane p)
    {
        if (p == null || ActivePane == p) return;
        var old = ActivePane;
        ActivePane = p;
        if (old != null && !old.IsDisposed) old.Strip.Invalidate();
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

    public void Close(SessionView v)
    {
        var p = FindPane(v);
        if (p == null) return;
        p.Remove(v);
        v.Dispose();
        if (p == ActivePane) ActiveViewChanged?.Invoke(p.Active);
        TabsChanged?.Invoke();
        CollapseIfEmpty(p);
    }

    void MoveTabRaw(SessionView v, TabPane target, int index)
    {
        var src = FindPane(v);
        if (src == null || src == target) return;
        src.Remove(v);
        target.Add(v, index);
    }

    /// <summary>Moves a tab to another pane (or reorders it); a pane left without tabs disappears.</summary>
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
        CollapseIfEmpty(src);
    }

    /// <summary>Moves a tab into a new pane at a side of its pane (tab menu "Split to the right" etc.).</summary>
    public void SplitWith(SessionView v, DockZone zone, TabPane at = null)
    {
        at ??= FindPane(v);
        if (at == null || (at.Tabs.Count == 1 && at.Tabs[0] == v && FindPane(v) == at)) return;
        var p = SplitPane(at, zone);
        MoveTab(v, p);
        Select(v);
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

    // ------------------------------------------------------------------ drag & drop docking

    /// <summary>
    /// Runs a drag of a tab or of a session from the tree. While it lasts an almost invisible window lies over the
    /// work area: it receives the drop wherever it happens (also over RDP / VNC pictures, which take no drops) and
    /// shows where the tab will go.
    /// </summary>
    public void RunDockDrag(Func<DragDropEffects> doDrag)
    {
        using var overlay = new DockOverlay(this);
        try
        {
            overlay.ShowOver(FindForm());
            doDrag();
        }
        finally { overlay.Close(); }
    }

    /// <summary>What dropping at a screen point would do. Root = at the edge of the whole work area.</summary>
    internal (TabPane pane, DockZone zone, bool root, int index, Rectangle preview) HitDock(Point screen, SessionView dragged)
    {
        var none = ((TabPane)null, DockZone.None, false, -1, Rectangle.Empty);
        var pt = PointToClient(screen);
        if (!ClientRectangle.Contains(pt)) return none;
        int edge = LogicalToDeviceUnits(18);
        var srcPane = dragged != null ? FindPane(dragged) : null;
        bool srcAlone = srcPane != null && srcPane.Tabs.Count == 1;

        // the outer edge of the whole area: a full-height column / full-width row
        if (PaneCount > 1 || !srcAlone)
        {
            DockZone rz = pt.X < edge ? DockZone.Left : pt.X >= Width - edge ? DockZone.Right : pt.Y < edge ? DockZone.Top : pt.Y >= Height - edge ? DockZone.Bottom : DockZone.None;
            if (rz != DockZone.None && PaneCount > 1)
            {
                var r = ClientRectangle;
                int w = r.Width * 3 / 10, h = r.Height * 3 / 10;
                var pr = rz switch { DockZone.Left => new Rectangle(0, 0, w, r.Height), DockZone.Right => new Rectangle(r.Width - w, 0, w, r.Height), DockZone.Top => new Rectangle(0, 0, r.Width, h), _ => new Rectangle(0, r.Height - h, r.Width, h) };
                return (null, rz, true, -1, RectangleToScreen(pr));
            }
        }

        var pane = Panes.FirstOrDefault(p => p.Bounds.Contains(pt));
        if (pane == null) return none;
        var local = new Point(pt.X - pane.Left, pt.Y - pane.Top);
        if (local.Y < pane.Strip.Height)
            return (pane, DockZone.Strip, false, pane.Strip.DropIndexAt(local), Rectangle.Empty);

        var c = new Rectangle(0, pane.Strip.Height, pane.Width, pane.Height - pane.Strip.Height);
        double fx = (local.X - c.Left) / (double)Math.Max(1, c.Width), fy = (local.Y - c.Top) / (double)Math.Max(1, c.Height);
        // nearest side within the outer quarter, otherwise the middle (= into this pane)
        var dists = new[] { (DockZone.Left, fx), (DockZone.Right, 1 - fx), (DockZone.Top, fy), (DockZone.Bottom, 1 - fy) };
        var (zone, dist) = dists.OrderBy(d => d.Item2).First();
        if (dist > 0.25) zone = DockZone.Center;
        if (pane == srcPane && (zone == DockZone.Center || srcAlone)) return none;   // nothing would change

        var pr2 = zone switch
        {
            DockZone.Left => new Rectangle(c.Left, c.Top, c.Width / 2, c.Height),
            DockZone.Right => new Rectangle(c.Left + c.Width / 2, c.Top, c.Width - c.Width / 2, c.Height),
            DockZone.Top => new Rectangle(c.Left, c.Top, c.Width, c.Height / 2),
            DockZone.Bottom => new Rectangle(c.Left, c.Top + c.Height / 2, c.Width, c.Height - c.Height / 2),
            _ => new Rectangle(0, 0, pane.Width, pane.Height)
        };
        return (pane, zone, false, -1, pane.RectangleToScreen(pr2));
    }

    /// <summary>Carries out a drop: into a pane, its tab strip, or a new pane split off at a side.</summary>
    internal void DropAt(SessionView dragged, SessionInfo session, (TabPane pane, DockZone zone, bool root, int index, Rectangle preview) t)
    {
        if (t.zone == DockZone.None) return;
        TabPane target = t.pane;
        if (t.zone is DockZone.Left or DockZone.Right or DockZone.Top or DockZone.Bottom)
            target = SplitPane(t.root ? null : t.pane, t.zone);
        if (dragged != null)
        {
            if (FindPane(dragged) == target) { if (t.zone == DockZone.Strip) target.Reorder(dragged, t.index); return; }
            MoveTab(dragged, target, t.zone == DockZone.Strip ? t.index : -1);
            Select(dragged);
        }
        else if (session != null) { Activate(target); SessionDropped?.Invoke(target, session); }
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
        foreach (var p in Panes) p.ApplyTheme();
    }
}

/// <summary>
/// Drop target over the work area during a drag. Nearly transparent (it must exist to receive the drop over
/// ActiveX pictures), plus a translucent click-through window showing where the tab will land.
/// </summary>
sealed class DockOverlay : Form
{
    readonly Workspace _ws;
    readonly PreviewForm _preview = new();
    TabStrip _markedStrip;

    public DockOverlay(Workspace ws)
    {
        _ws = ws;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        Opacity = 0.01;
        AllowDrop = true;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x80 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/; return cp; }
    }

    public void ShowOver(Form owner)
    {
        Bounds = _ws.RectangleToScreen(_ws.ClientRectangle);
        Show(owner);
    }

    static (SessionView v, SessionInfo s) Payload(DragEventArgs e)
    {
        foreach (var t in new[] { typeof(TerminalView), typeof(RdpView), typeof(VncView), typeof(FileBrowserView) })
            if (e.Data.GetData(t) is SessionView v) return (v, null);
        if (e.Data.GetData(typeof(TreeNode)) is TreeNode { Tag: SessionInfo s }) return (null, s);
        return (null, null);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        var (v, s) = Payload(e);
        var t = v == null && s == null ? default : _ws.HitDock(new Point(e.X, e.Y), v);
        e.Effect = t.zone == DockZone.None ? DragDropEffects.None : v != null ? DragDropEffects.Move : DragDropEffects.Copy;
        Mark(t.zone == DockZone.Strip ? t.pane.Strip : null, t.index);
        if (t.zone is DockZone.None or DockZone.Strip) _preview.Hide();
        else _preview.ShowAt(t.preview, this);
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        var (v, s) = Payload(e);
        Clear();
        if (v == null && s == null) return;
        var t = _ws.HitDock(new Point(e.X, e.Y), v);
        // after the drag loop has ended: splitting re-parents windows
        _ws.BeginInvoke(() => _ws.DropAt(v, s, t));
    }


    protected override void OnDragLeave(EventArgs e) => Clear();

    void Mark(TabStrip strip, int index)
    {
        if (_markedStrip != null && _markedStrip != strip && !_markedStrip.IsDisposed) _markedStrip.SetDropMarker(-1);
        _markedStrip = strip;
        strip?.SetDropMarker(index);
    }

    void Clear() { Mark(null, -1); _preview.Hide(); }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        Clear();
        _preview.Dispose();
        base.OnFormClosed(e);
    }

    /// <summary>Translucent accent rectangle that lets the mouse and the drop through.</summary>
    sealed class PreviewForm : Form
    {
        public PreviewForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None; Opacity = 0.35;
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ExStyle |= 0x20 /*TRANSPARENT*/ | 0x80000 /*LAYERED*/ | 0x80 | 0x08000000; return cp; }
        }
        public void ShowAt(Rectangle r, Form owner)
        {
            BackColor = Theme.Accent;
            if (Bounds != r) Bounds = r;
            if (!Visible) Show(owner);
        }
    }
}

public class TabPane : Panel
{
    public readonly Workspace Owner;

    /// <summary>Menu of an empty pane (right click on it or on its tab strip): close it.</summary>
    internal void ShowPaneMenu(Point screen)
    {
        if (Tabs.Count > 0 || Owner.PaneCount < 2) return;
        var m = new ContextMenuStrip();
        Theme.ApplyMenu(m);
        m.Items.Add(L.T("Закрыть панель"), Icons.Tool(Icons.Close), (_, _) => BeginInvoke(() => Owner.RemovePane(this)));
        m.Closed += (_, _) => BeginInvoke(m.Dispose);
        Theme.ShowMenu(m, screen);
    }
    /// <summary>Position in reading order (for "Pane N" in menus).</summary>
    public int Index => Owner.IndexOf(this);
    public readonly TabStrip Strip;
    public readonly Panel Content;
    readonly Label _empty;
    public readonly List<SessionView> Tabs = new();
    public SessionView Active { get; private set; }

    public TabPane(Workspace owner)
    {
        Owner = owner;
        Strip = new TabStrip(this) { Dock = DockStyle.Top };
        Content = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black };
        _empty = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, AllowDrop = true,
            Text = L.T("Нет открытых сессий\n\nДвойной щелчок по сессии в списке, перетаскивание её сюда\nили адрес в строке подключения сверху (Enter)\n\nВкладку можно перетащить к краю любой панели — она откроется рядом.\nПустую панель закрывает правый щелчок."),
            Font = new Font("Segoe UI", 10f)
        };
        _empty.DoubleClick += (_, _) => Owner.RaiseNewLocal(this);
        _empty.MouseDown += (_, e) => { Owner.Activate(this); if (e.Button == MouseButtons.Right) ShowPaneMenu(Cursor.Position); };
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
        int avail = Width - Reserve;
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

    /// <summary>Space at the right end kept for the "+" and "▾" buttons: tabs never draw or react there.</summary>
    const int Reserve = 56;

    bool Overflow => _layout.Count > 0 && (_layout[^1].r.Right > Width - Reserve || _layout[0].r.Left < 2);

    public void EnsureVisible(SessionView v)
    {
        using var g = CreateGraphics();
        Calc(g);
        var e = _layout.FirstOrDefault(t => t.v == v);
        if (e.v == null) return;
        if (e.r.Right > Width - Reserve) _scroll += e.r.Right - (Width - Reserve);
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

        // the last visible tab is cut at the button area instead of covering "+" and "▾"
        g.SetClip(new Rectangle(0, 0, Math.Max(0, Width - Reserve), Height));
        for (int i = 0; i < _layout.Count; i++)
        {
            var (v, r, close) = _layout[i];
            if (r.Right < 0 || r.Left > Width - Reserve) continue;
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
        g.ResetClip();
        // more tabs than fit: a divider shows where the strip is cut off
        if (Overflow) g.DrawLine(border, Width - Reserve, 6, Width - Reserve, Height - 6);
        g.DrawImage(Icons.Glyph(Icons.Add, Theme.Text, 14), _plus.Left + 4, _plus.Top + (_plus.Height - 14) / 2);
        if (paneActive) using (var ab = new SolidBrush(Theme.Accent)) g.FillRectangle(ab, Width - 4, 4, 3, Height - 8);
        TextRenderer.DrawText(g, "▾", Font, _menu, Theme.TextDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    int HitTab(Point p) => p.X >= Width - Reserve ? -1 : _layout.FindIndex(t => t.r.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int h = HitTab(e.Location);
        bool hc = h >= 0 && _layout[h].close.Contains(e.Location);
        if (h != _hover || hc != _hoverClose) { _hover = h; _hoverClose = hc; Invalidate(); }
        if (_down != null && e.Button == MouseButtons.Left && (Math.Abs(e.X - _downAt.X) > 8 || Math.Abs(e.Y - _downAt.Y) > 8))
        {
            var v = _down; _down = null;
            // to another pane, onto a tab strip, or to a side of a pane / of the work area to split it
            _pane.Owner.RunDockDrag(() => DoDragDrop(v, DragDropEffects.Move));
            // the drag ran its own message loop: tabs may have moved or closed, the index above is stale
            return;
        }
        // the session (server) name, not the connection address: tab titles are cut off when there are many
        var tip = h >= 0 && h < _layout.Count ? TipFor(_layout[h].v) : "";
        if (_tip.GetToolTip(this) != tip) _tip.SetToolTip(this, tip);
    }

    readonly ToolTip _tip = new();

    /// <summary>Tab tooltip: the saved session name; a renamed tab also shows its own title.</summary>
    static string TipFor(SessionView v)
    {
        var name = string.IsNullOrWhiteSpace(v.Info.Name) ? v.Title : v.Info.Name.Trim();
        if (!string.IsNullOrWhiteSpace(v.Title) && !string.Equals(v.Title, name, StringComparison.OrdinalIgnoreCase) && v.Info.Protocol != Protocol.Local)
            return $"{name}\n{v.Title}";
        return name ?? "";
    }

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
        else if (e.Button == MouseButtons.Right && _pane.Tabs.Count == 0 && e.X < Width - Reserve) _pane.ShowPaneMenu(PointToScreen(e.Location));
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
        if (m.Items.Count == 0) m.Items.Add(new ToolStripMenuItem(L.T("(нет вкладок)")) { Enabled = false });
        Theme.ApplyMenu(m);
        Theme.ShowMenu(m, PointToScreen(new Point(_menu.Right, _menu.Bottom)), alignRight: true);
    }

    // ---- drag & drop of tabs between panes, and sessions from the tree

    /// <summary>Insertion marker drawn while a tab is dragged over this strip (-1 = none).</summary>
    internal void SetDropMarker(int index)
    {
        if (index == _dropIndex) return;
        _dropIndex = index;
        Invalidate();
    }

    internal int DropIndexAt(Point client)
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
