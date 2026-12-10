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
    readonly List<(PaneLayout lay, ToolStripItem item)> _layoutItems = new();
    bool _broadcast, _fullScreen;
    FormWindowState _preFsState; Rectangle _preFsBounds;
    readonly System.Windows.Forms.Timer _keyTimer = new() { Interval = 500 };

    public MainForm()
    {
        Text = "RemoteHub Native";
        Icon = Icons.AppIcon();
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        KeyPreview = true;
        MinimumSize = new Size(800, 500);
        var s = Store.Settings;
        if (s.Bounds is { Length: 4 }) { StartPosition = FormStartPosition.Manual; Bounds = new Rectangle(s.Bounds[0], s.Bounds[1], s.Bounds[2], s.Bounds[3]); }
        else Size = new Size(1400, 860);
        if (s.Maximized) WindowState = FormWindowState.Maximized;

        RegisterHotkeys();
        BuildMenu();
        BuildToolbar();
        BuildAddressBar();
        BuildCompose();
        BuildStatus();

        AuthDialog.VaultPicker = (si, owner) =>
        {
            var it = VaultPickerForm.Pick(owner, si);
            if (it == null) return null;
            return new AuthResult { User = it.User, Password = it.IsSshKey ? "" : it.Password ?? "", KeyText = it.IsSshKey ? it.PrivateKey : null, KeyFile = it.IsSshKey ? "(Bitwarden) " + it.Name : null, UseKey = it.IsSshKey };
        };
        Bitwarden.LoginRequested += () => { BitwardenLoginForm.Run(this, cmd => OpenLocal(cmd)); };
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
        _ws.LayoutChanged += SaveLayout;
        // a session dragged from the tree can also be dropped at a side of a pane to open it in a new one
        _tree.RunDrag = drag => _ws.RunDockDrag(drag);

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
        MasterPassword.Init(this);
        AppLock.Init(this);
        Team.MountAll();
        Team.Changed += () => _tree.Reload();
        if (Store.Settings.TeamFiles.Count > 0) _tree.Reload();

        Theme.Changed += ApplyTheme;
        ApplyTheme();
        if (Enum.TryParse<PaneLayout>(s.Layout, out var l) && l != PaneLayout.Custom) SetLayout(l);
        else if (string.IsNullOrEmpty(s.Layout) || !_ws.SetLayoutSpec(s.Layout)) SetLayout(PaneLayout.Single);
        _tools.Visible = s.ToolbarVisible; _address.Visible = s.AddressBarVisible; _status.Visible = s.StatusBarVisible; _compose.Visible = s.ComposeBarVisible;
        SyncViewMenu();
        Shown += (_, _) => Bitwarden.WarmUp();   // bw is slow to start: ask its status before it is needed
        HighlightDialog.Apply();
        Shown += (_, _) =>
        {
            ArrangeSplit();
            _tree.Tree.Focus();
            // a new version on GitHub (background, at most once a day)
            if (!Environment.GetCommandLineArgs().Skip(1).Any(a => a.StartsWith("--"))) UpdateUI.CheckOnStartup(this);
            // anonymous statistics: the one-time notice a few seconds after start, then the daily signal
            var statsDelay = new System.Windows.Forms.Timer { Interval = 4000 };
            statsDelay.Tick += (_, _) => { statsDelay.Dispose(); StatsUI.OnStartup(this); };
            statsDelay.Start();
            foreach (var a in Environment.GetCommandLineArgs().Skip(1))
            {
                if (a.StartsWith("--layout=") && Enum.TryParse<PaneLayout>(a[9..], true, out var lay)) SetLayout(lay);
                else if (a == "--distribute") DistributeTabs();
                else if (a == "--dark") SetTheme("Dark");
                else if (a == "--light") SetTheme("Light");
                else if (a == "--new-session") BeginInvoke(() => NewSession(Store.Root));
                else if (a == "--demo") OpenDemo();
                else if (a == "--profiles") BeginInvoke(ShowProfiles);
                else if (a == "--hotkeys") BeginInvoke(ShowHotkeys);
                else if (a.StartsWith("--tags-help"))
                {
                    var tagSession = a.Length > 12 ? Store.Root.AllSessions().FirstOrDefault(x => x.Name == a[12..]) : null;
                    BeginInvoke(() => TagsHelpForm.Show(this, tagSession));
                }
#if TESTHOOKS
                // test-only hooks (they change data without asking): built only with -p:DefineConstants=TESTHOOKS
                else if (a == "--vaultdemo") BeginInvoke(() => VaultPickerForm.Demo(this));
                else if (a == "--crash") BeginInvoke(() => throw new InvalidOperationException("Test error for the report: 192.0.2.10, user@example.com"));
                else if (a == "--keytest") RunKeyTest();
                else if (a == "--bw-preview") BeginInvoke(() => BitwardenLoginForm.Preview(this));
                else if (a == "--xshell-crypto-selftest")
                {
                    var rc4 = Convert.ToHexString(XshellSecret.Rc4(System.Text.Encoding.ASCII.GetBytes("Key"), System.Text.Encoding.ASCII.GetBytes("Plaintext")));
                    var enc = XshellSecret.EncryptForTest("Мастер-1", "P@ss слово");
                    var good = XshellSecret.FromMaster("Мастер-1", false).Decrypt(enc);
                    var bad = XshellSecret.FromMaster("wrong", false).Decrypt(enc);
                    // credential profile with an encrypted user name (Xshell 8)
                    var dir = Path.Combine(Store.Dir, "xs-selftest");
                    Directory.CreateDirectory(Path.Combine(dir, "Common", "Credential"));
                    File.WriteAllText(Path.Combine(dir, "Common", "Credential", "demo.xcrf"),
                        $"[CREDENTIAL]\r\nName=demo\r\nUserName={XshellSecret.EncryptForTest("Мастер-1", "CORP\\admin")}\r\nPassword={XshellSecret.EncryptForTest("Мастер-1", "Секрет123")}\r\n", System.Text.Encoding.Unicode);
                    string E(string v) => XshellSecret.EncryptForTest("Мастер-1", v);
                    var cd = Path.Combine(dir, "Common", "Credential");
                    File.WriteAllText(Path.Combine(cd, "alpha.xcrf"), $"[CREDENTIAL]\r\nName=ALPHA\r\nUserName={E("Administrator")}\r\nPassword={E("alpha-pass")}\r\n", System.Text.Encoding.Unicode);
                    File.WriteAllText(Path.Combine(cd, "beta.xcrf"), $"[CREDENTIAL]\r\nName=BETA\r\nUserName={E("Administrator")}\r\nPassword={E("beta-pass")}\r\n", System.Text.Encoding.Unicode);
                    var sd = Path.Combine(dir, "Xshell", "Sessions", "Windows");
                    Directory.CreateDirectory(sd);
                    File.WriteAllText(Path.Combine(sd, "SRV-TERM.xsh"), "[CONNECTION]\r\nHost=192.0.2.10\r\nProtocol=RDP\r\n[CONNECTION:AUTHENTICATION]\r\nUseAuthProfile=1\r\nAuthProfile=BETA\r\n", System.Text.Encoding.Unicode);
                    File.WriteAllText(Path.Combine(sd, "SRV-MAIN.xsh"), "[CONNECTION]\r\nHost=10.0.0.2\r\nProtocol=RDP\r\n[CONNECTION:AUTHENTICATION]\r\nUseAuthProfile=1\r\nAuthProfile=ALPHA\r\n", System.Text.Encoding.Unicode);
                    File.WriteAllText(Path.Combine(sd, "OWN.xsh"), $"[CONNECTION]\r\nHost=192.0.2.9\r\nProtocol=SSH\r\n[CONNECTION:AUTHENTICATION]\r\nUserName={E("root")}\r\nPassword={E("own-pass")}\r\n", System.Text.Encoding.Unicode);
                    // state left by the old import: encrypted login + copied password, no profile link
                    var old = new List<SessionInfo>();
                    foreach (var (n, h, pr0) in new[] { ("SRV-TERM", "192.0.2.10", Protocol.RDP), ("SRV-MAIN", "10.0.0.2", Protocol.RDP), ("OWN", "192.0.2.9", Protocol.SSH) })
                    {
                        var s0 = new SessionInfo { Name = n, Host = h, Protocol = pr0, Username = E("Administrator") };
                        s0.Password = "copied";
                        old.Add(s0);
                    }
                    old[2].PasswordEnc = null;
                    var sec = XshellSecret.FromMaster("Мастер-1", false);
                    var r = Importers.ImportXshellPasswords(dir, sec, old);
                    var lines = new List<string> { $"rc4={rc4} (expect BBF316E8D940AF0AD3)", $"good={good}", $"bad={bad ?? "null"}",
                        $"repair: linked={r.SessionsLinked} pw={r.SessionsPasswords} repaired={r.SessionsRepaired} unmatched={r.Unmatched}" };
                    foreach (var (p, pw, _) in r.Profiles) lines.Add($"  profile {p.Name}: {ProfileEngine.FullLogin(p)} pwd={pw} tags={p.Tags?.Replace("\n", " ")}");
                    foreach (var s0 in old) lines.Add($"  session {s0.Name}: user={s0.Username} src={s0.CredSource} prof={r.Profiles.FirstOrDefault(x => x.profile.Id == s0.CredProfileId).profile?.Name} ownpwd={s0.Password}");
                    // fresh session import of the same folder
                    var f = Importers.FromXshell(Path.Combine(dir, "Xshell", "Sessions"), XshellSecret.FromMaster("Мастер-1", false));
                    lines.Add($"session import: linked={Importers.CredApplied} profiles={string.Join(",", Importers.LastProfiles.Select(x => x.Profile.Name))}");
                    foreach (var s0 in f.AllSessions()) lines.Add($"  session {s0.Name}: user={s0.Username} src={s0.CredSource} prof={Importers.LastProfiles.FirstOrDefault(x => x.Profile.Id == s0.CredProfileId)?.Profile.Name} ownpwd={s0.Password}");
                    File.WriteAllLines(Path.Combine(Store.Dir, "xshell-crypto-test.txt"), lines);
                }
                else if (a.StartsWith("--xshell-pw-test="))
                {
                    // test hook: credential import without dialogs, summary written to data\xshell-pw-test.txt
                    var r = Importers.ImportXshellPasswords(a[17..], XshellSecret.FromMaster(null), Store.Root.AllSessions());
                    var lines = new List<string> { $"cred={r.CredFiles} xsh={r.XshellSessions} linked={r.SessionsLinked} pw={r.SessionsPasswords} unmatched={r.Unmatched}" };
                    foreach (var (p, _, isNew) in r.Profiles) lines.Add($"{(isNew ? "new" : "upd")} {p.Name} | {p.Username} | {p.Domain} | {p.Tags?.Replace("\n", " ")}");
                    foreach (var s in Store.Root.AllSessions()) lines.Add($"session {s.Name} {s.Protocol} {s.Host} src={s.CredSource} prof={s.CredProfileId}");
                    File.WriteAllLines(Path.Combine(Store.Dir, "xshell-pw-test.txt"), lines);
                }
                else if (a.StartsWith("--props="))
                {
                    // test hook: --props=SessionName|Page
                    var pp = a[8..].Split('|');
                    var si = Store.Root.AllSessions().FirstOrDefault(x => x.Name == pp[0]);
                    if (si != null) BeginInvoke(() => { using var d = new SessionDialog(si, false) { StartPage = pp.Length > 1 ? pp[1] : null }; d.ShowDialog(this); });
                }
                else if (a.StartsWith("--then-layout="))
                {
                    // test hook: --then-layout=Single:4000 switches the layout after a delay
                    var parts = a[14..].Split(':');
                    if (Enum.TryParse<PaneLayout>(parts[0], true, out var later))
                    {
                        var tm = new System.Windows.Forms.Timer { Interval = parts.Length > 1 && int.TryParse(parts[1], out var ms) ? ms : 3000 };
                        tm.Tick += (_, _) => { tm.Dispose(); SetLayout(later); };
                        tm.Start();
                    }
                }
                else if (a.StartsWith("--font=")) { Store.Settings.FontFamily = a[7..]; }
                else if (a.StartsWith("--renderer=")) { Store.Settings.Renderer = a[11..]; }
#endif
                else if (!a.StartsWith("--")) QuickConnect(a);
            }
        };
    }

    // ================================================================== building UI

    readonly List<(ToolStripMenuItem item, string id)> _hkItems = new();

    /// <summary>Menu item bound to a hotkey action: the shortcut text follows the user's settings.</summary>
    ToolStripMenuItem MiK(string text, string glyph, string id)
    {
        var mi = Mi(text, glyph, () => Hotkeys.Run(id));
        mi.ShortcutKeyDisplayString = Hotkeys.Effective(id);
        _hkItems.Add((mi, id));
        return mi;
    }

    void RefreshMenuKeys()
    {
        foreach (var (mi, id) in _hkItems) mi.ShortcutKeyDisplayString = Hotkeys.Effective(id);
    }

    void ShowHotkeys()
    {
        using var d = new HotkeysDialog();
        if (d.ShowDialog(this) == DialogResult.OK) RefreshMenuKeys();
    }

    void RegisterHotkeys()
    {
        SessionView V() => _ws.ActiveView;
        string S = global::RemoteHub.L.T("Сессии"), T = global::RemoteHub.L.T("Вкладки и окно"), E = global::RemoteHub.L.T("Правка"), B = "Bitwarden", P = global::RemoteHub.L.T("Программа");
        Hotkeys.Register("new_session", S, global::RemoteHub.L.T("Новая сессия"), "Ctrl+Shift+N", () => NewSession(_tree.SelectedFolder()));
        Hotkeys.Register("quick_connect", S, global::RemoteHub.L.T("Адресная строка (быстрое подключение)"), "Ctrl+Shift+L", FocusAddress);
        Hotkeys.Register("quick_search", S, global::RemoteHub.L.T("Быстрый поиск сессий"), "Ctrl+Shift+K", ShowQuickSearch);
        Hotkeys.Register("app_lock", S, global::RemoteHub.L.T("Заблокировать RemoteHub"), "Ctrl+Shift+F12", () => { if (AppLock.Enabled) AppLock.Lock(); else AppLockSettings.Show(this); });
        Hotkeys.Register("snippet_run", S, global::RemoteHub.L.T("Быстрый запуск команды"), "Ctrl+Shift+J", ShowSnippetPalette);
        Hotkeys.Register("local_shell", S, global::RemoteHub.L.T("Локальный терминал (PowerShell)"), "Ctrl+Shift+T", () => OpenLocal("powershell.exe"));
        Hotkeys.Register("local_cmd", S, global::RemoteHub.L.T("Командная строка (CMD)"), "", () => OpenLocal("cmd.exe"));
        Hotkeys.Register("reconnect", S, global::RemoteHub.L.T("Переподключить"), "Ctrl+Shift+R", () => V()?.Reconnect());
        Hotkeys.Register("disconnect", S, global::RemoteHub.L.T("Отключить"), "", () => V()?.Disconnect());
        Hotkeys.Register("duplicate_tab", S, global::RemoteHub.L.T("Дублировать вкладку"), "Ctrl+Shift+D", () => DuplicateTab(V()));
        Hotkeys.Register("open_sftp", S, global::RemoteHub.L.T("Открыть SFTP для SSH-сессии"), "Ctrl+Shift+S", () => { if (V() != null) OpenSftpFor(V()); });
        Hotkeys.Register("session_props", S, global::RemoteHub.L.T("Свойства сессии"), "", () => { if (V() != null) EditSession(V().Info); });
        Hotkeys.Register("toggle_log", S, global::RemoteHub.L.T("Записывать лог / остановить"), "", () => { if (V() != null) ToggleLogFor(V()); });
        Hotkeys.Register("close_tab", S, global::RemoteHub.L.T("Закрыть вкладку"), "Ctrl+Shift+W, Ctrl+F4", () => { if (V() != null) CloseTab(V()); });
        Hotkeys.Register("next_tab", T, global::RemoteHub.L.T("Следующая вкладка"), "Ctrl+Tab, Ctrl+PageDown", () => _ws.SelectRelative(1));
        Hotkeys.Register("prev_tab", T, global::RemoteHub.L.T("Предыдущая вкладка"), "Ctrl+Shift+Tab, Ctrl+PageUp", () => _ws.SelectRelative(-1));
        for (int i = 1; i <= 9; i++) { int n = i; Hotkeys.Register($"tab_{n}", T, global::RemoteHub.L.F("Вкладка {0}", n), $"Alt+{n}", () => _ws.SelectIndex(n - 1)); }
        Hotkeys.Register("next_pane", T, global::RemoteHub.L.T("Следующая панель"), "Ctrl+Shift+P", NextPane);
        Hotkeys.Register("layout_1", T, global::RemoteHub.L.T("Плитка: одна панель"), "", () => SetLayout(PaneLayout.Single));
        Hotkeys.Register("layout_2x1", T, global::RemoteHub.L.T("Плитка: 2 × 1"), "", () => SetLayout(PaneLayout.Cols2));
        Hotkeys.Register("layout_1x2", T, global::RemoteHub.L.T("Плитка: 1 × 2"), "", () => SetLayout(PaneLayout.Rows2));
        Hotkeys.Register("layout_2x2", T, global::RemoteHub.L.T("Плитка: 2 × 2"), "", () => SetLayout(PaneLayout.Grid4));
        Hotkeys.Register("layout_leftbig", T, global::RemoteHub.L.T("Плитка: большая слева, две справа"), "", () => SetLayout(PaneLayout.LeftBig));
        Hotkeys.Register("layout_rightbig", T, global::RemoteHub.L.T("Плитка: большая справа, две слева"), "", () => SetLayout(PaneLayout.RightBig));
        Hotkeys.Register("split_right", T, global::RemoteHub.L.T("Вкладку в новую панель справа"), "", () => { if (_ws.ActiveView != null) _ws.SplitWith(_ws.ActiveView, DockZone.Right); });
        Hotkeys.Register("split_down", T, global::RemoteHub.L.T("Вкладку в новую панель снизу"), "", () => { if (_ws.ActiveView != null) _ws.SplitWith(_ws.ActiveView, DockZone.Bottom); });
        Hotkeys.Register("toggle_tree", T, global::RemoteHub.L.T("Показать/скрыть список сессий"), "Ctrl+Shift+M", () => SetTreeVisible(!Store.Settings.TreeVisible));
        Hotkeys.Register("fullscreen", T, global::RemoteHub.L.T("Полноэкранный режим"), "F11, Alt+Enter", ToggleFullScreen);
        Hotkeys.Register("broadcast", T, global::RemoteHub.L.T("Ввод во все терминалы"), "Ctrl+Shift+B", ToggleBroadcast);
        Hotkeys.Register("copy", E, global::RemoteHub.L.T("Копировать"), "Ctrl+Shift+C", () => V()?.Copy());
        Hotkeys.Register("paste", E, global::RemoteHub.L.T("Вставить"), "Ctrl+Shift+V", () => V()?.Paste());
        Hotkeys.Register("find", E, global::RemoteHub.L.T("Найти в терминале"), "Ctrl+Shift+F", () => V()?.Find());
        Hotkeys.Register("clear_screen", E, global::RemoteHub.L.T("Очистить экран"), "", () => V()?.ClearScreen());
        Hotkeys.Register("vault_type", B, global::RemoteHub.L.T("Вставить пароль в терминал"), "Ctrl+Shift+I", () => VaultType(false));
        Hotkeys.Register("vault_type_enter", B, global::RemoteHub.L.T("Вставить пароль и нажать Enter"), "Ctrl+Shift+U", () => VaultType(true));
        Hotkeys.Register("vault_copy", B, global::RemoteHub.L.T("Копировать пароль в буфер (30 с)"), "Ctrl+Shift+Y", VaultCopy);
        Hotkeys.Register("vault_unlock", B, global::RemoteHub.L.T("Разблокировать хранилище"), "", () => Bitwarden.EnsureUnlocked(this));
        Hotkeys.Register("vault_lock", B, global::RemoteHub.L.T("Заблокировать хранилище"), "", Bitwarden.Lock);
        Hotkeys.Register("options", P, global::RemoteHub.L.T("Параметры"), "", ShowOptions);
        Hotkeys.Register("hotkeys", P, global::RemoteHub.L.T("Горячие клавиши"), "", ShowHotkeys);
        Hotkeys.Register("theme", P, global::RemoteHub.L.T("Переключить светлую/тёмную тему"), "", () => SetTheme(Theme.Dark ? "Light" : "Dark"));
        Hotkeys.Rebuild();
        RemoteHub.Terminal.TerminalControl.IsAppHotkey = k => Hotkeys.IsBound(k);
    }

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
        var file = new ToolStripMenuItem(global::RemoteHub.L.T("Файл"));
        file.DropDownItems.AddRange(new ToolStripItem[]
        {
            MiK(global::RemoteHub.L.T("Новая сессия…"), Icons.Add, "new_session"),
            Mi(global::RemoteHub.L.T("Новая папка"), Icons.NewFolder, () => _tree.NewFolder(_tree.SelectedFolder())),
            MiK(global::RemoteHub.L.T("Быстрое подключение"), Icons.Link, "quick_connect"),
            MiK(global::RemoteHub.L.T("Быстрый поиск сессий…"), Icons.Search, "quick_search"),
            new ToolStripSeparator(),
            MiK(global::RemoteHub.L.T("Локальный терминал (PowerShell)"), Icons.Terminal, "local_shell"),
            Mi(global::RemoteHub.L.T("Командная строка (CMD)"), Icons.Terminal, () => OpenLocal("cmd.exe")),
            Mi("WSL / Docker / Kubernetes…", Icons.Terminal, OpenLocalTarget),
            new ToolStripSeparator(),
            Sub(global::RemoteHub.L.T("Импорт"), Icons.Import,
                Mi(global::RemoteHub.L.T("Xshell / Xftp: файл экспорта (*.xts)…"), null, ImportXshellArchive),
                Mi(global::RemoteHub.L.T("Xshell / Xftp: папка с сессиями…"), null, ImportXshell),
                Mi(global::RemoteHub.L.T("Xshell / Xftp: отдельные файлы (*.xsh, *.xfp)…"), null, ImportXshellFiles),
                new ToolStripSeparator(),
                Mi(global::RemoteHub.L.T("Xshell: пароли и профили авторизации…"), Icons.Lock, ImportXshellPasswords),
                new ToolStripSeparator(),
                Mi(global::RemoteHub.L.T("Сессии PuTTY (реестр)"), null, ImportPutty),
                Mi(global::RemoteHub.L.T("MobaXterm (MobaXterm.ini, *.mxtsessions)…"), null, ImportMoba),
                Mi(global::RemoteHub.L.T("mRemoteNG (confCons.xml)…"), null, ImportMremote),
                Mi(global::RemoteHub.L.T("RDCMan (*.rdg)…"), null, ImportRdcMan),
                Mi(global::RemoteHub.L.T("SecureCRT (папка Sessions)…"), null, ImportSecureCrt),
                Mi(global::RemoteHub.L.T("Файлы .rdp…"), null, ImportRdp),
                Mi("RemoteHub JSON…", null, ImportJson)),
            Sub(global::RemoteHub.L.T("Экспорт"), Icons.Export,
                Mi(global::RemoteHub.L.T("Все сессии в JSON…"), null, () => ExportJson(false)),
                Mi(global::RemoteHub.L.T("Все сессии в JSON с паролями (только для этого пользователя Windows)…"), null, () => ExportJson(true))),
            Sub(global::RemoteHub.L.T("Резервная копия"), Icons.Export,
                Mi(global::RemoteHub.L.T("Сохранить всё в файл…"), null, () => BackupUI.Save(this)),
                Mi(global::RemoteHub.L.T("Восстановить из файла…"), null, () => { if (BackupUI.Restore(this)) { _tree.Reload(); RefreshAutocomplete(); HighlightDialog.Apply(); } })),
            Mi(global::RemoteHub.L.T("Открыть папку данных"), Icons.FolderOpen, () => System.Diagnostics.Process.Start("explorer.exe", $"\"{Store.Dir}\"")),
            new ToolStripSeparator(),
            Mi(global::RemoteHub.L.T("Выход"), null, Close, Keys.Alt | Keys.F4)
        });

        var edit = new ToolStripMenuItem(global::RemoteHub.L.T("Правка"));
        edit.DropDownItems.AddRange(new ToolStripItem[]
        {
            MiK(global::RemoteHub.L.T("Копировать"), Icons.Copy, "copy"),
            MiK(global::RemoteHub.L.T("Вставить"), Icons.Paste, "paste"),
            Mi(global::RemoteHub.L.T("Выделить всё"), null, () => _ws.ActiveView?.SelectAll()),
            MiK(global::RemoteHub.L.T("Найти…"), Icons.Search, "find"),
            new ToolStripSeparator(),
            MiK(global::RemoteHub.L.T("Вставить пароль из Bitwarden"), Icons.Lock, "vault_type"),
            MiK(global::RemoteHub.L.T("Вставить пароль из Bitwarden и Enter"), null, "vault_type_enter"),
            MiK(global::RemoteHub.L.T("Копировать пароль из Bitwarden (30 с)"), null, "vault_copy"),
            new ToolStripSeparator(),
            Mi(global::RemoteHub.L.T("Очистить экран"), Icons.Clear, () => _ws.ActiveView?.ClearScreen()),
            Mi(global::RemoteHub.L.T("Шрифт крупнее"), null, () => _ws.ActiveView?.ChangeFontSize(1), Keys.None, "Ctrl+="),
            Mi(global::RemoteHub.L.T("Шрифт мельче"), null, () => _ws.ActiveView?.ChangeFontSize(-1), Keys.None, "Ctrl+-"),
        });

        var view = new ToolStripMenuItem(global::RemoteHub.L.T("Вид"));
        view.DropDownOpening += (_, _) => SyncViewMenu();
        _treeMenu = MiK(global::RemoteHub.L.T("Управление сессиями"), Icons.People, "toggle_tree");
        _treeRightMenu = Mi(global::RemoteHub.L.T("Список сессий справа"), null, () => { Store.Settings.TreeOnRight = !Store.Settings.TreeOnRight; ArrangeSplit(); SyncViewMenu(); Store.SaveSettings(); });
        _toolbarMenu = Mi(global::RemoteHub.L.T("Панель инструментов"), null, () => { Store.Settings.ToolbarVisible = !Store.Settings.ToolbarVisible; _tools.Visible = Store.Settings.ToolbarVisible; SyncViewMenu(); Store.SaveSettings(); });
        _addressMenu = Mi(global::RemoteHub.L.T("Адресная строка"), null, () => { Store.Settings.AddressBarVisible = !Store.Settings.AddressBarVisible; _address.Visible = Store.Settings.AddressBarVisible; SyncViewMenu(); Store.SaveSettings(); });
        _composeMenu = Mi(global::RemoteHub.L.T("Панель отправки команд"), Icons.Send, () => { Store.Settings.ComposeBarVisible = !Store.Settings.ComposeBarVisible; _compose.Visible = Store.Settings.ComposeBarVisible; SyncViewMenu(); Store.SaveSettings(); if (_compose.Visible) _composeText.Focus(); });
        _statusMenu = Mi(global::RemoteHub.L.T("Строка состояния"), null, () => { Store.Settings.StatusBarVisible = !Store.Settings.StatusBarVisible; _status.Visible = Store.Settings.StatusBarVisible; SyncViewMenu(); Store.SaveSettings(); });
        _lightMenu = Mi(global::RemoteHub.L.T("Светлая тема"), null, () => SetTheme("Light"));
        _darkMenu = Mi(global::RemoteHub.L.T("Тёмная тема"), null, () => SetTheme("Dark"));
        view.DropDownItems.AddRange(new ToolStripItem[]
        {
            _treeMenu, _treeRightMenu, new ToolStripSeparator(), _toolbarMenu, _addressMenu, _composeMenu, _statusMenu,
            new ToolStripSeparator(), _lightMenu, _darkMenu, new ToolStripSeparator(),
            MiK(global::RemoteHub.L.T("Полноэкранный режим"), Icons.FullScreen, "fullscreen")
        });

        var session = new ToolStripMenuItem(global::RemoteHub.L.T("Сессия"));
        session.DropDownItems.AddRange(new ToolStripItem[]
        {
            MiK(global::RemoteHub.L.T("Переподключить"), Icons.Refresh, "reconnect"),
            Mi(global::RemoteHub.L.T("Отключить"), Icons.Stop, () => _ws.ActiveView?.Disconnect()),
            MiK(global::RemoteHub.L.T("Дублировать вкладку"), Icons.Copy, "duplicate_tab"),
            MiK(global::RemoteHub.L.T("Открыть SFTP для этой сессии"), Icons.FolderOpen, "open_sftp"),
            Mi(global::RemoteHub.L.T("Свойства сессии…"), Icons.Settings, () => { if (_ws.ActiveView != null) EditSession(_ws.ActiveView.Info); }),
            Mi(global::RemoteHub.L.T("Записывать лог…"), Icons.Record, () => { if (_ws.ActiveView != null) ToggleLogFor(_ws.ActiveView); }),
            new ToolStripSeparator(),
            MiK(global::RemoteHub.L.T("Закрыть вкладку"), Icons.Close, "close_tab"),
            Mi(global::RemoteHub.L.T("Переподключить все отключённые"), Icons.Refresh, () => { foreach (var v in _ws.AllViews.Where(v => v.State == ConnState.Disconnected)) v.Reconnect(); }),
        });

        var window = new ToolStripMenuItem(global::RemoteHub.L.T("Окно"));
        window.DropDownItems.AddRange(LayoutMenuItems().ToArray());
        window.DropDownItems.AddRange(new ToolStripItem[]
        {
            new ToolStripSeparator(),
            new ToolStripMenuItem(global::RemoteHub.L.T("Подсказка: перетащите вкладку к краю панели — она откроется в новой панели рядом")) { Enabled = false },
            Mi(global::RemoteHub.L.T("Выровнять панели"), null, () => _ws.EqualizeSplits()),
            Mi(global::RemoteHub.L.T("Разложить вкладки по панелям"), null, DistributeTabs),
            new ToolStripSeparator(),
            MiK(global::RemoteHub.L.T("Следующая вкладка"), null, "next_tab"),
            MiK(global::RemoteHub.L.T("Предыдущая вкладка"), null, "prev_tab"),
            MiK(global::RemoteHub.L.T("Следующая панель"), null, "next_pane"),
        });

        var tools = new ToolStripMenuItem(global::RemoteHub.L.T("Инструменты"));
        _broadcastMenu = MiK(global::RemoteHub.L.T("Ввод во все терминалы"), Icons.Broadcast, "broadcast");
        tools.DropDownItems.AddRange(new ToolStripItem[]
        {
            _broadcastMenu,
            new ToolStripSeparator(),
            Mi("PowerShell", Icons.Terminal, () => OpenLocal("powershell.exe")),
            OnlyIf(Mi("PowerShell 7 (pwsh)", Icons.Terminal, () => OpenLocal("pwsh.exe")), ExistsOnPath("pwsh.exe")),
            Mi("CMD", Icons.Terminal, () => OpenLocal("cmd.exe")),
            Mi("WSL", Icons.Terminal, () => OpenLocal("wsl.exe")),
            new ToolStripSeparator(),
            MiK(global::RemoteHub.L.T("Быстрый запуск команды…"), Icons.Send, "snippet_run"),
            Mi(global::RemoteHub.L.T("Команды (сниппеты)…"), null, ShowSnippets),
            Mi(global::RemoteHub.L.T("Подсветка вывода…"), null, () => { if (HighlightDialog.ShowFor(this)) foreach (var v in _ws.AllViews) v.Invalidate(true); }),
            Mi(global::RemoteHub.L.T("SSH-ключи…"), Icons.Lock, () => SshKeyDialog.ShowFor(this, _ws.ActiveView?.Info is { Protocol: Protocol.SSH or Protocol.SFTP } si && !si.IsTransient ? si : null)),
            new ToolStripSeparator(),
            Mi(global::RemoteHub.L.T("Профили авторизации…"), Icons.People, ShowProfiles),
            Mi(global::RemoteHub.L.T("Мастер-пароль…"), Icons.Lock, () => MasterPassword.ShowSettings(this)),
            Mi(global::RemoteHub.L.T("Блокировка программы…"), Icons.Lock, () => AppLockSettings.Show(this)),
            Mi(global::RemoteHub.L.T("Общие сессии команды…"), Icons.People, () => { if (TeamDialog.ShowFor(this, () => _tree.SelectedFolder())) { _tree.Reload(); RefreshAutocomplete(); } }),
            Sub("Bitwarden", Icons.Lock,
                Mi(global::RemoteHub.L.T("Разблокировать хранилище…"), null, () => { if (Bitwarden.EnsureUnlocked(this)) { MessageBox.Show(this, global::RemoteHub.L.T("Хранилище Bitwarden разблокировано."), "Bitwarden"); ProfileEngine.AutoSyncIfDue(this); } }),
                Mi(global::RemoteHub.L.T("Заблокировать"), null, Bitwarden.Lock),
                Mi(global::RemoteHub.L.T("Синхронизировать профили"), Icons.Refresh, SyncProfiles),
                Mi(global::RemoteHub.L.T("Найти запись…"), Icons.Search, () => { var it = VaultPickerForm.Pick(this, ""); if (it != null && !it.IsSshKey && it.Password != null) { VaultActions.CopySecret(it.Password); MessageBox.Show(this, global::RemoteHub.L.T("Пароль скопирован в буфер обмена (без журнала буфера, очистится через 30 с)."), "Bitwarden"); } }),
                Mi(global::RemoteHub.L.T("Войти в Bitwarden…"), null, () => BitwardenLoginForm.Run(this, cmd => OpenLocal(cmd))),
                Mi(global::RemoteHub.L.T("Ключи SSH-агента…"), null, ShowAgentKeys)),
            Mi(global::RemoteHub.L.T("Горячие клавиши…"), Icons.Keyboard, ShowHotkeys),
            Mi(global::RemoteHub.L.T("Удалить сохранённые ключи хостов…"), Icons.Lock, ClearKnownHosts),
            Mi(global::RemoteHub.L.T("Параметры…"), Icons.Settings, ShowOptions),
        });

        var help = new ToolStripMenuItem(global::RemoteHub.L.T("Помощь"));
        var lang = new ToolStripMenuItem("Язык / Language", Icons.Tool(Icons.Info)) { Tag = Icons.Info };
        foreach (var (code, text) in new[] { ("", "Как в Windows / As in Windows"), ("ru", "Русский"), ("en", "English") })
            lang.DropDownItems.Add(new ToolStripMenuItem(text, null, (_, _) => SetLanguage(code)) { Checked = (Store.Settings.Language ?? "") == code });
        view.DropDownItems.Add(new ToolStripSeparator());
        view.DropDownItems.Add(lang);
        var autoUpd = new ToolStripMenuItem(global::RemoteHub.L.T("Проверять обновления при запуске")) { Checked = Store.Settings.CheckUpdates, CheckOnClick = true };
        autoUpd.CheckedChanged += (_, _) => { Store.Settings.CheckUpdates = autoUpd.Checked; try { Store.SaveSettings(); } catch { } };
        var stats = new ToolStripMenuItem(global::RemoteHub.L.T("Отправлять анонимную статистику")) { Checked = Store.Settings.Telemetry, CheckOnClick = true };
        stats.CheckedChanged += (_, _) =>
        {
            Store.Settings.Telemetry = stats.Checked;
            Store.Settings.TelemetryNoticeShown = true;
            try { Store.SaveSettings(); } catch { }
            if (stats.Checked) Telemetry.Start();
        };
        help.DropDownItems.AddRange(new ToolStripItem[]
        {
            Mi(global::RemoteHub.L.T("Горячие клавиши"), Icons.Keyboard, ShowShortcuts),
            Mi(global::RemoteHub.L.T("Формат адресной строки"), Icons.Info, ShowAddressHelp),
            Mi(global::RemoteHub.L.T("Проверка отрисовки терминала"), Icons.Terminal, OpenDemo),
            Mi(global::RemoteHub.L.T("Теги Bitwarden"), Icons.Lock, () => TagsHelpForm.Show(this, _ws.ActiveView?.Info ?? _tree.SelectedSession)),
            new ToolStripSeparator(),
            Mi(global::RemoteHub.L.T("Проверить обновления"), Icons.Refresh, () => UpdateUI.CheckNow(this)),
            autoUpd,
            Mi(global::RemoteHub.L.T("Страница проекта на GitHub"), null, () => UpdateUI.OpenUrl("https://github.com/" + Updater.Repo)),
            new ToolStripSeparator(),
            Mi(global::RemoteHub.L.T("Сохранить отчёт об ошибке…"), Icons.Info, () => ReportUI.Show(this)),
            stats,
            Mi(global::RemoteHub.L.T("Политика обработки данных"), null, () => UpdateUI.OpenUrl(Telemetry.PolicyUrl)),
            new ToolStripSeparator(),
            Mi(global::RemoteHub.L.T("О программе"), Icons.Help, () => MessageBox.Show(this, global::RemoteHub.L.F("RemoteHub {0}\nМенеджер SSH / Telnet / RDP / VNC / SFTP / FTP / Serial / локальных консолей.\n\nhttps://github.com/{1}\nДанные: ", Updater.Display, Updater.Repo) + Store.Dir, global::RemoteHub.L.T("О программе"))),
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
        Btn(global::RemoteHub.L.T("Новая сессия (Ctrl+N)"), Icons.Add, () => NewSession(_tree.SelectedFolder()));
        Btn(global::RemoteHub.L.T("Новая папка"), Icons.NewFolder, () => _tree.NewFolder(_tree.SelectedFolder()));
        Btn(global::RemoteHub.L.T("Управление сессиями (Ctrl+Shift+M)"), Icons.People, () => SetTreeVisible(!Store.Settings.TreeVisible));
        _tools.Items.Add(new ToolStripSeparator());
        Btn(global::RemoteHub.L.T("Переподключить (Ctrl+Shift+R)"), Icons.Refresh, () => _ws.ActiveView?.Reconnect());
        Btn(global::RemoteHub.L.T("Отключить"), Icons.Stop, () => _ws.ActiveView?.Disconnect());
        Btn(global::RemoteHub.L.T("Свойства сессии"), Icons.Settings, () => { if (_ws.ActiveView != null) EditSession(_ws.ActiveView.Info); else if (_tree.SelectedSession != null) EditSession(_tree.SelectedSession); });
        _tools.Items.Add(new ToolStripSeparator());
        Btn(global::RemoteHub.L.T("Копировать (Ctrl+Shift+C)"), Icons.Copy, () => _ws.ActiveView?.Copy());
        Btn(global::RemoteHub.L.T("Вставить (Ctrl+Shift+V)"), Icons.Paste, () => _ws.ActiveView?.Paste());
        Btn(global::RemoteHub.L.T("Найти (Ctrl+Shift+F)"), Icons.Search, () => _ws.ActiveView?.Find());
        _tools.Items.Add(new ToolStripSeparator());
        Btn(global::RemoteHub.L.T("Локальный терминал (Ctrl+T)"), Icons.Terminal, () => OpenLocal("powershell.exe"));
        Btn(global::RemoteHub.L.T("Открыть SFTP для текущей SSH-сессии (Ctrl+Shift+S)"), Icons.FolderOpen, () => { if (_ws.ActiveView != null) OpenSftpFor(_ws.ActiveView); });
        Btn(global::RemoteHub.L.T("Записывать лог сессии"), Icons.Record, () => { if (_ws.ActiveView != null) ToggleLogFor(_ws.ActiveView); });
        _tools.Items.Add(new ToolStripSeparator());
        foreach (var lay in new[] { PaneLayout.Single, PaneLayout.Cols2, PaneLayout.Rows2, PaneLayout.Grid4 })
        {
            var b = new ToolStripButton(null, Icons.LayoutPreset(lay), (_, _) => SetLayout(lay)) { ToolTipText = global::RemoteHub.L.T("Плитка: ") + Workspace.Title(lay), Tag = "layout:" + lay };
            _tools.Items.Add(b);
            _layoutItems.Add((lay, b));
        }
        var more = new ToolStripDropDownButton(null, Icons.LayoutPreset(PaneLayout.RightBig)) { ToolTipText = global::RemoteHub.L.T("Другие раскладки"), Tag = "layout:" + PaneLayout.RightBig };
        more.DropDownItems.AddRange(LayoutMenuItems().ToArray());
        _tools.Items.Add(more);
        _tools.Items.Add(new ToolStripSeparator());
        _broadcastBtn = Btn(global::RemoteHub.L.T("Ввод во все терминалы (Ctrl+Shift+B)"), Icons.Broadcast, ToggleBroadcast);
        Btn(global::RemoteHub.L.T("Панель отправки команд"), Icons.Send, () => _composeMenu.PerformClick());
        Btn(global::RemoteHub.L.T("Полный экран (F11)"), Icons.FullScreen, ToggleFullScreen);
    }

    void BuildAddressBar()
    {
        var icon = new ToolStripLabel { Image = Icons.Tool(Icons.Globe), Tag = Icons.Globe, Margin = new Padding(2, 0, 4, 0) };
        _addrBox.ToolTipText = global::RemoteHub.L.T("Адрес: host, user@host, ssh://, rdp://, vnc://, sftp://, ftp://, telnet://, serial://COM3:115200, cmd, powershell или имя сессии");
        _addrBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; var t = _addrBox.Text; QuickConnect(t); }
            if (e.KeyCode == Keys.Escape) { _addrBox.Text = ""; _ws.ActiveView?.FocusSession(); e.SuppressKeyPress = true; }
        };
        _addrBox.ComboBox.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        _addrBox.ComboBox.AutoCompleteSource = AutoCompleteSource.CustomSource;
        _addrBox.DropDown += (_, _) => FillHistory();
        _addrBox.SelectedIndexChanged += (_, _) => { if (_addrBox.ComboBox.DroppedDown == false && _addrBox.SelectedItem is string s && s.Length > 0) BeginInvoke(() => QuickConnect(s)); };
        var go = new ToolStripButton(global::RemoteHub.L.T("Подключить"), Icons.Tool(Icons.Play), (_, _) => QuickConnect(_addrBox.Text)) { DisplayStyle = ToolStripItemDisplayStyle.ImageAndText, Alignment = ToolStripItemAlignment.Right, Tag = Icons.Play };
        var proto = new ToolStripDropDownButton(null, Icons.Tool(Icons.Link)) { ToolTipText = global::RemoteHub.L.T("Протокол"), Alignment = ToolStripItemAlignment.Right, Tag = Icons.Link };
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
        _address.HandleCreated += (_, _) => { SetCue(_addrBox.ComboBox, global::RemoteHub.L.T("Хост, IP адрес, user@host, rdp://host или название сессии")); FitAddress(); };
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
        _compose.Items.Add(new ToolStripLabel(global::RemoteHub.L.T("Отправить:")) { Image = Icons.Tool(Icons.Send) });
        _composeText.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SendCompose(); } };
        _compose.Items.Add(_composeText);
        _composeTarget.Items.AddRange(new object[] { global::RemoteHub.L.T("В текущую сессию"), global::RemoteHub.L.T("Во все в панели"), global::RemoteHub.L.T("Во все терминалы") });
        _composeTarget.SelectedIndex = 0;
        _compose.Items.Add(_composeTarget);
        _compose.Items.Add(new ToolStripButton(global::RemoteHub.L.T("Отправить"), null, (_, _) => SendCompose()));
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
        // from the settings: before the window is shown, Visible of the bars is still false
        _toolbarMenu.Checked = s.ToolbarVisible; _addressMenu.Checked = s.AddressBarVisible; _statusMenu.Checked = s.StatusBarVisible; _composeMenu.Checked = s.ComposeBarVisible;
        _lightMenu.Checked = !Theme.Dark; _darkMenu.Checked = Theme.Dark;
        foreach (var (lay, item) in _layoutItems)
        {
            if (item is ToolStripButton b) b.Checked = _ws.CurrentLayout == lay;
            else if (item is ToolStripMenuItem mi) mi.Checked = _ws.CurrentLayout == lay;
        }
        _broadcastBtn.Checked = _broadcast; _broadcastMenu.Checked = _broadcast;
    }

    void SetLayout(PaneLayout l) => _ws.SetLayout(l);

    /// <summary>Saves the interface language and offers a restart (all texts are built at start).</summary>
    void SetLanguage(string code)
    {
        if ((Store.Settings.Language ?? "") == code) return;
        Store.Settings.Language = code;
        try { Store.SaveSettings(); } catch { }
        var r = MessageBox.Show(this, "Язык изменится после перезапуска программы. Перезапустить сейчас?\n\nThe language changes after the program restarts. Restart now?",
            "RemoteHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r != DialogResult.Yes) return;
        Close();
        if (!IsDisposed && Visible) return;   // closing was cancelled
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false }); } catch { }
    }


    /// <summary>Remembers the arrangement: a preset by name, one made by dragging as its spec.</summary>
    void SaveLayout()
    {
        Store.Settings.Layout = _ws.CurrentLayout == PaneLayout.Custom ? _ws.Spec() : _ws.CurrentLayout.ToString();
        try { Store.SaveSettings(); } catch { }
        if (_broadcastBtn != null) SyncViewMenu();
    }

    /// <summary>Menu items for all presets (Window menu and the toolbar's "more layouts").</summary>
    List<ToolStripItem> LayoutMenuItems()
    {
        var list = new List<ToolStripItem>();
        PaneLayout[][] groups =
        {
            new[] { PaneLayout.Single, PaneLayout.Cols2, PaneLayout.Rows2, PaneLayout.Cols3, PaneLayout.Rows3 },
            new[] { PaneLayout.LeftBig, PaneLayout.RightBig, PaneLayout.TopBig, PaneLayout.BottomBig },
            new[] { PaneLayout.Grid4, PaneLayout.Grid6, PaneLayout.Grid9, PaneLayout.Grid16 }
        };
        foreach (var g in groups)
        {
            if (list.Count > 0) list.Add(new ToolStripSeparator());
            foreach (var lay in g)
            {
                var mi = new ToolStripMenuItem(Workspace.Title(lay), Icons.LayoutPreset(lay), (_, _) => SetLayout(lay)) { Tag = "layout:" + lay };
                list.Add(mi);
                _layoutItems.Add((lay, mi));
            }
        }
        return list;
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
                    it.Image = g.StartsWith("layout:") && Enum.TryParse<PaneLayout>(g[7..], out var pl) ? Icons.LayoutPreset(pl) : Icons.Tool(g);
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
            Set("extra", _broadcast ? global::RemoteHub.L.T("Режим ввода во все терминалы") : global::RemoteHub.L.T("Готово"));
        }
        else
        {
            var st = v.Status;
            var stateText = v.State switch { ConnState.Connected => global::RemoteHub.L.T("Подключено"), ConnState.Connecting => global::RemoteHub.L.T("Подключение…"), ConnState.Disconnected => global::RemoteHub.L.T("Отключено"), _ => global::RemoteHub.L.T("Не подключено") };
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
            var extra = (_broadcast ? global::RemoteHub.L.T("[Ввод во все] ") : "") + (v.IsLogging ? global::RemoteHub.L.T("[Лог] ") : "") + st.Extra;
            Set("extra", extra.Length > 0 ? extra : " ");
            Set("proto", st.Protocol);
            Set("size", st.Size);
            Set("enc", st.Encoding);
        }
        Set("count", global::RemoteHub.L.F("{0} сесс.", _ws.AllViews.Count()), string.Join("\n", _ws.AllViews.Select(x => $"{x.Title} — {x.State}")));
        UpdateKeys();
    }

    void UpdateTitle()
    {
        var v = _ws.ActiveView;
        var t = v == null ? "RemoteHub Native" : $"{v.Title} — {v.Info.Url()} — RemoteHub Native";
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

    void OpenLocalTarget()
    {
        var (t, save) = LocalTargetPicker.Pick(this);
        if (t == null) return;
        var s = new SessionInfo { Protocol = Protocol.Local, LocalShell = t.Command, Name = t.Name, Port = 0, IsTransient = !save };
        if (save)
        {
            (_tree.SelectedFolder() ?? Store.Root).Sessions.Add(s);
            Store.SaveSessions();
            _tree.Reload(s);
            RefreshAutocomplete();
        }
        OpenSession(s);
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

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

    /// <summary>
    /// Test hook: opens a local terminal and presses Ctrl+Shift+V / Ctrl+Shift+A / Ctrl+Shift+C through the normal
    /// message loop (modifiers via the thread keyboard state). Result → data\keytest.txt; the clipboard is restored.
    /// </summary>
    void RunKeyTest()
    {
        var s = new SessionInfo { Protocol = Protocol.Local, Name = "keytest", IsTransient = true, LocalShell = "cmd.exe" };
        OpenSession(s);
        string saved = null;
        try { saved = Clipboard.GetText(); } catch { }
        var log = new List<string>();
        void Press(Keys k, bool ctrlShift)
        {
            var st = new byte[256];
            if (ctrlShift) { st[0x11] = st[0xA2] = st[0x10] = st[0xA0] = 0x80; }
            SetKeyboardState(st);
            var term = FocusedControl();
            log.Add($"press {(ctrlShift ? "Ctrl+Shift+" : "")}{k} → focus {term?.GetType().Name}");
            PostMessage(term.Handle, 0x0100, (IntPtr)(int)k, IntPtr.Zero);
            if (!ctrlShift && k == Keys.Enter) PostMessage(term.Handle, 0x0102, (IntPtr)13, IntPtr.Zero);
        }
        var steps = new Queue<Action>(new Action[]
        {
            () => { _ws.ActiveView?.FocusSession(); Clipboard.SetText("echo PASTE-OK-42"); },
            () => Press(Keys.V, true),
            () => { SetKeyboardState(new byte[256]); Press(Keys.Enter, false); },
            () => { SetKeyboardState(new byte[256]); Clipboard.SetText("before"); _ws.ActiveView?.SelectAll(); log.Add("select all (direct)"); },
            () => Press(Keys.C, true),
            () =>
            {
                SetKeyboardState(new byte[256]);
                string clip = ""; try { clip = Clipboard.GetText(); } catch { }
                log.Add($"paste ok: {(_ws.ActiveView as TerminalView)?.ScreenText().Contains("PASTE-OK-42")}");
                log.Add($"copy ok: {clip.Contains("PASTE-OK-42")} (clipboard {clip.Length} chars)");
                try { if (!string.IsNullOrEmpty(saved)) Clipboard.SetText(saved); else Clipboard.Clear(); } catch { }
                File.WriteAllLines(Path.Combine(Store.Dir, "keytest.txt"), log);
            }
        });
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (_, _) => { if (steps.Count == 0) { t.Stop(); return; } try { steps.Dequeue()(); } catch (Exception ex) { log.Add("error: " + ex.Message); } };
        t.Start();
    }

    void OpenDemo()
    {
        var s = new SessionInfo { Protocol = Protocol.Local, Name = global::RemoteHub.L.T("Демо отрисовки"), IsTransient = true, LocalShell = "powershell.exe" };
        var v = new TerminalView(s);
        v.Shortcut += (_, k) => HandleShortcut(k);
        _ws.Add(v);
        v.ShowDemo();
        v.FocusSession();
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
        if (!v.CanOpenSftp) { MessageBox.Show(this, global::RemoteHub.L.T("SFTP доступен для SSH-сессий."), "SFTP"); return; }
        OpenSftp(v.Info, _ws.FindPane(v));
    }

    void DuplicateTab(SessionView v)
    {
        if (v == null) return;
        OpenSession(v.Info, _ws.FindPane(v));
    }

    public void ToggleLogFor(SessionView v)
    {
        if (!v.IsTerminal) { MessageBox.Show(this, global::RemoteHub.L.T("Лог доступен для терминальных сессий."), global::RemoteHub.L.T("Лог")); return; }
        if (v.IsLogging) { v.ToggleLog(null); UpdateStatus(); return; }
        var dir = string.IsNullOrEmpty(Store.Settings.LogFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RemoteHub Logs")
            : Store.Settings.LogFolder;
        Directory.CreateDirectory(dir);
        var name = string.Concat(v.Title.Split(Path.GetInvalidFileNameChars()));
        using var d = new SaveFileDialog { InitialDirectory = dir, FileName = $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}.log", Filter = global::RemoteHub.L.T("Лог|*.log;*.txt|Все файлы|*.*") };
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
            MessageBox.Show(this, global::RemoteHub.L.F("Закрыть активное подключение «{0}»?", v.Title), global::RemoteHub.L.T("Закрыть"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _ws.Close(v);
        _ws.ActiveView?.FocusSession();
    }

    /// <summary>Parses the quick-connect text and opens a session.</summary>
    IEnumerable<SessionView> SnippetTargets(bool all) => all ? _ws.AllViews : (_ws.ActiveView == null ? Array.Empty<SessionView>() : new[] { _ws.ActiveView });

    void ShowSnippets() => SnippetsDialog.ShowFor(this, () => _ws.ActiveView, () => _ws.AllViews);

    void ShowSnippetPalette() => QuickPalette.ShowSnippets(this, (sn, all) => SnippetRunner.Run(this, sn, SnippetTargets(all)), ShowSnippets);

    void ShowQuickSearch()
    {
        QuickPalette.Show(this,
            (si, sftp) => { if (sftp && si.Protocol is Protocol.SSH or Protocol.SFTP) OpenSftp(si, null); else OpenSession(si); },
            QuickConnect, EditSession);
    }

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
            var r = Importers.FromRdpFile(text); r.IsTransient = true; ReviewImported(new List<SessionInfo> { r }); OpenSession(r); return;
        }

        var m0 = Regex.Match(text, @"^(ssh|rdp|vnc|sftp|ftp|ftps|telnet|serial)\s+(.+)$", RegexOptions.IgnoreCase);
        if (m0.Success) text = m0.Groups[1].Value + "://" + m0.Groups[2].Value.Trim();
        var m = Regex.Match(text, @"^(?:(?<p>[a-z]+)://)?(?:(?<u>[^@\s]+)@)?(?<h>\[[^\]]+\]|[^:/\s]+)(?::(?<port>\d+))?(?<path>/\S*)?$", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            MessageBox.Show(this, global::RemoteHub.L.T("Не удалось разобрать адрес. Примеры:\n  192.168.1.10\n  root@server\n  ssh://admin@host:2222\n  rdp://DOMAIN\\user@10.0.0.5\n  vnc://host:5901\n  sftp://user@host/var/log\n  serial://COM3:115200"), global::RemoteHub.L.T("Быстрое подключение"));
            return;
        }
        // history is plain text in settings.json: never keep a "user:password@" password there
        var hist = text;
        if (m.Groups["u"].Success && m.Groups["u"].Value.Contains(':'))
        {
            var g = m.Groups["u"];
            hist = text[..g.Index] + g.Value[..g.Value.IndexOf(':')] + text[(g.Index + g.Length)..];
        }
        var proto = Protocol.SSH;
        if (m.Groups["p"].Success && !ProtocolInfo.TryParse(m.Groups["p"].Value, out proto))
        {
            MessageBox.Show(this, global::RemoteHub.L.T("Неизвестный протокол: ") + m.Groups["p"].Value, global::RemoteHub.L.T("Быстрое подключение")); return;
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
        if (like != null && !m.Groups["port"].Success) { OpenSession(like); _addrBox.Text = ""; Store.AddHistory(hist); return; }

        s2.Name = (string.IsNullOrEmpty(s2.Username) ? "" : s2.Username + "@") + (proto == Protocol.Serial ? s2.SerialPort : host);
        Store.AddHistory(hist);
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
        foreach (var v in _ws.AllViews.Where(v => v.Info == s))
        {
            v.Title = s.Name;
            if (v is TerminalView tv) tv.ApplyScheme();
        }
        RefreshAutocomplete();
        if (d.ConnectAfter) OpenSession(s);
    }

    void SaveTransient(SessionView v)
    {
        var s = v.Info;
        var name = Dialogs.Input(global::RemoteHub.L.T("Сохранить сессию"), global::RemoteHub.L.T("Имя сессии:"), false, s.Name);
        if (name == null) return;
        s.Name = name;
        s.IsTransient = false;
        if (!string.IsNullOrEmpty(s.RuntimePassword) && MessageBox.Show(this, global::RemoteHub.L.T("Сохранить и пароль?"), global::RemoteHub.L.T("Сохранить сессию"), MessageBoxButtons.YesNo) == DialogResult.Yes)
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
        m.Items.Add(v.State == ConnState.Connected ? global::RemoteHub.L.T("Переподключить") : global::RemoteHub.L.T("Подключить"), Icons.Tool(Icons.Refresh), (_, _) => v.Reconnect());
        m.Items.Add(global::RemoteHub.L.T("Отключить"), Icons.Tool(Icons.Stop), (_, _) => v.Disconnect()).Enabled = v.State is ConnState.Connected or ConnState.Connecting;
        m.Items.Add(global::RemoteHub.L.T("Дублировать вкладку"), Icons.Tool(Icons.Copy), (_, _) => DuplicateTab(v));
        if (v.CanOpenSftp) m.Items.Add(global::RemoteHub.L.T("Открыть SFTP"), Icons.ForProtocol(Protocol.SFTP), (_, _) => OpenSftpFor(v));
        if (v.IsTerminal) m.Items.Add(v.IsLogging ? global::RemoteHub.L.T("Остановить лог") : global::RemoteHub.L.T("Записывать лог…"), Icons.Tool(Icons.Record), (_, _) => ToggleLogFor(v));
        if (v is RdpView rv) m.Items.Add(global::RemoteHub.L.T("Полный экран RDP"), Icons.Tool(Icons.FullScreen), (_, _) => rv.ToggleFullScreen());
        if (v is VncView vv)
        {
            m.Items.Add("Ctrl+Alt+Del", Icons.Tool(Icons.Keyboard), (_, _) => vv.SendCtrlAltDel());
            m.Items.Add(global::RemoteHub.L.T("Отправить буфер обмена"), Icons.Tool(Icons.Paste), (_, _) => vv.Paste());
            m.Items.Add(new ToolStripMenuItem(global::RemoteHub.L.T("Масштабировать"), null, (_, _) => vv.ScaleToFit = !vv.ScaleToFit) { Checked = vv.ScaleToFit });
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(global::RemoteHub.L.T("Свойства сессии…"), Icons.Tool(Icons.Settings), (_, _) => EditSession(v.Info));
        if (v.Info.IsTransient && v.Info.Protocol != Protocol.Local) m.Items.Add(global::RemoteHub.L.T("Сохранить как сессию…"), Icons.Tool(Icons.Save), (_, _) => SaveTransient(v));
        m.Items.Add(global::RemoteHub.L.T("Переименовать вкладку…"), Icons.Tool(Icons.Rename), (_, _) => { var n = Dialogs.Input(global::RemoteHub.L.T("Вкладка"), global::RemoteHub.L.T("Заголовок:"), false, v.Title); if (!string.IsNullOrWhiteSpace(n)) v.Title = n; });
        if (_ws.PaneCount > 1)
        {
            var mv = new ToolStripMenuItem(global::RemoteHub.L.T("Переместить в панель"));
            foreach (var p in _ws.Panes)
            {
                var target = p;
                mv.DropDownItems.Add(new ToolStripMenuItem(global::RemoteHub.L.F("Панель {0}", p.Index + 1), null, (_, _) => _ws.MoveTab(v, target)) { Enabled = target != pane });
            }
            m.Items.Add(mv);
        }
        // like dragging the tab to a side of its pane
        var split = new ToolStripMenuItem(global::RemoteHub.L.T("Открыть в новой панели"), Icons.LayoutPreset(PaneLayout.Cols2));
        foreach (var (zone, text) in new[] { (DockZone.Right, global::RemoteHub.L.T("Справа")), (DockZone.Bottom, global::RemoteHub.L.T("Снизу")), (DockZone.Left, global::RemoteHub.L.T("Слева")), (DockZone.Top, global::RemoteHub.L.T("Сверху")) })
            split.DropDownItems.Add(text, null, (_, _) => _ws.SplitWith(v, zone));
        split.Enabled = pane.Tabs.Count > 1;
        if (!split.Enabled) split.ToolTipText = global::RemoteHub.L.T("В панели одна вкладка — перетащите её к краю другой панели");
        m.Items.Add(split);
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(global::RemoteHub.L.T("Закрыть"), Icons.Tool(Icons.Close), (_, _) => CloseTab(v));
        m.Items.Add(global::RemoteHub.L.T("Закрыть другие в панели"), null, (_, _) => { foreach (var x in pane.Tabs.Where(x => x != v).ToList()) _ws.Close(x); });
        m.Items.Add(global::RemoteHub.L.T("Закрыть все в панели"), null, (_, _) => { foreach (var x in pane.Tabs.ToList()) _ws.Close(x); });
        Theme.ApplyMenu(m);
        Theme.ShowMenu(m, at);
    }

    void ShowNewTabMenu(TabPane pane, Point at)
    {
        var m = new ContextMenuStrip();
        m.Items.Add("PowerShell", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("powershell.exe", pane));
        m.Items.Add("CMD", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("cmd.exe", pane));
        if (ExistsOnPath("pwsh.exe")) m.Items.Add("PowerShell 7", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("pwsh.exe", pane));
        if (File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe"))) m.Items.Add("WSL", Icons.Tool(Icons.Terminal), (_, _) => OpenLocal("wsl.exe", pane));
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add(global::RemoteHub.L.T("Новая сессия…"), Icons.Tool(Icons.Add), (_, _) => NewSession(_tree.SelectedFolder()));
        var recent = Store.Root.AllSessions().Where(s => s.LastConnected != null).OrderByDescending(s => s.LastConnected).Take(10).ToList();
        if (recent.Count > 0)
        {
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripLabel(global::RemoteHub.L.T("Недавние")) { ForeColor = Theme.TextDim });
            foreach (var s in recent) m.Items.Add(s.Name, Icons.ForProtocol(s.Protocol), (_, _) => OpenSession(s, pane));
        }
        Theme.ApplyMenu(m);
        Theme.ShowMenu(m, at);
    }

    /// <summary>Menu item shown only when <paramref name="show"/> (e.g. the program is installed).</summary>
    static ToolStripItem OnlyIf(ToolStripItem item, bool show) { item.Available = show; return item; }

    static bool ExistsOnPath(string exe) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Any(p => { try { return File.Exists(Path.Combine(p.Trim(), exe)); } catch { return false; } });

    // ================================================================== shortcuts

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (AppLock.IsLocked) return false;      // no hotkeys or menu shortcuts behind the lock screen
        var act = Hotkeys.Find(keyData);
        if (act != null)
        {
            // in text fields (address bar, search, rename) keep standard copy/paste/find behaviour
            if (act.Id is "copy" or "paste" or "find" && FocusedControl() is TextBoxBase or ComboBox) return base.ProcessCmdKey(ref msg, keyData);
            act.Run?.Invoke();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    Control FocusedControl()
    {
        Control c = this;
        while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl;
        return c;
    }

    /// <summary>Legacy entry used by views that raise shortcut names (e.g. "Ctrl+Shift+W").</summary>
    public bool HandleShortcut(string k)
    {
        var act = Hotkeys.Find(Hotkeys.Parse(k));
        if (act == null) return false;
        act.Run?.Invoke();
        return true;
    }

    // ================================================================== import / export / options

    /// <summary>Offers to decrypt Xshell passwords. Returns null if the user cancelled the whole import.</summary>
    XshellSecret AskXshellMaster()
    {
        var r = MessageBox.Show(this,
            global::RemoteHub.L.T("Перенести и пароли сессий Xshell?\n\n") +
            global::RemoteHub.L.T("Да — ввести мастер-пароль Xshell, пароли расшифруются и сохранятся (зашифрованными Windows DPAPI).\n") +
            global::RemoteHub.L.T("Нет — импортировать без паролей.\n\n") +
            global::RemoteHub.L.T("Работает только если в Xshell включён мастер-пароль. Пароли без мастер-пароля привязаны к учётной записи Windows того ПК и не переносятся."),
            global::RemoteHub.L.T("Импорт Xshell"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) return null;
        if (r == DialogResult.No) return XshellSecret.FromMaster(null);
        var pr = Dialogs.Password(global::RemoteHub.L.T("Мастер-пароль Xshell (нигде не сохраняется)"), false);
        if (pr == null) return XshellSecret.FromMaster(null);
        return XshellSecret.FromMaster(pr.Value.password);
    }

    /// <summary>Saves the auth profiles the last Xshell session import linked sessions to.</summary>
    void SaveImportedProfiles()
    {
        foreach (var ip in Importers.LastProfiles)
        {
            try { ProfileEngine.Save(ip.Profile, ip.Password ?? ip.Profile.EffectivePassword() ?? "", this); }
            catch (Exception ex) { MessageBox.Show(this, global::RemoteHub.L.F("Профиль «{0}»: {1}", ip.Profile.Name, ex.Message), global::RemoteHub.L.T("Импорт")); }
        }
        if (Importers.LastProfiles.Count > 0) Store.SaveProfiles();
    }

    static string PwNote(Core.FolderNode f, XshellSecret s)
    {
        if (s == null) return "";
        int withPwd = f.AllSessions().Count(x => !string.IsNullOrEmpty(x.PasswordEnc));
        var prof = Importers.CredApplied > 0
            ? global::RemoteHub.L.F("\n\nСессий привязано к профилям авторизации: {0} (профилей: {1}). Пароль берётся из профиля — Инструменты → Профили авторизации.", Importers.CredApplied, Importers.LastProfiles.Count)
            : "";
        if (withPwd > 0 || prof.Length > 0)
            return (withPwd > 0 ? global::RemoteHub.L.F("\n\nСвоих паролей у сессий перенесено: {0}. Сохранены зашифрованными Windows DPAPI.", withPwd) : "") + prof;
        if (s.Decrypted == 0 && s.Failed == 0)
            return global::RemoteHub.L.T("\n\nПароли не переносились (мастер-пароль не вводился). Их спросит окно входа при первом подключении.");
        return global::RemoteHub.L.T("\n\nПароли расшифровать не удалось: неверный мастер-пароль или другой формат файлов. ") +
               global::RemoteHub.L.T("Их спросит окно входа при первом подключении, или привяжите сессии к Bitwarden.");
    }

    void ImportXshell()
    {
        using var d = new FolderBrowserDialog { Description = global::RemoteHub.L.T("Папка Xshell/Xftp — можно указать корень (там, где есть Sessions и Common\\Credential)"), SelectedPath = Importers.DefaultXshellDir(), UseDescriptionForTitle = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var secret = AskXshellMaster();
        if (secret == null) return;
        var f = Importers.FromXshell(d.SelectedPath, secret);
        SaveImportedProfiles();
        AddImported(f, PwNote(f, secret));
    }

    void ImportXshellArchive()
    {
        using var d = new OpenFileDialog
        {
            Title = global::RemoteHub.L.T("Файл экспорта Xshell / Xftp"),
            Filter = global::RemoteHub.L.T("Экспорт Xshell/Xftp (*.xts;*.zip)|*.xts;*.zip|Все файлы|*.*")
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var secret = AskXshellMaster();
        if (secret == null) return;
        try { var f = Importers.FromXshellArchive(d.FileName, secret); SaveImportedProfiles(); AddImported(f, PwNote(f, secret)); }
        catch (Exception ex) { MessageBox.Show(this, global::RemoteHub.L.T("Не удалось прочитать файл экспорта: ") + ex.Message, global::RemoteHub.L.T("Импорт")); }
    }

    void ImportXshellFiles()
    {
        using var d = new OpenFileDialog
        {
            Title = global::RemoteHub.L.T("Файлы сессий Xshell / Xftp"), Multiselect = true, InitialDirectory = Importers.DefaultXshellDir(),
            Filter = global::RemoteHub.L.T("Сессии Xshell/Xftp (*.xsh;*.xfp)|*.xsh;*.xfp|Все файлы|*.*")
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var secret = AskXshellMaster();
        if (secret == null) return;
        var f = Importers.FromXshellFiles(d.FileNames, secret);
        SaveImportedProfiles();
        AddImported(f, PwNote(f, secret));
    }

    /// <summary>
    /// Imports only credentials from Xshell: auth profiles (Common\Credential\*.xcrf) → RemoteHub profiles,
    /// sessions linked to them, inline session passwords → matching RemoteHub sessions. Sessions are not duplicated.
    /// </summary>
    void ImportXshellPasswords()
    {
        using var d = new FolderBrowserDialog
        {
            Description = global::RemoteHub.L.T("Корневая папка Xshell — та, где лежат Common\\Credential (профили авторизации) и Xshell\\Sessions"),
            SelectedPath = Importers.DefaultXshellDir(), UseDescriptionForTitle = true
        };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var pr = Dialogs.Password(global::RemoteHub.L.T("Мастер-пароль Xshell (нигде не сохраняется)"), false);
        if (pr == null) return;
        var secret = XshellSecret.FromMaster(pr.Value.password);

        Importers.XshellPasswordImport r;
        try
        {
            Cursor = Cursors.WaitCursor;
            r = Importers.ImportXshellPasswords(d.SelectedPath, secret, Store.Root.AllSessions());
        }
        catch (Exception ex) { MessageBox.Show(this, global::RemoteHub.L.T("Не удалось прочитать папку Xshell: ") + ex.Message, global::RemoteHub.L.T("Импорт паролей")); return; }
        finally { Cursor = Cursors.Default; }

        if (r.CredFiles == 0 && r.XshellSessions == 0)
        {
            MessageBox.Show(this, global::RemoteHub.L.T("В папке нет ни профилей авторизации (Common\\Credential\\*.xcrf), ни сессий Xshell (*.xsh).\n\nУкажите корневую папку Xshell."), global::RemoteHub.L.T("Импорт паролей"));
            return;
        }
        if (secret.Decrypted == 0 && secret.Failed > 0)
        {
            var ans = MessageBox.Show(this,
                global::RemoteHub.L.F("Ни один пароль не расшифровался (зашифрованных: {0}).\n\n", secret.Failed) +
                global::RemoteHub.L.T("Возможные причины: неверный мастер-пароль, или пароли сохранены без мастер-пароля под другой учётной записью Windows.\n\n") +
                global::RemoteHub.L.T("Всё равно перенести профили (логины, домены, теги) и привязать сессии — без паролей?"),
                global::RemoteHub.L.T("Импорт паролей"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (ans != DialogResult.Yes) return;
        }

        int added = 0, updated = 0;
        foreach (var (p, pwd, isNew) in r.Profiles)
        {
            try { ProfileEngine.Save(p, pwd ?? p.EffectivePassword() ?? "", this); }
            catch (Exception ex) { MessageBox.Show(this, global::RemoteHub.L.F("Профиль «{0}»: {1}", p.Name, ex.Message), global::RemoteHub.L.T("Импорт паролей")); }
            if (isNew) added++; else updated++;
        }
        Store.SaveProfiles();
        Store.SaveSessions();
        _tree.Reload(null);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(global::RemoteHub.L.F("Профили авторизации: новых {0}, обновлено {1}.", added, updated));
        sb.AppendLine(global::RemoteHub.L.F("Сессий привязано к профилям: {0}.", r.SessionsLinked));
        sb.AppendLine(global::RemoteHub.L.F("Сессиям перенесены пароли из Xshell: {0}.", r.SessionsPasswords));
        if (r.SessionsRepaired > 0) sb.AppendLine(global::RemoteHub.L.F("Исправлено зашифрованных логинов в сессиях: {0}.", r.SessionsRepaired));
        if (r.Undecrypted > 0) sb.AppendLine(global::RemoteHub.L.F("Не расшифровалось паролей профилей: {0}.", r.Undecrypted));
        if (r.Unmatched > 0) sb.AppendLine(global::RemoteHub.L.F("\nСессий Xshell без пары в RemoteHub: {0} — сначала импортируйте сами сессии (Импорт → Xshell), потом повторите.", r.Unmatched));
        sb.AppendLine(global::RemoteHub.L.T("\nХосты сессий, которые в Xshell пользуются профилем, добавлены в его теги. Профили — Инструменты → Профили авторизации."));
        MessageBox.Show(this, sb.ToString(), global::RemoteHub.L.T("Импорт паролей Xshell"));
    }

    void ImportPutty() => AddImported(Importers.FromPutty());

    void ImportForeign(string filter, string dir, Func<string, FolderNode> read)
    {
        using var d = new OpenFileDialog { Filter = filter };
        if (dir != null && Directory.Exists(dir)) d.InitialDirectory = dir;
        else if (dir != null && File.Exists(dir)) { d.InitialDirectory = Path.GetDirectoryName(dir); d.FileName = Path.GetFileName(dir); }
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try { AddImported(read(d.FileName)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, global::RemoteHub.L.T("Импорт")); }
    }

    void ImportMoba() => ImportForeign("MobaXterm|MobaXterm.ini;*.mxtsessions;*.ini|*.*|*.*", ForeignImport.DefaultMobaDir(), ForeignImport.FromMobaXterm);
    void ImportMremote() => ImportForeign("mRemoteNG|*.xml", ForeignImport.DefaultMremoteFile(), ForeignImport.FromMremoteNG);
    void ImportRdcMan() => ImportForeign("RDCMan|*.rdg", null, ForeignImport.FromRdcMan);

    void ImportSecureCrt()
    {
        using var d = new FolderBrowserDialog { Description = global::RemoteHub.L.T("Папка Sessions из настроек SecureCRT"), UseDescriptionForTitle = true };
        var def = ForeignImport.DefaultSecureCrtDir();
        if (def != null) d.SelectedPath = def;
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try { AddImported(ForeignImport.FromSecureCrt(d.SelectedPath)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, global::RemoteHub.L.T("Импорт")); }
    }

    void ImportRdp()
    {
        using var d = new OpenFileDialog { Filter = "RDP|*.rdp", Multiselect = true };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var f = new FolderNode { Name = global::RemoteHub.L.T("RDP-файлы") };
        foreach (var file in d.FileNames) try { f.Sessions.Add(Importers.FromRdpFile(file)); } catch { }
        AddImported(f);
    }

    void ImportJson()
    {
        using var d = new OpenFileDialog { Filter = "JSON|*.json" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        try { AddImported(Importers.ImportJson(d.FileName)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, global::RemoteHub.L.T("Импорт")); }
    }

    void AddImported(FolderNode f, string note = "")
    {
        int n = f.AllSessions().Count();
        if (n == 0) { MessageBox.Show(this, global::RemoteHub.L.T("Сессии не найдены.") + (note.Length > 0 ? global::RemoteHub.L.T("\n\nПроверьте, что выбраны файлы .xsh/.xfp или экспорт .xts.") : ""), global::RemoteHub.L.T("Импорт")); return; }
        ReviewImported(f.AllSessions().ToList());
        Store.Root.Folders.Add(f);
        Store.SaveSessions();
        _tree.Reload(f);
        RefreshAutocomplete();
        var byProto = string.Join(", ", f.AllSessions().GroupBy(x => x.Protocol).Select(g => $"{g.Key}: {g.Count()}"));
        MessageBox.Show(this, global::RemoteHub.L.F("Импортировано сессий: {0} ({1})\nПапка: {2}{3}", n, byProto, f.Name, note), global::RemoteHub.L.T("Импорт"));
    }

    /// <summary>
    /// A session file from someone else can run commands, pull a password from Bitwarden or open this PC's disks to
    /// a server. Such settings are listed; Enter / Esc removes them, keeping them takes an explicit click.
    /// </summary>
    void ReviewImported(List<SessionInfo> list)
    {
        var found = list.Select(s => (s, r: Importers.Risks(s))).Where(x => x.r.Count > 0).ToList();
        if (found.Count == 0) return;
        var lines = new List<string>();
        foreach (var (s, r) in found.Take(12))
        {
            lines.Add($"• {s.Name} ({s.Protocol} {s.Host}):");
            foreach (var x in r) lines.Add("     — " + x);
        }
        if (found.Count > 12) lines.Add(global::RemoteHub.L.F("… и ещё сессий: {0}", found.Count - 12));
        bool keep = Dialogs.Confirm(global::RemoteHub.L.T("Импорт — проверьте настройки"),
            global::RemoteHub.L.T("В импортируемых сессиях есть настройки, которыми можно навредить, если файл не ваш:\n\n") + string.Join("\n", lines) +
            global::RemoteHub.L.T("\n\nЕсли файл получен от кого-то или скачан — уберите их. Если это ваш собственный экспорт — можно оставить."),
            global::RemoteHub.L.T("Оставить как есть"), global::RemoteHub.L.T("Убрать опасное"), defaultNo: true);
        if (!keep) foreach (var (s, _) in found) Importers.Neutralize(s);
    }

    void ExportJson(bool withPasswords)
    {
        using var d = new SaveFileDialog { Filter = "JSON|*.json", FileName = $"remotehub-sessions-{DateTime.Now:yyyyMMdd}.json" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        Importers.ExportJson(d.FileName, Store.Root, withPasswords);
    }

    void VaultType(bool enter)
    {
        if (_ws.ActiveView is TerminalView tv) tv.TypeVaultPassword(enter);
        else VaultCopy(); // RDP/VNC/files: clipboard is the way in (RDP shares the clipboard)
    }

    void VaultCopy()
    {
        if (_ws.ActiveView is TerminalView tv) { tv.CopyVaultPassword(); return; }
        var it = VaultActions.PickPassword(_ws.ActiveView?.Info, this);
        if (it == null) return;
        VaultActions.CopySecret(it.Password);
        _sl["extra"].Text = global::RemoteHub.L.F("Пароль «{0}» в буфере обмена (очистится через 30 с)", it.Name);
    }

    void ShowProfiles()
    {
        while (true)
        {
            DialogResult r;
            using (var d = new ProfilesDialog()) r = d.ShowDialog(this);
            if (r != DialogResult.Retry) break;   // "Import from Xshell" button: run the import, then reopen
            ImportXshellPasswords();
        }
    }

    void SyncProfiles()
    {
        try
        {
            Cursor = Cursors.WaitCursor;
            var msg = ProfileEngine.SyncNow(this);
            Cursor = Cursors.Default;
            MessageBox.Show(this, msg, global::RemoteHub.L.T("Синхронизация профилей"));
        }
        catch (OperationCanceledException) { Cursor = Cursors.Default; }
        catch (Exception ex) { Cursor = Cursors.Default; MessageBox.Show(this, ex.Message, global::RemoteHub.L.T("Синхронизация профилей")); }
    }

    void ShowAgentKeys()
    {
        if (!SshAgent.Available) { MessageBox.Show(this, global::RemoteHub.L.T("SSH-агент не запущен.\nВключите SSH-агент в Bitwarden Desktop (Настройки → SSH-агент) или службу OpenSSH Authentication Agent."), global::RemoteHub.L.T("SSH-агент")); return; }
        try
        {
            var ids = SshAgent.List();
            MessageBox.Show(this, ids.Count == 0 ? global::RemoteHub.L.T("В агенте нет ключей.") : string.Join("\n", ids.Select(i => $"{i.KeyType}  {i.Comment}")), global::RemoteHub.L.F("Ключи SSH-агента ({0})", ids.Count));
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, global::RemoteHub.L.T("SSH-агент")); }
    }

    void ClearKnownHosts()
    {
        var n = Store.Settings.KnownHosts.Count;
        if (MessageBox.Show(this, global::RemoteHub.L.F("Удалить {0} сохранённых ключей серверов? При следующем подключении ключ будет запрошен заново.", n), global::RemoteHub.L.T("Ключи хостов"), MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        Store.Settings.KnownHosts.Clear();
        Store.SaveSettings();
    }

    void ShowOptions()
    {
        var s = Store.Settings;
        using var f = new Form
        {
            Text = global::RemoteHub.L.T("Параметры"), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(500, 462), Font = Font, AutoScaleMode = AutoScaleMode.Dpi
        };
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(14) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        T Add<T>(string label, T c) where T : Control { t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 0, 7) }); c.Anchor = AnchorStyles.Left | AnchorStyles.Right; t.Controls.Add(c); return c; }
        var theme = Add(global::RemoteHub.L.T("Тема:"), new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        theme.Items.AddRange(new object[] { "Light", "Dark" }); theme.SelectedItem = Theme.Dark ? "Dark" : "Light";
        var font = Add(global::RemoteHub.L.T("Шрифт терминала:"), new ComboBox { Text = s.FontFamily });
        font.Items.AddRange(new object[] { "Consolas", "Cascadia Mono", "Cascadia Code", "Courier New", "Lucida Console", "JetBrains Mono", "Fira Code" });
        font.Text = s.FontFamily;
        var size = Add(global::RemoteHub.L.T("Размер шрифта:"), new NumericUpDown { Minimum = 6, Maximum = 48, Value = Math.Clamp(s.FontSize, 6, 48) });
        var scheme = Add(global::RemoteHub.L.T("Цветовая схема:"), new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        scheme.Items.AddRange(new object[] { "Xshell", "Dark", "Light", "Solarized", "Monokai", "Green" }); scheme.SelectedItem = s.ColorScheme;
        if (scheme.SelectedIndex < 0) scheme.SelectedIndex = 0;
        var rend = Add(global::RemoteHub.L.T("Отрисовка терминала:"), new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList });
        rend.Items.AddRange(new object[] { "DirectWrite", "GDI" }); rend.SelectedItem = s.Renderer == "GDI" ? "GDI" : "DirectWrite";
        var lig = new CheckBox { Text = global::RemoteHub.L.T("Лигатуры шрифта (Cascadia Code, Fira Code, JetBrains Mono)"), Checked = s.Ligatures, AutoSize = true };
        t.Controls.Add(lig); t.SetColumnSpan(lig, 2);
        var bwPath = Add("Bitwarden CLI (bw):", new TextBox { Text = s.BitwardenCli, PlaceholderText = Bitwarden.FindCli() ?? global::RemoteHub.L.T("не найден — winget install Bitwarden.CLI") });
        var bwServer = Add(global::RemoteHub.L.T("Сервер Bitwarden:"), new TextBox { Text = s.BitwardenServer, PlaceholderText = global::RemoteHub.L.T("пусто = bitwarden.com; свой: https://vault.example.ru") });
        var bwLock = Add(global::RemoteHub.L.T("Блокировать Bitwarden через (мин):"), new NumericUpDown { Minimum = 1, Maximum = 600, Value = Math.Clamp(s.BitwardenLockMinutes, 1, 600) });
        var right = new CheckBox { Text = global::RemoteHub.L.T("Список сессий справа"), Checked = s.TreeOnRight, AutoSize = true };
        t.Controls.Add(right); t.SetColumnSpan(right, 2);
        var confirm = new CheckBox { Text = global::RemoteHub.L.T("Спрашивать при закрытии активных подключений"), Checked = s.ConfirmCloseConnected, AutoSize = true };
        t.Controls.Add(confirm); t.SetColumnSpan(confirm, 2);
        var note = new Label { Text = global::RemoteHub.L.T("Шрифт применяется к новым вкладкам, цветовая схема — сразу."), AutoSize = true, ForeColor = Theme.TextDim };
        t.Controls.Add(note); t.SetColumnSpan(note, 2);
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(90, 28), Location = new Point(300, 424) };
        var cancel = new Button { Text = global::RemoteHub.L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(90, 28), Location = new Point(398, 424) };
        f.Controls.Add(t); f.Controls.Add(ok); f.Controls.Add(cancel);
        f.AcceptButton = ok; f.CancelButton = cancel;
        Theme.Apply(f);
        if (f.ShowDialog(this) != DialogResult.OK) return;
        s.FontFamily = font.Text; s.FontSize = (int)size.Value; s.ColorScheme = scheme.Text; s.ConfirmCloseConnected = confirm.Checked;
        s.Renderer = rend.Text; s.Ligatures = lig.Checked;
        s.BitwardenCli = bwPath.Text.Trim(); s.BitwardenLockMinutes = (int)bwLock.Value;
        if (!string.Equals(s.BitwardenServer, bwServer.Text.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            s.BitwardenServer = bwServer.Text.Trim();
            MessageBox.Show(this, global::RemoteHub.L.T("Новый сервер Bitwarden применится при следующем входе: Инструменты → Bitwarden → Войти."), "Bitwarden");
        }
        if (s.TreeOnRight != right.Checked) { s.TreeOnRight = right.Checked; ArrangeSplit(); }
        Store.SaveSettings();
        foreach (var tv in _ws.AllViews.OfType<TerminalView>()) tv.ApplyScheme();   // scheme applies to open tabs too
        if ((theme.Text == "Dark") != Theme.Dark) SetTheme(theme.Text);
        SyncViewMenu();
    }

    void ShowShortcuts()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var g in Hotkeys.Actions.GroupBy(x => x.Group))
        {
            var lines = g.Where(x => Hotkeys.Effective(x.Id).Length > 0 && !x.Id.StartsWith("tab_")).Select(x => $"{Hotkeys.Effective(x.Id)} — {x.Title}").ToList();
            if (g.Key == global::RemoteHub.L.T("Вкладки и окно")) lines.Add(global::RemoteHub.L.F("{0} … {1} — вкладка по номеру", Hotkeys.Effective("tab_1"), Hotkeys.Effective("tab_9")));
            if (lines.Count == 0) continue;
            sb.AppendLine(g.Key + ":"); foreach (var l in lines) sb.AppendLine("  " + l); sb.AppendLine();
        }
        sb.AppendLine(global::RemoteHub.L.T("В терминале: Ctrl+Insert / Shift+Insert — копировать/вставить, Ctrl+= / Ctrl+- — шрифт, Shift+PgUp/PgDn — история, Ctrl+клик — ссылка."));
        sb.AppendLine(global::RemoteHub.L.T("Изменить сочетания: Инструменты → Горячие клавиши."));
        MessageBox.Show(this, sb.ToString(), global::RemoteHub.L.T("Горячие клавиши"));
    }

    void ShowAddressHelp() => MessageBox.Show(this,
        global::RemoteHub.L.T("Введите в адресной строке и нажмите Enter:\n\n") +
        global::RemoteHub.L.T("  192.168.1.10                 → SSH (порт 22)\n  root@server                  → SSH под root\n  ssh://admin@host:2222\n") +
        "  rdp://DOMAIN\\user@10.0.0.5\n  vnc://host:5901\n  sftp://user@host/var/log\n  ftp://user@host  /  ftps://…\n" +
        global::RemoteHub.L.T("  telnet://switch\n  serial://COM3:115200\n  cmd, powershell, pwsh, wsl     → локальная консоль\n  Имя сохранённой сессии\n\n") +
        global::RemoteHub.L.T("Также можно писать «rdp host» вместо «rdp://host»."), global::RemoteHub.L.T("Адресная строка"));

    // ================================================================== lifetime

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        var active = _ws.AllViews.Count(v => v.State == ConnState.Connected);
        if (active > 0 && Store.Settings.ConfirmCloseConnected && e.CloseReason == CloseReason.UserClosing &&
            MessageBox.Show(this, global::RemoteHub.L.F("Активных подключений: {0}. Закрыть программу?", active), "RemoteHub", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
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
        VaultActions.ClearPending();
        base.OnFormClosing(e);
    }
}
