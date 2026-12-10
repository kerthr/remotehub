using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Session manager: header, search, folder tree, property grid (like Xshell).</summary>
public class SessionTreePanel : UserControl, IThemed
{
    public readonly TreeView Tree;
    readonly TextBox _search;
    readonly ListView _props;
    readonly Label _header;
    readonly Button _close;
    readonly SplitContainer _split;
    readonly Panel _top;

    public event Action<SessionInfo, int> ConnectRequested; // pane index or -1
    public event Action<SessionInfo> SftpRequested;
    public event Action<SessionInfo> EditRequested;
    public event Action<FolderNode> NewSessionRequested;
    public event Action CloseRequested;
    public event Action Changed;
    public Func<int> PaneCount = () => 1;
    /// <summary>Runs a session drag (set by the main window to show the docking overlay).</summary>
    public Action<Func<DragDropEffects>> RunDrag;

    public SessionTreePanel()
    {
        Font = new Font("Segoe UI", 9f);
        _header = new Label { Text = L.T("Управление сессиями"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
        _close = new Button { Text = "✕", Dock = DockStyle.Right, Width = 24, FlatStyle = FlatStyle.Flat, TabStop = false };
        _close.FlatAppearance.BorderSize = 0;
        _close.Click += (_, _) => CloseRequested?.Invoke();
        var hdr = new Panel { Dock = DockStyle.Top, Height = 24 };
        hdr.Controls.Add(_header); hdr.Controls.Add(_close);

        _search = new TextBox { Dock = DockStyle.Top, PlaceholderText = L.T("Поиск сессий… (имя, хост, описание)") };
        _search.TextChanged += (_, _) => Reload();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down) { Tree.Focus(); if (Tree.SelectedNode == null && Tree.Nodes.Count > 0) Tree.SelectedNode = FirstSession(Tree.Nodes) ?? Tree.Nodes[0]; e.Handled = true; }
            if (e.KeyCode == Keys.Enter) { var n = Tree.SelectedNode ?? FirstSession(Tree.Nodes); if (n?.Tag is SessionInfo s) ConnectRequested?.Invoke(s, -1); e.SuppressKeyPress = true; }
            if (e.KeyCode == Keys.Escape) { _search.Clear(); e.SuppressKeyPress = true; }
        };

        Tree = new TreeView
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, AllowDrop = true, LabelEdit = true,
            ShowLines = true, ShowRootLines = true, FullRowSelect = false, ItemHeight = 20, ImageList = BuildImages()
        };
        // the system paints an unfocused selection light grey — a white bar in the dark theme
        Tree.DrawMode = TreeViewDrawMode.OwnerDrawText;
        Tree.DrawNode += OnDrawNode;
        Tree.NodeMouseDoubleClick += (_, e) => { if (e.Node.Tag is SessionInfo s) ConnectRequested?.Invoke(s, -1); };
        Tree.AfterSelect += (_, _) => ShowProps();
        Tree.KeyDown += OnTreeKey;
        Tree.NodeMouseClick += (_, e) => { if (e.Button == MouseButtons.Right) { Tree.SelectedNode = e.Node; ShowMenu(e.Node, e.Location); } };
        Tree.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right && Tree.GetNodeAt(e.Location) == null) ShowMenu(null, e.Location); };
        Tree.BeforeLabelEdit += (_, e) => { if (e.Node.Tag == Store.Root) e.CancelEdit = true; };
        Tree.AfterLabelEdit += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Label)) { e.CancelEdit = true; return; }
            if (e.Node.Tag is SessionInfo s) s.Name = e.Label.Trim();
            else if (e.Node.Tag is FolderNode f) f.Name = e.Label.Trim();
            Save();
            BeginInvoke(ShowProps);
        };
        Tree.AfterExpand += (_, e) => { if (e.Node.Tag is FolderNode f && _search.TextLength == 0) f.Expanded = true; };
        Tree.AfterCollapse += (_, e) => { if (e.Node.Tag is FolderNode f && _search.TextLength == 0) { f.Expanded = false; } };
        Tree.ItemDrag += (_, e) =>
        {
            if (e.Item is not TreeNode n || n.Tag == Store.Root) return;
            // a session goes through the work area's docking overlay (drop on a pane, its tab strip or a side of it)
            if (n.Tag is SessionInfo && RunDrag != null) RunDrag(() => DoDragDrop(n, DragDropEffects.Move | DragDropEffects.Copy));
            else DoDragDrop(n, DragDropEffects.Move | DragDropEffects.Copy);
        };
        Tree.DragOver += OnDragOver;
        Tree.DragDrop += OnDragDrop;

        _props = new ListView { Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, GridLines = true, BorderStyle = BorderStyle.None };
        _props.Columns.Add("", 95); _props.Columns.Add("", 200);
        _props.Resize += (_, _) => { if (_props.Columns.Count == 2) _props.Columns[1].Width = Math.Max(60, _props.ClientSize.Width - _props.Columns[0].Width - 2); };
        _props.DoubleClick += (_, _) => { if (Tree.SelectedNode?.Tag is SessionInfo s) EditRequested?.Invoke(s); };

        _split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 4, FixedPanel = FixedPanel.Panel2 };
        _split.Panel1.Controls.Add(Tree);
        _split.Panel2.Controls.Add(_props);

        _top = new Panel { Dock = DockStyle.Top, Height = 50 };
        _search.Margin = new Padding(2);
        _top.Controls.Add(_search); _top.Controls.Add(hdr);
        _top.Padding = new Padding(0, 0, 0, 3);
        Controls.Add(_split); Controls.Add(_top);
        HandleCreated += (_, _) => { try { _split.SplitterDistance = Math.Max(100, _split.Height - 190); } catch { } };
        Reload();
    }

    static TreeNode FirstSession(TreeNodeCollection nodes)
    {
        foreach (TreeNode n in nodes)
        {
            if (n.Tag is SessionInfo) return n;
            var c = FirstSession(n.Nodes);
            if (c != null) return c;
        }
        return null;
    }

    ImageList BuildImages()
    {
        var il = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        il.Images.Add("folder", Icons.FolderIcon());
        il.Images.Add("root", Icons.Glyph(Icons.People, Color.FromArgb(43, 87, 154)));
        il.Images.Add("team", Icons.Glyph(Icons.People, Color.FromArgb(46, 160, 110)));
        foreach (Protocol p in Enum.GetValues<Protocol>()) il.Images.Add(p.ToString(), Icons.ForProtocol(p));
        return il;
    }

    void OnDrawNode(object sender, DrawTreeNodeEventArgs e)
    {
        if ((e.State & TreeNodeStates.Selected) == 0 || e.Node.IsEditing || e.Bounds.IsEmpty) { e.DrawDefault = true; return; }
        bool focused = Tree.Focused;
        var back = focused ? SystemColors.Highlight : Theme.Selected;
        var fore = focused ? SystemColors.HighlightText : Theme.Text;
        using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
        TextRenderer.DrawText(e.Graphics, e.Node.Text, e.Node.NodeFont ?? Tree.Font, e.Bounds, fore,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    public void ApplyTheme()
    {
        BackColor = Theme.Window;
        _header.ForeColor = Theme.Text; _header.BackColor = Theme.Window;
        _close.BackColor = Theme.Window; _close.ForeColor = Theme.TextDim;
        _top.BackColor = Theme.Window;
        Tree.BackColor = Theme.Panel; Tree.ForeColor = Theme.Text;
        _props.BackColor = Theme.Panel; _props.ForeColor = Theme.Text;
        _props.GridLines = !Theme.Dark;     // the native grid lines are always light: white stripes in the dark theme
        _search.BackColor = Theme.Input; _search.ForeColor = Theme.Text;
        _split.BackColor = Theme.Border;
        Tree.ImageList = BuildImages();
    }

    public void Save() { Store.SaveSessions(); Changed?.Invoke(); }

    public void Reload(object select = null)
    {
        select ??= Tree.SelectedNode?.Tag;
        Tree.BeginUpdate();
        Tree.Nodes.Clear();
        var q = _search.Text.Trim();
        var root = new TreeNode(Store.Root.Name) { ImageKey = "root", SelectedImageKey = "root", Tag = Store.Root };
        if (q.Length == 0) AddFolder(root, Store.Root);
        else
        {
            foreach (var s in Store.Root.AllSessions().Where(s => Match(s, q)).OrderBy(s => s.Name))
            {
                var path = Store.Root.PathOf(s);
                root.Nodes.Add(new TreeNode(string.IsNullOrEmpty(path) ? s.Name : $"{s.Name}  ({path})") { ImageKey = s.Protocol.ToString(), SelectedImageKey = s.Protocol.ToString(), Tag = s, ToolTipText = s.Url() });
            }
        }
        Tree.Nodes.Add(root);
        root.Expand();
        if (q.Length > 0) root.ExpandAll();
        TreeNode found = select == null ? null : Find(Tree.Nodes, select);
        Tree.SelectedNode = found ?? (q.Length > 0 ? FirstSession(Tree.Nodes) : root);
        Tree.EndUpdate();
        ShowProps();
    }

    static bool Match(SessionInfo s, string q) =>
        s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (s.Host ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
        (s.Description ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) || (s.Username ?? "").Contains(q, StringComparison.OrdinalIgnoreCase);

    void AddFolder(TreeNode node, FolderNode f)
    {
        foreach (var sub in f.Folders.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var key = sub.TeamId != null ? "team" : "folder";
            var n = new TreeNode(sub.Name) { ImageKey = key, SelectedImageKey = key, Tag = sub, ToolTipText = sub.TeamId != null ? L.T("Общие сессии команды (зашифрованный файл)") : null };
            AddFolder(n, sub);
            node.Nodes.Add(n);
            if (sub.Expanded) n.Expand();
        }
        foreach (var s in f.Sessions.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            node.Nodes.Add(new TreeNode(s.Name) { ImageKey = s.Protocol.ToString(), SelectedImageKey = s.Protocol.ToString(), Tag = s, ToolTipText = s.Url() });
    }

    static TreeNode Find(TreeNodeCollection nodes, object tag)
    {
        foreach (TreeNode n in nodes)
        {
            if (n.Tag == tag) return n;
            var c = Find(n.Nodes, tag);
            if (c != null) return c;
        }
        return null;
    }

    public void SelectItem(object tag)
    {
        var n = Find(Tree.Nodes, tag);
        if (n != null) { Tree.SelectedNode = n; n.EnsureVisible(); }
    }

    void ShowProps()
    {
        _props.BeginUpdate();
        _props.Items.Clear();
        void Row(string k, string v) => _props.Items.Add(new ListViewItem(new[] { k, v ?? "" }));
        switch (Tree.SelectedNode?.Tag)
        {
            case SessionInfo s:
                Row(L.T("Имя"), s.Name);
                Row(L.T("Тип"), L.T("Сессия"));
                Row(L.T("Протокол"), s.Protocol.ToString().ToUpperInvariant());
                if (s.Protocol == Protocol.Local) Row(L.T("Команда"), s.LocalShell);
                else if (s.Protocol == Protocol.Serial) Row(L.T("Порт"), $"{s.SerialPort} @ {s.BaudRate}");
                else { Row(L.T("Хост"), s.Host); Row(L.T("Порт"), s.Port.ToString()); }
                Row(L.T("Логин"), string.IsNullOrEmpty(s.Domain) ? s.Username : s.Domain + "\\" + s.Username);
                Row(L.T("Пароль"), string.IsNullOrEmpty(s.PasswordEnc) ? (s.UseKey ? L.T("ключ ") + Path.GetFileName(s.KeyFile) : L.T("не сохранён")) : L.T("сохранён"));
                Row(L.T("Описание"), s.Description);
                Row(L.T("Подключение"), s.LastConnected?.ToString("dd.MM.yyyy HH:mm") ?? "—");
                break;
            case FolderNode f:
                Row(L.T("Имя"), f.Name);
                Row(L.T("Тип"), L.T("Папка"));
                Row(L.T("Подпункты"), f.CountItems().ToString());
                Row(L.T("Сессий"), f.AllSessions().Count().ToString());
                break;
        }
        _props.EndUpdate();
    }

    public FolderNode SelectedFolder()
    {
        var n = Tree.SelectedNode;
        if (n == null) return Store.Root;
        if (n.Tag is FolderNode f) return f;
        return n.Parent?.Tag as FolderNode ?? Store.Root.FindParentOf((SessionInfo)n.Tag) ?? Store.Root;
    }

    public SessionInfo SelectedSession => Tree.SelectedNode?.Tag as SessionInfo;

    void OnTreeKey(object sender, KeyEventArgs e)
    {
        var tag = Tree.SelectedNode?.Tag;
        switch (e.KeyCode)
        {
            case Keys.Enter when tag is SessionInfo s: ConnectRequested?.Invoke(s, -1); e.Handled = e.SuppressKeyPress = true; break;
            case Keys.F2: Tree.SelectedNode?.BeginEdit(); e.Handled = true; break;
            case Keys.Delete: DeleteSelected(); e.Handled = true; break;
            case Keys.Enter when e.Alt && tag is SessionInfo s2: EditRequested?.Invoke(s2); e.Handled = true; break;
            case Keys.D when e.Control && tag is SessionInfo s3: Duplicate(s3); e.Handled = true; break;
        }
    }

    void ShowMenu(TreeNode node, Point at)
    {
        var m = new ContextMenuStrip();
        if (node?.Tag is SessionInfo s)
        {
            var c = m.Items.Add(L.T("Подключить"), Icons.Tool(Icons.Play), (_, _) => ConnectRequested?.Invoke(s, -1));
            c.Font = new Font(m.Font, FontStyle.Bold);
            if (PaneCount() > 1)
            {
                var sub = new ToolStripMenuItem(L.T("Подключить в панели"));
                for (int i = 0; i < PaneCount(); i++) { int idx = i; sub.DropDownItems.Add(L.F("Панель {0}", i + 1), null, (_, _) => ConnectRequested?.Invoke(s, idx)); }
                m.Items.Add(sub);
            }
            if (s.Protocol == Protocol.SSH) m.Items.Add(L.T("Открыть SFTP"), Icons.ForProtocol(Protocol.SFTP), (_, _) => SftpRequested?.Invoke(s));
            if (s.Protocol is Protocol.SSH or Protocol.SFTP) m.Items.Add(L.T("Установить SSH-ключ…"), Icons.Glyph(Icons.Lock, Theme.TextDim), (_, _) => SshKeyDialog.ShowFor(FindForm(), s));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(L.T("Свойства…\tAlt+Enter"), Icons.Tool(Icons.Settings), (_, _) => EditRequested?.Invoke(s));
            m.Items.Add(L.T("Переименовать\tF2"), Icons.Tool(Icons.Rename), (_, _) => node.BeginEdit());
            m.Items.Add(L.T("Дублировать\tCtrl+D"), Icons.Tool(Icons.Copy), (_, _) => Duplicate(s));
            m.Items.Add(L.T("Копировать адрес"), null, (_, _) => Clipboard.SetText(s.Protocol == Protocol.Local ? s.LocalShell : s.Host));
            m.Items.Add(L.T("Удалить\tDel"), Icons.Tool(Icons.Delete), (_, _) => DeleteSelected());
            m.Items.Add(new ToolStripSeparator());
        }
        var folder = node == null ? Store.Root : SelectedFolder();
        m.Items.Add(L.T("Новая сессия…"), Icons.Tool(Icons.Add), (_, _) => NewSessionRequested?.Invoke(folder));
        m.Items.Add(L.T("Новая папка"), Icons.Tool(Icons.NewFolder), (_, _) => NewFolder(folder));
        if (node?.Tag is FolderNode f && f != Store.Root)
        {
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(L.T("Подключить все сессии папки"), Icons.Tool(Icons.Play), (_, _) => { foreach (var x in f.AllSessions()) ConnectRequested?.Invoke(x, -1); });
            m.Items.Add(L.T("Переименовать\tF2"), Icons.Tool(Icons.Rename), (_, _) => node.BeginEdit());
            m.Items.Add(L.T("Удалить папку\tDel"), Icons.Tool(Icons.Delete), (_, _) => DeleteSelected());
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(L.T("Развернуть всё"), null, (_, _) => Tree.ExpandAll());
        m.Items.Add(L.T("Свернуть всё"), null, (_, _) => { Tree.CollapseAll(); if (Tree.Nodes.Count > 0) Tree.Nodes[0].Expand(); });
        Theme.ApplyMenu(m);
        m.Show(Tree, at);
    }

    public void NewFolder(FolderNode parent)
    {
        var f = new FolderNode { Name = L.T("Новая папка") };
        parent.Folders.Add(f);
        parent.Expanded = true;
        Save();
        Reload(f);
        Find(Tree.Nodes, f)?.BeginEdit();
    }

    void Duplicate(SessionInfo s)
    {
        var parent = Store.Root.FindParentOf(s) ?? Store.Root;
        var c = s.Clone();
        c.Id = Guid.NewGuid().ToString("N");
        c.Name = s.Name + L.T(" (копия)");
        c.LastConnected = null;
        parent.Sessions.Add(c);
        Save();
        Reload(c);
    }

    void DeleteSelected()
    {
        var n = Tree.SelectedNode;
        if (n == null || n.Tag == Store.Root) return;
        if (n.Tag is SessionInfo s)
        {
            if (MessageBox.Show(L.F("Удалить сессию «{0}»?", s.Name), L.T("Удаление"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Store.Root.FindParentOf(s)?.Sessions.Remove(s);
        }
        else if (n.Tag is FolderNode f)
        {
            if (f.TeamId != null)
            {
                MessageBox.Show(L.T("Это общая папка команды. Отключить её можно в «Инструменты → Общие сессии команды»."), L.T("Удаление"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int cnt = f.CountItems();
            if (MessageBox.Show(L.F("Удалить папку «{0}»{1}?", f.Name, (cnt > 0 ? L.F(" и всё её содержимое ({0})", cnt) : "")), L.T("Удаление"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Store.Root.FindParentOf(f)?.Folders.Remove(f);
        }
        var next = n.NextNode?.Tag ?? n.PrevNode?.Tag ?? n.Parent?.Tag;
        Save();
        Reload(next);
    }

    // ---- drag & drop

    void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeNode)) is not TreeNode src) { e.Effect = DragDropEffects.None; return; }
        var target = Tree.GetNodeAt(Tree.PointToClient(new Point(e.X, e.Y)));
        var folder = target?.Tag as FolderNode ?? target?.Parent?.Tag as FolderNode;
        bool ok = folder != null && !(src.Tag is FolderNode sf && (sf.Contains(folder) || sf.TeamId != null));
        e.Effect = ok ? DragDropEffects.Move : DragDropEffects.None;
        if (target != null) Tree.SelectedNode = target;
    }

    void OnDragDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeNode)) is not TreeNode src) return;
        var target = Tree.GetNodeAt(Tree.PointToClient(new Point(e.X, e.Y)));
        var folder = target?.Tag as FolderNode ?? target?.Parent?.Tag as FolderNode;
        if (folder == null) return;
        if (src.Tag is SessionInfo s)
        {
            var old = Store.Root.FindParentOf(s);
            if (old == folder) return;
            old?.Sessions.Remove(s); folder.Sessions.Add(s);
        }
        else if (src.Tag is FolderNode f)
        {
            if (f.Contains(folder) || f.TeamId != null) return;
            var old = Store.Root.FindParentOf(f);
            if (old == folder) return;
            old?.Folders.Remove(f); folder.Folders.Add(f);
        }
        folder.Expanded = true;
        Save();
        Reload(src.Tag);
    }
}
