using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using RemoteHub.Core;
using RemoteHub.Sessions;

namespace RemoteHub.UI;

public class MainForm : Form
{
    readonly MenuStrip _menu = new();
    readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2), ImageScalingSize = new Size(16, 16) };
    readonly ToolStrip _address = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 3, 6, 3), Stretch = true };
    readonly ToolStripComboBox _addrBox = new() { AutoSize = false, Width = 500, FlatStyle = FlatStyle.Flat };
    readonly ToolStrip _compose = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Bottom, Padding = new Padding(6, 2, 6, 2) };
    readonly ToolStripTextBox _composeText = new() { AutoSize = false, Width = 500 };
    readonly ToolStripComboBox _composeTarget = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    readonly StatusStrip _status = new() { SizingGrip = true };
    readonly SplitContainer _main = new() { Dock = DockStyle.Fill, SplitterWidth = 4 };
    readonly SessionTreePanel _tree = new() { Dock = DockStyle.Fill };
    readonly Workspace _ws = new() { Dock = DockStyle.Fill };
    readonly Dictionary<string, ToolStripStatusLabel> _sl = new();
    ToolStripButton _broadcastBtn;
    ToolStripMenuItem _broadcastMenu, _treeMenu, _treeRightMenu, _toolbarMenu, _addressMenu, _statusMenu, _composeMenu, _lightMenu, _darkMenu;
    readonly Dictionary<PaneLayout, (ToolStripButton btn, ToolStripMenuItem mi)> _layoutItems = new();
    bool _broadcast, _fullScreen;
    FormWindowState _preFsState; Rectangle _preFsBounds;
    readonly System.Windows.Forms.Timer _keyTimer = new() { Interval = 500 };

    public MainForm()
    {
        Text = "RemoteHub";
        Icon = Icons.AppIcon();
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        KeyPreview = true;
        MinimumSize = new Size(800, 500);
        var s = Store.Settings;
        if (s.Bounds is { Length: 4 }) { StartPosition = FormStartPosition.Manual; Bounds = new Rectangle(s.Bounds[0], s.Bounds[1], s.Bounds[2], s.Bounds[3]); }
        else Size = new Size(1400, 860);
        if (s.Maximized) WindowState = FormWindowState.Maximized;

        BuildMenu();
        BuildToolbar();
        BuildAddressBar();
        BuildCompose();
        BuildStatus();

        _tree.ConnectRequested += (si, pane) => OpenSession(si, pane >= 0 ? _ws.Pane(pane) : null);
        _tree.SftpRequested += si => OpenSftp(si, null);
        _tree.EditRequested += EditSession;
        _tree.NewSessionRequested += NewSession;
        _tree.CloseRequested += () => SetTreeVisible(false);
        _tree.Changed += RefreshAutocomplete;
        _tree.PaneCount = () => _ws.PaneCount;

        _ws.ActiveViewChanged += _ => { UpdateStatus(); UpdateTitle(); };
        _ws.TabsChanged += () => { UpdateStatus(); UpdateTitle(); };
        _ws.TabContextMenu += ShowTabMenu;
        _ws.NewTabMenu += ShowNewTabMenu;
        _ws.NewLocalShell += p => OpenLocal("powershell.exe", p);
        _ws.SessionDropped += (p, si) => OpenSession(si, p);
        _ws.CloseRequested += CloseTab;

        Controls.Add(_main);
        Controls.Add(_compose);
        Controls.Add(_status);
        Controls.Add(_address);
        Controls.Add(_tools);
        Controls.Add(_menu);
        MainMenuStrip = _menu;
        ArrangeSplit();

        _keyTimer.Tick += (_, _) => UpdateKeys();
        _keyTimer.Start();

        Theme.Changed += ApplyTheme;
        ApplyTheme();
        SetLayout(Enum.TryParse<PaneLayout>(s.Layout, out var l) ? l : PaneLayout.Single);
        _tools.Visible = s.ToolbarVisible; _address.Visible = s.AddressBarVisible; _status.Visible = s.StatusBarVisible; _compose.Visible = s.ComposeBarVisible;
        SyncViewMenu();
        Shown += (_, _) =>
        {
            ArrangeSplit();
            _ws.EqualizeSplits();
            _tree.Tree.Focus();
            foreach (var a in Environment.GetCommandLineArgs().Skip(1))
            {
                if (a.StartsWith("--layout=") && Enum.TryParse<PaneLayout>(a[9..], true, out var lay)) SetLayout(lay);
                else if (a == "--distribute") DistributeTabs();
                else if (a == "--dark") SetTheme("Dark");
                else if (a == "--light") SetTheme("Light");
                else if (a == "--new-session") BeginInvoke(() => NewSession(Store.Root));
                else if (!a.StartsWith("--")) QuickConnect(a);
            }
        };
    }

    // ================================================================== building UI

    ToolStripMenuItem Mi(string text, string glyph, Action a, Keys keys = Keys.None, string keyText = null)
    {
        var mi = new ToolStripMenuItem(text, glyph == null ? null : Icons.Tool(glyph), (_, _) => a()) { Tag = glyph };
        if (keys != Keys.None) mi.ShortcutKeys = keys;
        if (keyText != null) mi.ShortcutKeyDisplayString = keyText;
        return mi;
    }

    void BuildMenu()
    {
        _menu.Padding = new Padding(4, 2, 0, 2);
        var file = new ToolStripMenuItem("Файл");
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            Mi("Новая сессия…", Icons.Add, () => NewSession(_tree.SelectedFolder()), Keys.Control | Keys.N),
            Mi("Новая папка", Icons.NewFolder, () => _tree.NewFolder(_tree.SelectedFolder())),
            Mi("Быстрое подключение", Icons.Link, FocusAddress, Keys.None, "Ctrl+Shift+L"),
            new ToolStripSeparator(),
            Mi("Локальный терминал (PowerShell)", Icons.Terminal, () => OpenLocal("powershell.exe"), Keys.Control | Keys.T),
            Mi("Командная строка (CMD)", Icons.Terminal, () => OpenLocal("cmd.exe")),
            new ToolStripSeparator(),
            Sub("Импорт", Icons.Import,
                Mi("Сессии Xshell (папка *.xsh)…", null, ImportXshell),
                Mi("Сессии PuTTY (реестр)", null, ImportPutty),
                Mi("Файлы .rdp…", null, ImportRdp),
                Mi("RemoteHub JSON…", null, ImportJson)),
            Sub("Экспорт", Icons.Export,
                Mi("Все сессии в JSON…", null, () => ExportJson(false)),
                Mi("Все сессии в JSON с паролями (только для этого пользователя Windows)…", null, () => ExportJson(true))),
            Mi("Открыть папку данных", Icons.FolderOpen, () => System.Diagnostics.Process.Start("explorer.exe", $"\"{Store.Dir}\"")),
            new ToolStripSeparator(),
            Mi("Выход", null, Close, Keys.Alt | Keys.F4)
        });

        var edit = new ToolStripMenuItem("Правка");
        edit.DropDownItems.AddRange(new ToolStripItem[]
        {
            Mi("Копировать", Icons.Copy, () => _ws.ActiveView?.Copy(), Keys.None, "Ctrl+Shift+C"),
            Mi("Вставить", Icons.Paste, () => _ws.ActiveView?.Paste(), Keys.None, "Ctrl+Shift+V"),
            Mi("Выделить всё", null, () => _ws.ActiveView?.SelectAll()),
            Mi("Найти…", Icons.Search, () => _ws.ActiveView?.Find(), Keys.None, "Ctrl+Shift+F"),
            new ToolStripSeparator(),
            Mi("Очистить экран", Icons.Clear, () => _ws.ActiveView?.ClearScreen()),
            Mi("Шрифт крупнее", null, () => _ws.ActiveView?.ChangeFontSize(1), Keys.None, "Ctrl+="),
            Mi("Шрифт мельче", null, () => _ws.ActiveView?.ChangeFontSize(-1), Keys.None, "Ctrl+-"),
        });

        var view = new ToolStripMenuItem("Вид");
        _treeMenu = Mi("Управление сессиями", Icons.People, () => SetTreeVisible(!Store.Settings.TreeVisible), Keys.F9);
        _treeRightMenu = Mi("Список сессий справа", null, () => { Store.Settings.TreeOnRight = !Store.Settings.TreeOnRight; ArrangeSplit(); SyncViewMenu(); Store.SaveSettings(); });
        _toolbarMenu = Mi("Панель инструментов", null, () => { _tools.Visible = !_tools.Visible; Store.Settings.ToolbarVisible = _tools.Visible; SyncViewMenu(); Store.SaveSettings(); });
        _addressMenu = Mi("Адресная строка", null, () => { _address.Visible = !_address.Visible; Store.Settings.AddressBarVisible = _address.Visible; SyncViewMenu(); Store.SaveSettings(); });
        _composeMenu = Mi("Панель отправки команд", Icons.Send, () => { _compose.Visible = !_compose.Visible; Store.Settings.ComposeBarVisible = _compose.Visible; SyncViewMenu(); Store.SaveSettings(); if (_compose.Visible) _composeText.Focus(); });
        _statusMenu = Mi("Строка состояния", null, () => { _status.Visible = !_status.Visible; Store.Settings.StatusBarVisible = _status.Visible; SyncViewMenu(); Store.SaveSettings(); });
        _lightMenu = Mi("Светлая тема", null, () => SetTheme("Light"));
        _darkMenu = Mi("Тёмная тема", null, () => SetTheme("Dark"));
        view.DropDownItems.AddRange(new ToolStripItem[]
        {
            _treeMenu, _treeRightMenu, new ToolStripSeparator(), _toolbarMenu, _addressMenu, _composeMenu, _statusMenu,
            new ToolStripSeparator(), _lightMenu, _darkMenu, new ToolStripSeparator(),
            Mi("Полноэкранный режим", Icons.FullScreen, ToggleFullScreen, Keys.F11)
        });

        var session = new ToolStripMenuItem("Сессия");
        session.DropDownItems.AddRange(new ToolStripItem[]
        {
            Mi("Переподключить", Icons.Refresh, () => _ws.ActiveView?.Reconnect(), Keys.None, "Ctrl+Shift+R"),
            Mi("Отключить", Icons.Stop, () => _ws.ActiveView?.Disconnect()),
            Mi("Дублировать вкладку", Icons.Copy, () => DuplicateTab(_ws.ActiveView), Keys.None, "Ctrl+Shift+D"),
            Mi("Открыть SFTP для этой сессии", Icons.FolderOpen, () => { if (_ws.ActiveView != null) OpenSftpFor(_ws.ActiveView); }, Keys.None, "Ctrl+Shift+S"),
            Mi("Свойства сессии…", Icons.Settings, () => { if (_ws.ActiveView != null) EditSession(_ws.ActiveView.Info); }),
            Mi("Записывать лог…", Icons.Record, () => { if (_ws.ActiveView != null) ToggleLogFor(_ws.ActiveView); }),
            new ToolStripSeparator(),
            Mi("Закрыть вкладку", Icons.Close, () => { if (_ws.ActiveView != null) CloseTab(_ws.ActiveView); }, Keys.None, "Ctrl+Shift+W"),
            Mi("Переподключить все отключённые", Icons.Refresh, () => { foreach (var v in _ws.AllViews.Where(v => v.State == ConnState.Disconnected)) v.Reconnect(); }),
        });

        var window = new ToolStripMenuItem("Окно");
        foreach (var (lay, text, c, r) in new[] { (PaneLayout.Single, "Одна панель", 1, 1), (PaneLayout.Cols2, "2 × 1 (рядом)", 2, 1), (PaneLayout.Rows2, "1 × 2 (друг под другом)", 1, 2), (PaneLayout.Cols3, "3 × 1", 3, 1), (PaneLayout.Grid4, "2 × 2", 2, 2) })
        {
            var mi = new ToolStripMenuItem(text, Icons.Layout(c, r), (_, _) => SetLayout(lay));
            window.DropDownItems.Add(mi);
            _layoutItems[lay] = (null, mi);
        }
        window.DropDownItems.AddRange(new ToolStripItem[]
        {
            Mi("Выровнять панели", null, () => _ws.EqualizeSplits()),
            Mi("Разложить вкладки по панелям", null, DistributeTabs),
            new ToolStripSeparator(),
            Mi("Следующая вкладка", null, () => _ws.SelectRelative(1), Keys.None, "Ctrl+Tab"),
            Mi("Предыдущая вкладка", null, () => _ws.SelectRelative(-1), Keys.None, "Ctrl+Shift+Tab"),
            Mi("Следующая панель", null, NextPane, Keys.None, "Ctrl+Shift+P"),
        });

        var tools = new ToolStripMenuItem("Инструменты");
        _broadcastMenu = Mi("Ввод во все терминалы", Icons.Broadcast, ToggleBroadcast, Keys.None, "Ctrl+Shift+B");
        tools.DropDownItems.AddRange(new ToolStripItem[]
        {
            _broadcastMenu,
            new ToolStripSeparator(),
            Mi("PowerShell", Icons.Terminal, () => OpenLocal("powershell.exe")),
            Mi("PowerShell 7 (pwsh)", Icons.Terminal, () => OpenLocal("pwsh.exe")),
            Mi("CMD", Icons.Terminal, () => OpenLocal("cmd.exe")),
            Mi("WSL", Icons.Terminal, () => OpenLocal("wsl.exe")),
            new ToolStripSeparator(),
            Mi("Удалить сохранённые ключи хостов…", Icons.Lock, ClearKnownHosts),
            Mi("Параметры…", Icons.Settings, ShowOptions),
        });

        var help = new ToolStripMenuItem("Помощь");
        help.DropDownItems.AddRange(new ToolStripItem[]
        {
            Mi("Горячие клавиши", Icons.Keyboard, ShowShortcuts),
            Mi("Формат адресной строки", Icons.Info, ShowAddressHelp),
            Mi("О программе", Icons.Help, () => MessageBox.Show(this, "RemoteHub 1.0\nМенеджер SSH / Telnet / RDP / VNC / SFTP / FTP / Serial / локальных консолей.\n\nДанные: " + Store.Dir, "О программе")),
        });

        _menu.Items.AddRange(new ToolStripItem[] { file, edit, view, session, window, tools, help });
    }

    static ToolStripMenuItem Sub(string text, string glyph, params ToolStripItem[] items)
    {
        var m = new ToolStripMenuItem(text, Icons.Tool(glyph)) { Tag = glyph };
        m.DropDownItems.AddRange(items);
        return m;
    }

    ToolStripButton Btn(string tip, string glyph, Action a)
    {
        var b = new ToolStripButton(null, Icons.Tool(glyph), (_, _) => a()) { ToolTipText = tip, Tag = glyph, Margin = new Padding(1, 1, 1, 1) };
        _tools.Items.Add(b);
        return b;
    }

    void BuildToolbar()
    {
        Btn("Новая сессия (Ctrl+N)", Icons.Add, () => NewSession(_tree.SelectedFolder()));
        Btn("Новая папка", Icons.NewFolder, () => _tree.NewFolder(_tree.SelectedFolder()));
        Btn("Управление сессиями (F9)", Icons.People, () => SetTreeVisible(!Store.Settings.TreeVisible));
        _tools.Items.Add(new ToolStripSeparator());
        Btn("Переподключить (Ctrl+Shift+R)", Icons.Refresh, () => _ws.ActiveView?.Reconnect());
        Btn("Отключить", Icons.Stop, () => _ws.ActiveView?.Disconnect());
        Btn("Свойства сессии", Icons.Settings, () => { if (_ws.ActiveView != null) EditSession(_ws.ActiveView.Info); else if (_tree.SelectedSession != null) EditSession(_tree.SelectedSession); });
        _tools.Items.Add(new ToolStripSeparator());
        Btn("Копировать (Ctrl+Shift+C)", Icons.Copy, () => _ws.ActiveView?.Copy());
        Btn("Вставить (Ctrl+Shift+V)", Icons.Paste, () => _ws.ActiveView?.Paste());
        Btn("Найти (Ctrl+Shift+F)", Icons.Search, () => _ws.ActiveView?.Find());
        _tools.Items.Add(new ToolStripSeparator());
        Btn("Локальный терминал (Ctrl+T)", Icons.Terminal, () => OpenLocal("powershell.exe"));
        Btn("Открыть SFTP для текущей SSH-сессии (Ctrl+Shift+S)", Icons.FolderOpen, () => { if (_ws.ActiveView != null) OpenSftpFor(_ws.ActiveView); });
        Btn("Записывать лог сессии", Icons.Record, () => { if (_ws.ActiveView != null) ToggleLogFor(_ws.ActiveView); });
        _tools.Items.Add(new ToolStripSeparator());
        foreach (var (lay, tip, c, r) in new[] { (PaneLayout.Single, "Одна панель", 1, 1), (PaneLayout.Cols2, "2 × 1", 2, 1), (PaneLayout.Rows2, "1 × 2", 1, 2), (PaneLayout.Grid4, "2 × 2", 2, 2) })
        {
            var b = new ToolStripButton(null, Icons.Layout(c, r), (_, _) => SetLayout(lay)) { ToolTipText = "Плитка: " + tip, Tag = $"layout{c}x{r}" };
            _tools.Items.Add(b);
            _layoutItems[lay] = (b, _layoutItems.TryGetValue(lay, out var x) ? x.mi : null);
        }
        _tools.Items.Add(new ToolStripSeparator());
        _broadcastBtn = Btn("Ввод во все терминалы (Ctrl+Shift+B)", Icons.Broadcast, ToggleBroadcast);
        Btn("Панель отправки команд", Icons.Send, () => _composeMenu.PerformClick());
        Btn("Полный экран (F11)", Icons.FullScreen, ToggleFullScreen);
    }

    void BuildAddressBar()
    {
        var icon = new ToolStripLabel { Image = Icons.Tool(Icons.Globe), Tag = Icons.Globe, Margin = new Padding(2, 0, 4, 0) };
        _addrBox.ToolTipText = "Адрес: host, user@host, ssh://, rdp://, vnc://, sftp://, ftp://, telnet://, serial://COM3:115200, cmd, powershell или имя сессии";
        _addrBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; var t = _addrBox.Text; QuickConnect(t); }
            if (e.KeyCode == Keys.Escape) { _addrBox.Text = ""; _ws.ActiveView?.FocusSession(); e.SuppressKeyPress = true; }
        };
        _addrBox.ComboBox.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        _addrBox.ComboBox.AutoCompleteSource = AutoCompleteSource.CustomSource;
        _addrBox.DropDown += (_, _) => FillHistory();
        _addrBox.SelectedIndexChanged += (_, _) => { if (_addrBox.ComboBox.DroppedDown == false && _addrBox.SelectedItem is string s && s.Length > 0) BeginInvoke(() => QuickConnect(s)); };
        var go = new ToolStripButton("Подключить", Icons.Tool(Icons.Play), (_, _) => QuickConnect(_addrBox.Text)) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, Alignment = ToolStripItemAlignment.Right, Tag = Icons.Play };
        var proto = new ToolStripDropDownButton(null, Icons.Tool(Icons.Link)) { ToolTipText = "Протокол", Alignment = ToolStripItemAlignment.Right, Tag = Icons.Link };
        foreach (var p in new[] { "ssh", "rdp", "vnc", "sftp", "ftp", "telnet" })
            proto.DropDownItems.Add(p.ToUpperInvariant(), Icons.ForProtocol(ProtocolInfo.TryParse(p, out var pp) ? pp : Protocol.SSH), (_, _) =>
            {
                var t = Regex.Replace(_addrBox.Text.Trim(), @"^[a-z]+://", "", RegexOptions.IgnoreCase);
                _addrBox.Text = p + "://" + t; _addrBox.Focus(); _addrBox.SelectionStart = _addrBox.Text.Length;
            });
        _address.Items.Add(icon);
        _address.Items.Add(_addrBox);
        _address.Items.Add(go);
        _address.Items.Add(proto);
        _address.Resize += (_, _) => FitAddress();
        _address.HandleCreated += (_, _) => { SetCue(_addrBox.ComboBox, "Хост, IP адрес, user@host, rdp://host или название сессии"); FitAddress(); };
        RefreshAutocomplete();
    }

    void FitAddress()
    {
        int used = 0;
        foreach (ToolStripItem it in _address.Items) if (it != _addrBox) used += it.Width + it.Margin.Horizontal;
        _addrBox.Width = Math.Max(200, _address.ClientSize.Width - used - 20);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    static void SetCue(ComboBox cb, string text) { try { SendMessage(cb.Handle, 0x1703, IntPtr.Zero, text); } catch { } }

    void RefreshAutocomplete()
    {
        var src = new AutoCompleteStringCollection();
        src.AddRange(Store.Settings.History.ToArray());
        src.AddRange(Store.Root.AllSessions().Select(s => s.Name).Distinct().ToArray());
        _addrBox.ComboBox.AutoCompleteCustomSource = src;
    }

    void FillHistory()
    {
        _addrBox.Items.Clear();
        foreach (var h in Store.Settings.History) _addrBox.Items.Add(h);
    }

    void BuildCompose()
    {
        _compose.Visible = false;
        _compose.Items.Add(new ToolStripLabel("Отправить:") { Image = Icons.Tool(Icons.Send) });
        _composeText.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SendCompose(); } };
        _compose.Items.Add(_composeText);
        _composeTarget.Items.AddRange(new object[] { "В текущую сессию", "Во все в панели", "Во все терминалы" });
        _composeTarget.SelectedIndex = 0;
        _compose.Items.Add(_composeTarget);
        _compose.Items.Add(new ToolStripButton("Отправить", null, (_, _) => SendCompose()));
        _compose.Resize += (_, _) =>
        {
            int used = 0;
            foreach (ToolStripItem it in _compose.Items) if (it != _composeText) used += it.Width + it.Margin.Horizontal;
            _composeText.Width = Math.Max(150, _compose.ClientSize.Width - used - 16);
        };
    }

    void SendCompose()
    {
        var text = _composeText.Text;
        IEnumerable<SessionView> targets = _composeTarget.SelectedIndex switch
        {
            1 => _ws.ActivePane.Tabs,
            2 => _ws.AllViews,
            _ => _ws.ActiveView == null ? Array.Empty<SessionView>() : new[] { _ws.ActiveView }
        };
        foreach (var v in targets.Where(v => v.IsTerminal)) v.SendText(text + "\r");
        _composeText.Clear();
    }

    void BuildStatus()
    {
        _status.Font = new Font("Segoe UI", 8.5f);
        ToolStripStatusLabel L(string key, bool spring = false, bool sep = true)
        {
            var l = new ToolStripStatusLabel { Spring = spring, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 2, 6, 0) };
            if (sep) { l.BorderSides = ToolStripStatusLabelBorderSides.Right; l.BorderStyle = Border3DStyle.Etched; }
            _status.Items.Add(l);
            _sl[key] = l;
            return l;
        }
        L("state"); L("host"); L("ip"); L("os"); L("cpu"); L("load"); L("mem"); L("disk"); L("up"); L("extra", true, false);
        L("proto"); L("size"); L("enc"); L("count"); L("caps", false, false); L("num", false, false);
        _sl["extra"].TextAlign = ContentAlignment.MiddleLeft;
        UpdateStatus();
    }

    // ================================================================== layout / view state

    void ArrangeSplit()
    {
        var st = Store.Settings;
        _main.Panel1.Controls.Clear(); _main.Panel2.Controls.Clear();
        if (st.TreeOnRight)
        {
            _main.Panel1.Controls.Add(_ws); _main.Panel2.Controls.Add(_tree);
            _main.FixedPanel = FixedPanel.Panel2;
            _main.Panel1Collapsed = false;
            _main.Panel2Collapsed = !st.TreeVisible;
            if (_main.Width > st.TreeWidth + 100) try { _main.SplitterDistance = _main.Width - st.TreeWidth - _main.SplitterWidth; } catch { }
        }
        else
        {
            _main.Panel1.Controls.Add(_tree); _main.Panel2.Controls.Add(_ws);
            _main.FixedPanel = FixedPanel.Panel1;
            _main.Panel2Collapsed = false;
            _main.Panel1Collapsed = !st.TreeVisible;
            if (_main.Width > st.TreeWidth + 100) try { _main.SplitterDistance = st.TreeWidth; } catch { }
        }
        _main.SplitterMoved -= OnMainSplitMoved;
        _main.SplitterMoved += OnMainSplitMoved;
    }

    void OnMainSplitMoved(object sender, SplitterEventArgs e)
    {
        var w = Store.Settings.TreeOnRight ? _main.Width - _main.SplitterDistance - _main.SplitterWidth : _main.SplitterDistance;
        if (w > 80) Store.Settings.TreeWidth = w;
    }

    void SetTreeVisible(bool v)
    {
        Store.Settings.TreeVisible = v;
        ArrangeSplit();
        SyncViewMenu();
        Store.SaveSettings();
        if (v) _tree.Tree.Focus();
    }

    void SyncViewMenu()
    {
        var s = Store.Settings;
        _treeMenu.Checked = s.TreeVisible; _treeRightMenu.Checked = s.TreeOnRight;
        _toolbarMenu.Checked = _tools.Visible; _addressMenu.Checked = _address.Visible; _statusMenu.Checked = _status.Visible; _composeMenu.Checked = _compose.Visible;
        _lightMenu.Checked = !Theme.Dark; _darkMenu.Checked = Theme.Dark;
        foreach (var (lay, (btn, mi)) in _layoutItems)
        {
            if (btn != null) btn.Checked = _ws.CurrentLayout == lay;
            if (mi != null) mi.Checked = _ws.CurrentLayout == lay;
        }
        _broadcastBtn.Checked = _broadcast; _broadcastMenu.Checked = _broadcast;
    }

    void SetLayout(PaneLayout l)
    {
        _ws.SetLayout(l);
        Store.Settings.Layout = l.ToString();
        Store.SaveSettings();
        SyncViewMenu();
    }

    void DistributeTabs()
    {
        var all = _ws.AllViews.ToList();
        if (all.Count < 2) return;
        if (_ws.PaneCount == 1) SetLayout(all.Count >= 4 ? PaneLayout.Grid4 : all.Count == 3 ? PaneLayout.Cols3 : PaneLayout.Cols2);
        for (int i = 0; i < all.Count; i++) _ws.MoveTab(all[i], _ws.Pane(i % _ws.PaneCount), -1, false);
        foreach (var p in _ws.Panes) if (p.Active != null) p.Select(p.Active);
    }

    void NextPane()
    {
        var panes = _ws.Panes.ToList();
        var i = panes.IndexOf(_ws.ActivePane);
        var p = panes[(i + 1) % panes.Count];
        _ws.Activate(p);
        p.Active?.FocusSession();
    }

    void SetTheme(string name)
    {
        Store.Settings.Theme = name;
        Store.SaveSettings();
        Theme.Set(name);
    }

    void ApplyTheme()
    {
        SuspendLayout();
        Theme.Apply(this);
        _menu.Renderer = new FlatRenderer();
        foreach (ToolStripItem it in _menu.Items) Theme.ApplyItem(it);
        void Reicon(ToolStripItemCollection items)
        {
            foreach (ToolStripItem it in items)
            {
                if (it.Tag is string g && it.Image != null)
                    it.Image = g.StartsWith("layout") ? Icons.Layout(g[6] - '0', g[8] - '0') : Icons.Tool(g);
                if (it is ToolStripDropDownItem dd) Reicon(dd.DropDownItems);
            }
        }
        Reicon(_tools.Items); Reicon(_menu.Items); Reicon(_address.Items); Reicon(_compose.Items);
        _main.BackColor = Theme.Border;
        _status.BackColor = Theme.Window;
        _tree.ApplyTheme();
        _ws.ApplyTheme();
        ResumeLayout(true);
        if (_lightMenu != null) SyncViewMenu();
    }

    void ToggleFullScreen()
    {
        if (!_fullScreen)
        {
            _preFsState = WindowState; _preFsBounds = Bounds;
            _menu.Visible = _tools.Visible = _address.Visible = _status.Visible = _compose.Visible = false;
            _main.Panel1Collapsed = Store.Settings.TreeOnRight ? false : true;
            if (Store.Settings.TreeOnRight) _main.Panel2Collapsed = true;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
            _fullScreen = true;
        }
        else
        {
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _preFsBounds;
            WindowState = _preFsState;
            var s = Store.Settings;
            _menu.Visible = true; _tools.Visible = s.ToolbarVisible; _address.Visible = s.AddressBarVisible; _status.Visible = s.StatusBarVisible; _compose.Visible = s.ComposeBarVisible;
            ArrangeSplit();
            _fullScreen = false;
        }
        _ws.ActiveView?.FocusSession();
    }

    void ToggleBroadcast()
    {
        _broadcast = !_broadcast;
        SyncViewMenu();
        UpdateStatus();
    }

    void FocusAddress()
    {
        if (!_address.Visible) { _address.Visible = true; Store.Settings.AddressBarVisible = true; SyncViewMenu(); }
        _addrBox.Focus(); _addrBox.SelectAll();
    }

    // ================================================================== status bar

    void UpdateKeys()
    {
        _sl["caps"].Text = "CAP"; _sl["caps"].ForeColor = IsKeyLocked(Keys.CapsLock) ? Theme.Text : Theme.TextDim;
        _sl["num"].Text = "NUM"; _sl["num"].ForeColor = IsKeyLocked(Keys.NumLock) ? Theme.Text : Theme.TextDim;
    }

    void UpdateStatus()
    {
        var v = _ws.ActiveView;
        void Set(string k, string text, string tip = null)
        {
            var l = _sl[k];
            l.Text = text ?? "";
            l.Visible = !string.IsNullOrEmpty(text);
            l.ToolTipText = tip ?? text;
        }
        if (v == null)
        {
            foreach (var k in new[] { "state", "host", "ip", "os", "cpu", "load", "mem", "disk", "up", "proto", "size", "enc" }) Set(k, null);
            Set("extra", _broadcast ? "Режим ввода во все терминалы" : "Готово");
        }
        else
        {
            var st = v.Status;
            var stateText = v.State switch { ConnState.Connected => "Подключено", ConnState.Connecting => "Подключение…", ConnState.Disconnected => "Отключено", _ => "Не подключено" };
            Set("state", stateText);
            _sl["state"].Image = Icons.Dot(v.State switch { ConnState.Connected => Color.FromArgb(46, 170, 70), ConnState.Connecting => Color.Orange, ConnState.Disconnected => Color.IndianRed, _ => Color.Gray });
            Set("host", st.Host);
            Set("ip", st.Ip);
            Set("os", st.Os);
            Set("cpu", st.Cpu);
            Set("load", st.Load);
            Set("mem", st.Mem);
            Set("disk", st.Disk);
            Set("up", st.Uptime);
            var extra = (_broadcast ? "[Ввод во все] " : "") + (v.IsLogging ? "[Лог] " : "") + st.Extra;
            Set("extra", extra.Length > 0 ? extra : " ");
            Set("proto", st.Protocol);
            Set("size", st.Size);
            Set("enc", st.Encoding);
        }
        Set("count", $"{_ws.AllViews.Count()} сесс.", string.Join("\n", _ws.AllViews.Select(x => $"{x.Title} — {x.State}")));
        UpdateKeys();
    }

    void UpdateTitle()
    {
        var v = _ws.ActiveView;
        var t = v == null ? "RemoteHub" : $"{v.Title} — {v.Info.Url()} — RemoteHub";
        Text = t.Length > 160 ? t[..157] + "…" : t;
    }

    // ================================================================== opening sessions

    SessionView CreateView(SessionInfo s) => s.Protocol switch
    {
        Protocol.RDP => new RdpView(s),
        Protocol.VNC => new VncView(s),
        Protocol.SFTP or Protocol.FTP => new FileBrowserView(s),
        _ => new TerminalView(s)
    };

    public SessionView OpenSession(SessionInfo s, TabPane pane = null)
    {
        var v = CreateView(s);
        v.StatusChanged += (_, _) => { if (v == _ws.ActiveView) UpdateStatus(); };
        v.StateChanged += (_, _) => { if (v.State == ConnState.Connected && !s.IsTransient) { Store.SaveSessions(); } };
        v.Shortcut += (_, k) => HandleShortcut(k);
        if (v is TerminalView tv) tv.UserInput += OnTerminalInput;
        if (v is IThemed) Theme.Apply(v);
        _ws.Add(v, pane);
        v.Connect();
        v.FocusSession();
        return v;
    }

    void OnTerminalInput(TerminalView src, string data)
    {
        if (!_broadcast) return;
        foreach (var v in _ws.AllViews.OfType<TerminalView>())
            if (v != src && v.State == ConnState.Connected) v.InjectInput(data);
    }

    void OpenLocal(string cmd, TabPane pane = null)
    {
        var s = new SessionInfo { Protocol = Protocol.Local, LocalShell = cmd, Name = "", IsTransient = true, Port = 0 };
        var exe = cmd.Split(' ')[0];
        s.Name = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() switch
        {
            "powershell" => "PowerShell", "pwsh" => "PowerShell 7", "cmd" => "CMD", "wsl" => "WSL", var x => x
        };
        OpenSession(s, pane);
    }

    void OpenSftp(SessionInfo s, TabPane pane)
    {
        var c = s.Clone();
        c.Protocol = Protocol.SFTP;
        c.Name = s.Name + " (SFTP)";
        c.IsTransient = true;
        if (c.Port == 0) c.Port = 22;
        OpenSession(c, pane);
    }

    public void OpenSftpFor(SessionView v)
    {
        if (!v.CanOpenSftp) { MessageBox.Show(this, "SFTP доступен для SSH-сессий.", "SFTP"); return; }
        OpenSftp(v.Info, _ws.FindPane(v));
    }

    void DuplicateTab(SessionView v)
    {
        if (v == null) return;
        OpenSession(v.Info, _ws.FindPane(v));
    }

    public void ToggleLogFor(SessionView v)
    {
        if (!v.IsTerminal) { MessageBox.Show(this, "Лог доступен для терминальных сессий.", "Лог"); return; }
        if (v.IsLogging) { v.ToggleLog(null); UpdateStatus(); return; }
        var dir = string.IsNullOrEmpty(Store.Settings.LogFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RemoteHub Logs")
            : Store.Settings.LogFolder;
        Directory.CreateDirectory(dir);
        var name = string.Concat(v.Title.Split(Path.GetInvalidFileNameChars()));
        using var d = new SaveFileDialog { InitialDirectory = dir, FileName = $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.log", Filter = "Лог|*.log;*.txt|Все файлы|*.*" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        Store.Settings.LogFolder = Path.GetDirectoryName(d.FileName);
        Store.SaveSettings();
        v.ToggleLog(d.FileName);
        UpdateStatus();
    }

    void CloseTab(SessionView v)
    {
        if (v == null) return;
        if (v.State == ConnState.Connected && v.Info.Protocol is Protocol.RDP or Protocol.VNC && Store.Settings.ConfirmCloseConnected &&
            MessageBox.Show(this, $"Закрыть активное подключение «{v.Title}»?", "Закрыть", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _ws.Close(v);
        _ws.ActiveView?.FocusSession();
    }

    /// <summary>Parses the quick-connect text and opens a session.</summary>
    public void QuickConnect(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return;
        var saved = Store.Root.AllSessions().FirstOrDefault(s => string.Equals(s.Name, text, StringComparison.OrdinalIgnoreCase));
        if (saved != null) { OpenSession(saved); _addrBox.Text = ""; return; }

        var lower = text.ToLowerInvariant();
        if (lower is "cmd" or "cmd.exe" or "powershell" or "powershell.exe" or "pwsh" or "wsl" or "local")
        {
            OpenLocal(lower == "local" ? "powershell.exe" : lower.EndsWith(".exe") ? lower : lower + ".exe");
            _addrBox.Text = "";
            return;
        }
        if (File.Exists(text) && text.EndsWith(".rdp", StringComparison.OrdinalIgnoreCase))
        {
            var r = Importers.FromRdpFile(text); r.IsTransient = true; OpenSession(r); return;
        }

        var m0 = Regex.Match(text, @"^(ssh|rdp|vnc|sftp|ftp|ftps|telnet|serial)\s+(.+)$", RegexOptions.IgnoreCase);
        if (m0.Success) text = m0.Groups[1].Value + "://" + m0.Groups[2].Value.Trim();
        var m = Regex.Match(text, @"^(?:(?<p>[a-z]+)://)?(?:(?<u>[^@\s]+)@)?(?<h>\[[^\]]+\]|[^:/\s]+)(?::(?<port>\d+))?(?<path>/\S*)?$", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            MessageBox.Show(this, "Не удалось разобрать адрес. Примеры:\n  192.168.1.10\n  root@server\n  ssh://admin@host:2222\n  rdp://DOMAIN\\user@10.0.0.5\n  vnc://host:5901\n  sftp://user@host/var/log\n  serial://COM3:115200", "Быстрое подключение");
            return;
        }
        var proto = Protocol.SSH;
        if (m.Groups["p"].Success && !ProtocolInfo.TryParse(m.Groups["p"].Value, out proto))
        {
            MessageBox.Show(this, "Неизвестный протокол: " + m.Groups["p"].Value, "Быстрое подключение"); return;
        }
        var host = m.Groups["h"].Value.Trim('[', ']');
        var s2 = new SessionInfo { Protocol = proto, Host = host, IsTransient = true, Name = host };
        s2.Port = m.Groups["port"].Success ? int.Parse(m.Groups["port"].Value) : ProtocolInfo.DefaultPort(proto);
        if (proto == Protocol.Serial)
        {
            s2.SerialPort = host.ToUpperInvariant(); s2.Name = s2.SerialPort; s2.Host = "";
            s2.BaudRate = m.Groups["port"].Success ? int.Parse(m.Groups["port"].Value) : 9600;
        }
        if (m.Groups["u"].Success)
        {
            var u = m.Groups["u"].Value;
            var bs = u.IndexOf('\\');
            if (bs > 0) { s2.Domain = u[..bs]; u = u[(bs + 1)..]; }
            var colon = u.IndexOf(':');
            if (colon > 0) { s2.RuntimePassword = u[(colon + 1)..]; u = u[..colon]; }
            s2.Username = u;
        }
        if (m.Groups["path"].Success && proto is Protocol.SFTP or Protocol.FTP) s2.RemoteStartPath = m.Groups["path"].Value;
        if (lower.StartsWith("ftps://")) s2.FtpEncryption = "explicit";
        // Reuse settings of a saved session with the same host & protocol (keys, passwords, etc.)
        var like = Store.Root.AllSessions().FirstOrDefault(x => x.Protocol == proto && string.Equals(x.Host, host, StringComparison.OrdinalIgnoreCase) &&
            (!m.Groups["u"].Success || string.Equals(x.Username, s2.Username, StringComparison.OrdinalIgnoreCase)));
        if (like != null && !m.Groups["port"].Success) { OpenSession(like); _addrBox.Text = ""; Store.AddHistory(text); return; }

        s2.Name = (string.IsNullOrEmpty(s2.Username) ? "" : s2.Username + "@") + (proto == Protocol.Serial ? s2.SerialPort : host);
        Store.AddHistory(Regex.Replace(text, @"(?<=//[^:@/]+):[^@/]+@", "@"));
        RefreshAutocomplete();
        _addrBox.Text = "";
        OpenSession(s2);
    }

    // ================================================================== sessions management

    public void SaveSessionChanges(SessionInfo s)
    {
        if (s.IsTransient) return;
        Store.SaveSessions();
        _tree.Reload(s);
    }

    void NewSession(FolderNode folder)
    {
        var s = new SessionInfo { Name = "" };
        using var d = new SessionDialog(s, true);
        if (d.ShowDialog(this) != DialogResult.OK) return;
        (folder ?? Store.Root).Sessions.Add(s);
        Store.SaveSessions();
        _tree.Reload(s);
        RefreshAutocomplete();
        if (d.ConnectAfter) OpenSession(s);
    }

    void EditSession(SessionInfo s)
    {
        using var d = new SessionDialog(s, false);
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (!s.IsTransient) Store.SaveSessions();
        _tree.Reload(s);
        foreach (var v in _ws.AllViews.Where(v => v.Info == s)) v.Title = s.Name;
        RefreshAutocomplete();
        if (d.ConnectAfter) OpenSession(s);
    }

    void SaveTransient(SessionView v)
    {
        var s = v.Info;
        var name = Dialogs.Input("Сохранить сессию", "Имя сессии:", false, s.Name);
        if (name == null) return;
        s.Name = name;
        s.IsTransient = false;
        if (!string.IsNullOrEmpty(s.RuntimePassword) && MessageBox.Show(this, "Сохранить и пароль?", "Сохранить сессию", MessageBoxButtons.YesNo) == DialogResult.Yes)
            s.Password = s.RuntimePassword;
        _tree.SelectedFolder().Sessions.Add(s);
        Store.SaveSessions();
        _tree.Reload(s);
        v.Title = s.Name;
        RefreshAutocomplete();
    }

    // ================================================================== menus

    void ShowTabMenu(TabPane pane, SessionView v, Point at)
    {
        var m = new ContextMenuStrip();
        m.Items.Add(v.State == ConnState.Connected ? "Переподключить" : "Подключить", Icons.Tool(Icons.Refresh), (_, _) => v.Reconnect());
        m.Items.Add("Отключить", Icons.Tool(Icons.Stop), (_, _) => v.Disconnect()).Enabled = v.State is ConnState.Connected or ConnState.Connecting;
        m.Items.Add("Дублировать вкладку", Icons.Tool(Icons.Copy), (_, _) => DuplicateTab(v));
        if (v.CanOpenSftp) m.Items.Add("Открыть SFTP", Icons.ForProtocol(Protocol.SFTP), (_, _) => OpenSftpFor(v));
        if (v.IsTerminal) m.Items.Add(v.IsLogging ? "Остановить лог" : "Записывать лог…", Icons.Tool(Icons.Record), (_, _) => ToggleLogFor(v));
        if (v is RdpView rv) m.Items.Add("Полный экран RDP", Icons.Tool(Icons.FullScreen), (_, _) => rv.ToggleFullScreen());
        if (v is VncView vv)
        {
            m.Items.Add("Ctrl+Alt+Del", Icons.Tool(Icons.Keyboard), (_, _) => vv.SendCtrlAltDel());
            m.Items.Add("Отправить буфер обмена", Icons.Tool(Icons.Paste), (_, _) => vv.Paste());
            m.Items.Add(new ToolStripMenuItem("Масштабировать", null, (_, _) => vv.ScaleToFit = !vv.ScaleToFit) { Checked = vv.ScaleToFit });
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Свойства сессии…", Icons.Tool(Icons.Settings), (_, _) => EditSession(v.Info));
        if (v.Info.IsTransient && v.Info.Protocol != Protocol.Local) m.Items.Add("Сохранить как сессию…", Icons.Tool(Icons.Save), (_, _) => SaveTransient(v));
        m.Items.Add("Переименовать вкладку…", Icons.Tool(Icons.Rename), (_, _) => { var n = Dialogs.Input("Вкладка", "Заголовок:", false, v.Title); if (!string.IsNullOrWhiteSpace(n)) v.Title = n; });
        if (_ws.PaneCount > 1)
        {
            var mv = new ToolStripMenuItem("Переместить в панель");
            foreach (var p in _ws.Panes)
            {
                var target = p;
                mv.DropDownItems.Add(new ToolStripMenuItem($"Панель {p.Index + 1}", null, (_, _) => _ws.MoveTab(v, target)) { Enabled = target != pane });
            }
            m.Items.Add(mv);
        }
        else
        {
            m.Items.Add("Открыть рядом (2 × 1)", Icons.Layout(2, 1), (_, _) => { SetLayout(PaneLayout.Cols2); _ws.MoveTab(v, _ws.Pane(1)); });
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Закрыть", Icons.Tool(Icons.Close), (_, _) => CloseTab(v));
        m.Items.Add("Закрыть другие в панели", null, (_, _) => { foreach (var x in pane.Tabs.Where(x => x != v).ToList()) _ws.Close(x); });
        m.Items.Add("Закрыть все в панели", null, (_, _) => { foreach (var x in pane.Tabs.ToList()) _ws.Close(x); });
        Theme.ApplyMenu(m);
        m.Show(at);
    }

    void ShowNewTabMenu(TabPane pane, Point at)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("PowerShell", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("powershell.exe", pane));
        m.Items.Add("CMD", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("cmd.exe", pane));
        if (ExistsOnPath("pwsh.exe")) m.Items.Add("PowerShell 7", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("pwsh.exe", pane));
        if (File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"))) m.Items.Add("WSL", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("wsl.exe", pane));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Новая сессия…", Icons.Tool(Icons.Add), (_, _) => NewSession(_tree.SelectedFolder()));
        var recent = Store.Root.AllSessions().Where(s => s.LastConnected != null).OrderByDescending(s => s.LastConnected).Take(10).ToList();
        if (recent.Count > 0)
        {
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripLabel("Недавние") { ForeColor = Theme.TextDim });
            foreach (var s in recent) m.Items.Add(s.Name, Icons.ForProtocol(s.Protocol), (_, _) => OpenSession(s, pane));
        }
        Theme.ApplyMenu(m);
        m.Show(at);
    }

    static bool ExistsOnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Any(p => { try { return File.Exists(Path.Combine(p.Trim(), exe)); } catch { return false; } });

    // ================================================================== shortcuts

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        string k = keyData switch
        {
            Keys.Control | Keys.Tab => "Ctrl+Tab",
            Keys.Control | Keys.Shift | Keys.Tab => "Ctrl+Shift+Tab",
            Keys.Control | Keys.PageDown => "Ctrl+PageDown",
            Keys.Control | Keys.PageUp => "Ctrl+PageUp",
            Keys.Control | Keys.F4 => "Ctrl+F4",
            Keys.F11 => "F11",
            _ when (keyData & Keys.Modifiers) == (Keys.Control | Keys.Shift) && (keyData & Keys.KeyCode) is >= Keys.A and <= Keys.Z
                => "Ctrl+Shift+" + (char)('A' + ((keyData & Keys.KeyCode) - Keys.A)),
            _ when (keyData & Keys.Modifiers) == Keys.Alt && (keyData & Keys.KeyCode) is >= Keys.D1 and <= Keys.D9
                => "Alt+" + (char)('1' + ((keyData & Keys.KeyCode) - Keys.D1)),
            _ => null
        };
        if (k != null && !(k is "Ctrl+Shift+C" or "Ctrl+Shift+V" or "Ctrl+Shift+F") && HandleShortcut(k)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    public bool HandleShortcut(string k)
    {
        var v = _ws.ActiveView;
        switch (k)
        {
            case "Ctrl+Tab": case "Ctrl+PageDown": _ws.SelectRelative(1); return true;
            case "Ctrl+Shift+Tab": case "Ctrl+PageUp": _ws.SelectRelative(-1); return true;
            case "Ctrl+F4": case "Ctrl+Shift+W": CloseTab(v); return true;
            case "F11": case "Alt+Enter": ToggleFullScreen(); return true;
            case "Ctrl+Shift+T": OpenLocal("powershell.exe"); return true;
            case "Ctrl+Shift+N": NewSession(_tree.SelectedFolder()); return true;
            case "Ctrl+Shift+R": v?.Reconnect(); return true;
            case "Ctrl+Shift+D": DuplicateTab(v); return true;
            case "Ctrl+Shift+S": if (v != null) OpenSftpFor(v); return true;
            case "Ctrl+Shift+B": ToggleBroadcast(); return true;
            case "Ctrl+Shift+L": FocusAddress(); return true;
            case "Ctrl+Shift+P": NextPane(); return true;
            case "Ctrl+Shift+M": SetTreeVisible(!Store.Settings.TreeVisible); return true;
            case "Ctrl+Shift+C": v?.Copy(); return true;
            case "Ctrl+Shift+V": v?.Paste(); return true;
            case "Ctrl+Shift+F": v?.Find(); return true;
            case "Ctrl+0": return true;
        }
        if (k.StartsWith("Alt+") && k.Length == 5 && char.IsDigit(k[4])) { _ws.SelectIndex(k[4] - '1'); return true; }
        return false;
    }

    // ================================================================== import / export / options

    void ImportXshell()
    {
        using var d = new FolderBrowserDialog { Description = "Папка Sessions из Xshell (Документы\\NetSarang Computer\\8\\Xshell\\Sessions)", SelectedPath = Importers.DefaultXshellDir(), UseDescriptionForTitle = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var f = Importers.FromXshell(d.SelectedPath);
        AddImported(f);
    }

    void ImportPutty() => AddImported(Importers.FromPutty());

    void ImportRdp()
    {
        using var d = new OpenFileDialog { Filter = "RDP|*.rdp", Multiselect = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var f = new FolderNode { Name = "RDP-файлы" };
        foreach (var file in d.FileNames) try { f.Sessions.Add(Importers.FromRdpFile(file)); } catch { }
        AddImported(f);
    }

    void ImportJson()
    {
        using var d = new OpenFileDialog { Filter = "JSON|*.json" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try { AddImported(Importers.ImportJson(d.FileName)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Импорт"); }
    }

    void AddImported(FolderNode f)
    {
        int n = f.AllSessions().Count();
        if (n == 0) { MessageBox.Show(this, "Сессии не найдены.", "Импорт"); return; }
        Store.Root.Folders.Add(f);
        Store.SaveSessions();
        _tree.Reload(f);
        RefreshAutocomplete();
        MessageBox.Show(this, $"Импортировано сессий: {n}\nПапка: {f.Name}", "Импорт");
    }

    void ExportJson(bool withPasswords)
    {
        using var d = new SaveFileDialog { Filter = "JSON|*.json", FileName = $"remotehub-sessions-{DateTime.Now:yyyyMMdd}.json" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        Importers.ExportJson(d.FileName, Store.Root, withPasswords);
    }

    void ClearKnownHosts()
    {
        var n = Store.Settings.KnownHosts.Count;
        if (MessageBox.Show(this, $"Удалить {n} сохранённых ключей серверов? При следующем подключении ключ будет запрошен заново.", "Ключи хостов", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        Store.Settings.KnownHosts.Clear();
        Store.SaveSettings();
    }

    void ShowOptions()
    {
        var s = Store.Settings;
        using var f = new Form
        {
            Text = "Параметры", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(440, 300), Font = Font, AutoScaleMode = AutoScaleMode.Dpi
        };
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(14) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        T Add<T>(string label, T c) where T : Control { t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 0, 7) }); c.Anchor = AnchorStyles.Left | AnchorStyles.Right; t.Controls.Add(c); return c; }
        var theme = Add("Тема:", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        theme.Items.AddRange(new object[] { "Light", "Dark" }); theme.SelectedItem = Theme.Dark ? "Dark" : "Light";
        var font = Add("Шрифт терминала:", new ComboBox { Text = s.FontFamily });
        font.Items.AddRange(new object[] { "Consolas", "Cascadia Mono", "Cascadia Code", "Courier New", "Lucida Console", "JetBrains Mono" });
        font.Text = s.FontFamily;
        var size = Add("Размер шрифта:", new NumericUpDown { Minimum = 6, Maximum = 48, Value = Math.Clamp(s.FontSize, 6, 48) });
        var scheme = Add("Цветовая схема:", new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        scheme.Items.AddRange(new object[] { "Xshell", "Dark", "Light", "Solarized", "Monokai", "Green" }); scheme.SelectedItem = s.ColorScheme;
        if (scheme.SelectedIndex < 0) scheme.SelectedIndex = 0;
        var right = new CheckBox { Text = "Список сессий справа", Checked = s.TreeOnRight, AutoSize = true };
        t.Controls.Add(right); t.SetColumnSpan(right, 2);
        var confirm = new CheckBox { Text = "Спрашивать при закрытии активных подключений", Checked = s.ConfirmCloseConnected, AutoSize = true };
        t.Controls.Add(confirm); t.SetColumnSpan(confirm, 2);
        var note = new Label { Text = "Шрифт и схема применяются к новым вкладкам.", AutoSize = true, ForeColor = Theme.TextDim };
        t.Controls.Add(note); t.SetColumnSpan(note, 2);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(90, 28), Location = new Point(240, 262) };
        var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, Size = new Size(90, 28), Location = new Point(338, 262) };
        f.Controls.Add(t); f.Controls.Add(ok); f.Controls.Add(cancel);
        f.AcceptButton = ok; f.CancelButton = cancel;
        Theme.Apply(f);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        s.FontFamily = font.Text; s.FontSize = (int)size.Value; s.ColorScheme = scheme.Text; s.ConfirmCloseConnected = confirm.Checked;
        if (s.TreeOnRight != right.Checked) { s.TreeOnRight = right.Checked; ArrangeSplit(); }
        Store.SaveSettings();
        if ((theme.Text == "Dark") != Theme.Dark) SetTheme(theme.Text);
        SyncViewMenu();
    }

    void ShowShortcuts() => MessageBox.Show(this,
        "Ctrl+N — новая сессия\nCtrl+T / Ctrl+Shift+T — локальный терминал\nCtrl+Shift+L — адресная строка\n" +
        "Ctrl+Tab / Ctrl+Shift+Tab, Ctrl+PgUp/PgDn — переключение вкладок\nAlt+1…9 — вкладка по номеру\nCtrl+Shift+P — следующая панель\n" +
        "Ctrl+Shift+W, Ctrl+F4, средняя кнопка мыши — закрыть вкладку\nCtrl+Shift+R — переподключить\nCtrl+Shift+D — дублировать вкладку\n" +
        "Ctrl+Shift+S — SFTP для SSH-сессии\nCtrl+Shift+B — ввод во все терминалы\nCtrl+Shift+M, F9 — список сессий\nF11 — полный экран\n\n" +
        "В терминале:\nCtrl+Shift+C / Ctrl+Insert — копировать\nCtrl+Shift+V / Shift+Insert — вставить\nCtrl+Shift+F — поиск\nCtrl+= / Ctrl+- — размер шрифта\nCtrl+клик — открыть ссылку\n" +
        "Enter в отключённой сессии — переподключить\n\nВкладки можно перетаскивать между панелями, а сессии — из списка на вкладки.\n\n" +
        "Файловый менеджер: F5 обновить, Shift+F5/F6 передать, F7 папка, F2 переименовать, Del удалить, двойной щелчок по файлу на сервере — открыть и редактировать (сохранение загружает обратно).",
        "Горячие клавиши");

    void ShowAddressHelp() => MessageBox.Show(this,
        "Введите в адресной строке и нажмите Enter:\n\n" +
        "  192.168.1.10                 → SSH (порт 22)\n  root@server                  → SSH под root\n  ssh://admin@host:2222\n" +
        "  rdp://DOMAIN\\user@10.0.0.5\n  vnc://host:5901\n  sftp://user@host/var/log\n  ftp://user@host  /  ftps://…\n" +
        "  telnet://switch\n  serial://COM3:115200\n  cmd, powershell, pwsh, wsl     → локальная консоль\n  Имя сохранённой сессии\n\n" +
        "Также можно писать «rdp host» вместо «rdp://host».", "Адресная строка");

    // ================================================================== lifetime

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        var active = _ws.AllViews.Count(v => v.State == ConnState.Connected);
        if (active > 0 && Store.Settings.ConfirmCloseConnected && e.CloseReason == CloseReason.UserClosing &&
            MessageBox.Show(this, $"Активных подключений: {active}. Закрыть программу?", "RemoteHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
        {
            e.Cancel = true; return;
        }
        if (_fullScreen) ToggleFullScreen();
        var s = Store.Settings;
        s.Maximized = WindowState == FormWindowState.Maximized;
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        s.Bounds = new[] { b.X, b.Y, b.Width, b.Height };
        Store.SaveSettings();
        try { Store.SaveSessions(); } catch { }
        foreach (var v in _ws.AllViews.ToList()) { try { v.Dispose(); } catch { } }
        base.OnFormClosing(e);
    }
}
