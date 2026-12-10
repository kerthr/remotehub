using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Search-and-pick window for Bitwarden logins and SSH keys.</summary>
public sealed class VaultPickerForm : Form
{
    readonly TextBox _search;
    readonly ListView _list;
    readonly TreeView _tree;
    readonly Button _refresh;
    List<VaultItem> _all = new();
    Dictionary<string, string> _folders = new();
    readonly SessionInfo _session;
    public VaultItem Selected { get; private set; }

    VaultPickerForm(string initialFilter, SessionInfo session = null)
    {
        _session = session;
        Text = global::RemoteHub.L.T("Bitwarden — выбор записи");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(860, 460);
        MinimumSize = new Size(600, 320);

        var top = new Panel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 6, 8, 4) };
        _search = new TextBox { Dock = DockStyle.Fill, PlaceholderText = global::RemoteHub.L.T("Поиск: имя, логин, адрес…"), Text = initialFilter ?? "" };
        var refresh = new Button { Text = global::RemoteHub.L.T("Обновить"), Dock = DockStyle.Right, Width = 90 };
        refresh.Click += (_, _) => Load_(true);
        _refresh = refresh;
        var tagsHelp = new Button { Text = global::RemoteHub.L.T("Теги…"), Dock = DockStyle.Right, Width = 70 };
        tagsHelp.Click += (_, _) => TagsHelpForm.Show(this, _session);
        top.Controls.Add(_search); top.Controls.Add(tagsHelp); top.Controls.Add(refresh);

        _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
        _list.Columns.Add(global::RemoteHub.L.T("Название"), 200); _list.Columns.Add(global::RemoteHub.L.T("Логин"), 140); _list.Columns.Add(global::RemoteHub.L.T("Адрес"), 200); _list.Columns.Add(global::RemoteHub.L.T("Тип"), 70);
        _list.SmallImageList = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        _list.SmallImageList.Images.Add("login", Icons.Glyph(Icons.People, Color.FromArgb(23, 93, 220)));
        _list.SmallImageList.Images.Add("key", Icons.Glyph(Icons.Lock, Color.FromArgb(46, 160, 67)));
        _list.DoubleClick += (_, _) => Accept();

        // folders as a tree, like the session tree in the main window
        _tree = new TreeView
        {
            Dock = DockStyle.Fill, HideSelection = false, ShowLines = true, ShowRootLines = true, ItemHeight = 20,
            ImageList = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit },
        };
        _tree.ImageList.Images.Add("folder", Icons.FolderIcon());
        _tree.ImageList.Images.Add("all", Icons.Glyph(Icons.Lock, Color.FromArgb(23, 93, 220)));
        _tree.ImageList.Images.Add("match", Icons.Glyph(Icons.Link, Color.FromArgb(46, 160, 67)));
        _tree.ImageList.Images.Add("none", Icons.Glyph(Icons.Document, Color.Gray));
        _tree.AfterSelect += (_, _) => { if (!_filling) Fill(); };
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 5 };
        split.Panel1.Controls.Add(_tree);
        split.Panel2.Controls.Add(_list);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = global::RemoteHub.L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
        var ok = new Button { Text = global::RemoteHub.L.T("Выбрать"), Size = new Size(90, 28) };
        ok.Click += (_, _) => Accept();
        bottom.Controls.Add(cancel); bottom.Controls.Add(ok);
        CancelButton = cancel;

        Controls.Add(split); Controls.Add(bottom); Controls.Add(top);
        Load += (_, _) => { try { split.SplitterDistance = LogicalToDeviceUnits(220); } catch { } };
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Down && _list.Items.Count > 0) { _list.Focus(); _list.Items[0].Selected = true; e.Handled = true; }
            if (e.KeyCode == Keys.Enter) { if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true; Accept(); e.SuppressKeyPress = true; }
        };
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { Accept(); e.SuppressKeyPress = true; } };
        Theme.Apply(this);
        Shown += (_, _) => { if (!_demo) Load_(false); _search.Focus(); _search.SelectAll(); };
    }

    /// <summary>
    /// The window opens at once: what is already read is shown straight away, otherwise a "loading" line while
    /// bw works in the background (each bw call takes seconds).
    /// </summary>
    async void Load_(bool refresh)
    {
        if (!refresh)
        {
            var (ci, cf) = Bitwarden.Cached();
            if (ci != null && cf != null) { Show_(ci, cf); return; }
        }
        _refresh.Enabled = false;
        UseWaitCursor = true;
        _list.Items.Clear();
        _list.Items.Add(new ListViewItem(global::RemoteHub.L.T("Загрузка из Bitwarden…")) { ForeColor = SystemColors.GrayText });
        try
        {
            var session = _session;
            var (items, folders) = await Task.Run(async () =>
            {
                if (refresh) await Bitwarden.Reload();
                // items and folders side by side; without folders the list still works
                var f = Task.Run(() => { try { return Bitwarden.Folders(); } catch { return new Dictionary<string, string>(); } });
                var i = Bitwarden.Items();
                return (i, await f);
            });
            if (IsDisposed) return;
            Show_(items, folders);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _list.Items.Clear();
            MessageBox.Show(this, ex.Message, "Bitwarden");
        }
        finally
        {
            if (!IsDisposed) { _refresh.Enabled = true; UseWaitCursor = false; }
        }
    }

    void Show_(List<VaultItem> items, Dictionary<string, string> folders)
    {
        _all = _session != null ? Bitwarden.Ranked(_session, items) : items.OrderBy(i => i.Name).ToList();
        _folders = folders ?? new();
        FillTree();
        Fill();
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        if (_list.Items.Count == 0 && _search.TextLength > 0) { _search.Text = ""; }
    }

    bool _filling, _demo = false;   // _demo is set only by the test hook

#if TESTHOOKS
    /// <summary>Test only: the picker with made-up folders and items, no vault needed.</summary>
    public static void Demo(IWin32Window owner)
    {
        using var f = new VaultPickerForm("") { _demo = true };
        f._folders = new() { ["a"] = "Работа", ["b"] = "Работа/Серверы", ["c"] = "Работа/Сеть", ["d"] = "Личное" };
        VaultItem I(string id, string name, string user, string folder, string uri, bool tagged = false, int type = 1)
        { var i = new VaultItem { Id = id, Name = name, User = user, FolderId = folder, Type = type, Tagged = tagged }; if (uri != null) i.Uris.Add(uri); return i; }
        f._all = new()
        {
            I("1", "web-01 deploy", "deploy", "b", "ssh://192.0.2.10", tagged: true),
            I("2", "db-01 postgres", "postgres", "b", "ssh://192.0.2.20"),
            I("3", "core-switch", "admin", "c", "telnet://198.51.100.1"),
            I("4", "Wi-Fi office", "", "c", null),
            I("5", "Mail", "me@example.com", "d", "https://mail.example.com"),
            I("6", "deploy key", "", "a", null, type: 5),
            I("7", "Old router", "root", null, "ssh://203.0.113.1"),
        };
        f.FillTree(); f.Fill();
        f.ShowDialog(owner);
    }
#endif
    const string AllKey = "*all", MatchKey = "*match", NoneKey = "*none";

    /// <summary>The folder path of an item ("Work/Servers"), or null when it is in no folder.</summary>
    string PathOf(VaultItem i) => i.FolderId != null && _folders.TryGetValue(i.FolderId, out var n) ? n : null;

    /// <summary>Builds the tree: all items, items matching the session, the folders (nested by "/"), no folder.</summary>
    void FillTree()
    {
        var keep = _tree.SelectedNode?.Name;
        _filling = true;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        TreeNode Node(TreeNodeCollection into, string key, string text, string image, int count)
        {
            var n = into.Add(key, $"{text} ({count})", image, image);
            return n;
        }
        Node(_tree.Nodes, AllKey, global::RemoteHub.L.T("Все записи"), "all", _all.Count);
        int tagged = _all.Count(i => i.Tagged);
        if (tagged > 0) Node(_tree.Nodes, MatchKey, global::RemoteHub.L.T("Подходящие ★"), "match", tagged);

        // folder paths, including parents that have no items of their own (e.g. "Work" for "Work/Servers")
        var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _folders.Values)
        {
            var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int k = 1; k <= parts.Length; k++) paths.Add(string.Join("/", parts.Take(k)));
        }
        var nodes = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            int cut = path.LastIndexOf('/');
            var parent = cut > 0 && nodes.TryGetValue(path[..cut], out var pn) ? pn.Nodes : _tree.Nodes;
            int count = _all.Count(i => PathOf(i) is { } p && (p.Equals(path, StringComparison.OrdinalIgnoreCase) || p.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)));
            nodes[path] = Node(parent, "f:" + path, cut > 0 ? path[(cut + 1)..] : path, "folder", count);
        }
        int none = _all.Count(i => PathOf(i) == null);
        if (none > 0 && _folders.Count > 0) Node(_tree.Nodes, NoneKey, global::RemoteHub.L.T("Без папки"), "none", none);
        _tree.ExpandAll();
        var found = keep != null ? _tree.Nodes.Find(keep, true) : Array.Empty<TreeNode>();
        _tree.SelectedNode = found.Length > 0 ? found[0] : _tree.Nodes[0];
        _tree.EndUpdate();
        _filling = false;
    }

    /// <summary>Items of the folder selected in the tree (with its subfolders).</summary>
    bool InSelectedFolder(VaultItem i)
    {
        var key = _tree.SelectedNode?.Name ?? AllKey;
        if (key == AllKey) return true;
        if (key == MatchKey) return i.Tagged;
        var p = PathOf(i);
        if (key == NoneKey) return p == null;
        var path = key[2..];
        return p != null && (p.Equals(path, StringComparison.OrdinalIgnoreCase) || p.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
    }

    void Fill()
    {
        var q = _search.Text.Trim();
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var i in _all.Where(InSelectedFolder).Where(i => q.Length == 0
                     || (i.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                     || (i.User ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                     || i.Uris.Any(u => u.Contains(q, StringComparison.OrdinalIgnoreCase))
                     || (i.Notes ?? "").Contains(q, StringComparison.OrdinalIgnoreCase)
                     || i.Fields.Any(f => f.Contains(q, StringComparison.OrdinalIgnoreCase)))
                 .Take(500))
        {
            var li = new ListViewItem((i.Tagged ? "★ " : "") + (i.Name ?? ""), i.IsSshKey ? "key" : "login") { Tag = i };
            if (i.Tagged) li.Font = new Font(_list.Font, FontStyle.Bold);
            li.SubItems.Add(i.User ?? "");
            li.SubItems.Add(i.IsSshKey ? (i.Fingerprint ?? "") : string.Join(", ", i.Uris));
            li.SubItems.Add(i.IsSshKey ? global::RemoteHub.L.T("SSH-ключ") : global::RemoteHub.L.T("Логин"));
            _list.Items.Add(li);
        }
        _list.EndUpdate();
    }

    void Accept()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not VaultItem v) return;
        Selected = v;
        DialogResult = DialogResult.OK;
    }

    /// <summary>Pick for a session: items tagged "ssh-host…" / matching the address come first; no pre-filter.</summary>
    public static VaultItem Pick(IWin32Window owner, SessionInfo session)
    {
        if (!Bitwarden.EnsureUnlocked(owner)) return null;
        using var f = new VaultPickerForm("", session);
        return f.ShowDialog(owner) == DialogResult.OK ? f.Selected : null;
    }

    public static VaultItem Pick(IWin32Window owner, string filter)
    {
        if (!Bitwarden.EnsureUnlocked(owner)) return null;
        using var f = new VaultPickerForm(filter);
        return f.ShowDialog(owner) == DialogResult.OK ? f.Selected : null;
    }
}

/// <summary>
/// Our own Bitwarden sign-in window: server (cloud US/EU or self-hosted / Vaultwarden),
/// e-mail + master password with 2FA, or a personal API key. The console is only a fallback.
/// </summary>
public sealed class BitwardenLoginForm : Form
{
    readonly RadioButton _us, _eu, _own, _byPass, _byKey;
    readonly TextBox _url, _email, _pass, _code, _clientId, _secret, _pass2;
    readonly ComboBox _method;
    readonly Label _status, _error;
    readonly Panel _passPanel, _keyPanel;
    readonly Button _ok, _sendCode;
    readonly (string status, string email, string server) _st;
    readonly Action<string> _openConsole;

    BitwardenLoginForm((string status, string email, string server) st, string current, Action<string> openConsole)
    {
        _st = st; _openConsole = openConsole;
        Text = global::RemoteHub.L.T("Вход в Bitwarden");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(500, 560);

        int y = 12;
        Control Add(Control c, int x = 16, int w = 0) { c.Location = new Point(x, y); if (w > 0) c.Width = w; Controls.Add(c); return c; }
        void Next(int dy = 26) => y += dy;

        _status = (Label)Add(new Label { AutoSize = true, MaximumSize = new Size(470, 0), Text = st.status == "unauthenticated" ? global::RemoteHub.L.T("Вход в Bitwarden CLI не выполнен.") : global::RemoteHub.L.F("Сейчас: {0} на {1} ({2}).", st.email, (string.IsNullOrEmpty(st.server) ? "bitwarden.com" : st.server), (st.status == "unlocked" ? global::RemoteHub.L.T("разблокировано") : global::RemoteHub.L.T("заблокировано"))) });
        Next(28);
        Add(new Label { Text = global::RemoteHub.L.T("Сервер"), AutoSize = true, Font = new Font(Font, FontStyle.Bold) }); Next(22);
        _us = (RadioButton)Add(new RadioButton { Text = "Bitwarden Cloud (bitwarden.com)", AutoSize = true }); Next(22);
        _eu = (RadioButton)Add(new RadioButton { Text = "Bitwarden Cloud EU (bitwarden.eu)", AutoSize = true }); Next(22);
        _own = (RadioButton)Add(new RadioButton { Text = global::RemoteHub.L.T("Свой сервер (self-hosted / Vaultwarden):"), AutoSize = true }); Next(24);
        _url = (TextBox)Add(new TextBox { PlaceholderText = "https://vault.example.ru" }, 34, 450); Next(36);

        Add(new Label { Text = global::RemoteHub.L.T("Способ входа"), AutoSize = true, Font = new Font(Font, FontStyle.Bold) }); Next(22);
        var modeBox = new Panel { Location = new Point(16, y), Size = new Size(470, 24) };
        _byPass = new RadioButton { Text = global::RemoteHub.L.T("E-mail и мастер-пароль"), AutoSize = true, Location = new Point(0, 0), Checked = true };
        _byKey = new RadioButton { Text = global::RemoteHub.L.T("API-ключ (без 2FA)"), AutoSize = true, Location = new Point(220, 0) };
        modeBox.Controls.Add(_byPass); modeBox.Controls.Add(_byKey);
        Controls.Add(modeBox); Next(30);

        // --- e-mail + password + 2FA
        _passPanel = new Panel { Location = new Point(16, y), Size = new Size(470, 150) };
        Label L(Panel p, string t, int py) { var l = new Label { Text = t, AutoSize = true, Location = new Point(0, py + 3) }; p.Controls.Add(l); return l; }
        L(_passPanel, "E-mail:", 0);
        _email = new TextBox { Location = new Point(130, 0), Width = 340, Text = st.email ?? "" };
        L(_passPanel, global::RemoteHub.L.T("Мастер-пароль:"), 30);
        _pass = new TextBox { Location = new Point(130, 30), Width = 340, UseSystemPasswordChar = true };
        L(_passPanel, global::RemoteHub.L.T("Двухэтапный вход:"), 62);
        _method = new ComboBox { Location = new Point(130, 60), Width = 340, DropDownStyle = ComboBoxStyle.DropDownList };
        _method.Items.AddRange(new object[] { global::RemoteHub.L.T("Нет"), global::RemoteHub.L.T("Приложение-аутентификатор (TOTP)"), global::RemoteHub.L.T("Код на e-mail"), "YubiKey (OTP)" });
        _method.SelectedIndex = 0;
        L(_passPanel, global::RemoteHub.L.T("Код:"), 94);
        _code = new TextBox { Location = new Point(130, 92), Width = 160, Enabled = false };
        _sendCode = new Button { Text = global::RemoteHub.L.T("Отправить код на e-mail"), Location = new Point(300, 91), Width = 170, Height = 25, Visible = false };
        _sendCode.Click += (_, _) => SendEmailCode();
        _method.SelectedIndexChanged += (_, _) => { _code.Enabled = _method.SelectedIndex > 0; _sendCode.Visible = _method.SelectedIndex == 2; };
        _passPanel.Controls.AddRange(new Control[] { _email, _pass, _method, _code, _sendCode });
        Controls.Add(_passPanel);

        // --- API key
        _keyPanel = new Panel { Location = new Point(16, y), Size = new Size(470, 150), Visible = false };
        L(_keyPanel, "client_id:", 0);
        _clientId = new TextBox { Location = new Point(130, 0), Width = 340, PlaceholderText = "user.xxxxxxxx-…" };
        L(_keyPanel, "client_secret:", 30);
        _secret = new TextBox { Location = new Point(130, 30), Width = 340, UseSystemPasswordChar = true };
        L(_keyPanel, global::RemoteHub.L.T("Мастер-пароль:"), 60);
        _pass2 = new TextBox { Location = new Point(130, 60), Width = 340, UseSystemPasswordChar = true };
        var hint = new Label { Text = global::RemoteHub.L.T("API-ключ: веб-хранилище → Настройки → Безопасность → Ключи → «Посмотреть API-ключ». Мастер-пароль нужен, чтобы разблокировать хранилище."), Location = new Point(0, 92), AutoSize = true, MaximumSize = new Size(470, 0) };
        _keyPanel.Controls.AddRange(new Control[] { _clientId, _secret, _pass2, hint });
        Controls.Add(_keyPanel);
        Next(156);

        _error = (Label)Add(new Label { AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Color.IndianRed });
        Next(46);

        var console = new Button { Text = global::RemoteHub.L.T("Через консоль…"), Location = new Point(16, y), Size = new Size(130, 28) };
        console.Click += (_, _) => ViaConsole();
        _ok = new Button { Text = global::RemoteHub.L.T("Войти"), Location = new Point(300, y), Size = new Size(90, 28) };
        _ok.Click += async (_, _) => await DoLogin();
        var cancel = new Button { Text = global::RemoteHub.L.T("Отмена"), DialogResult = DialogResult.Cancel, Location = new Point(396, y), Size = new Size(90, 28) };
        Controls.AddRange(new Control[] { console, _ok, cancel });
        AcceptButton = _ok; CancelButton = cancel;
        ClientSize = new Size(500, y + 42);

        _byPass.CheckedChanged += (_, _) => { _passPanel.Visible = _byPass.Checked; _keyPanel.Visible = !_byPass.Checked; };
        if (string.IsNullOrEmpty(current) || current.Contains("bitwarden.com", StringComparison.OrdinalIgnoreCase)) _us.Checked = true;
        else if (current.Contains("bitwarden.eu", StringComparison.OrdinalIgnoreCase)) _eu.Checked = true;
        else { _own.Checked = true; _url.Text = current; }
        _url.Enter += (_, _) => _own.Checked = true;
        Theme.Apply(this);
        _error.ForeColor = Color.IndianRed;
        Shown += (_, _) => { if (_email.TextLength == 0) _email.Focus(); else _pass.Focus(); };
    }

    string Chosen => _us.Checked ? Bitwarden.CloudUs : _eu.Checked ? Bitwarden.CloudEu : _url.Text.Trim().TrimEnd('/');

    /// <summary>Points the CLI at the chosen server, logging out of another server if needed.</summary>
    bool PrepareServer()
    {
        var url = Chosen;
        if (_own.Checked && !Uri.TryCreate(url, UriKind.Absolute, out _)) { _error.Text = global::RemoteHub.L.T("Укажите адрес сервера, например https://vault.example.ru"); _url.Focus(); return false; }
        Store.Settings.BitwardenServer = url; Store.SaveSettings();
        var st = Bitwarden.Status();
        if (st.status != "unauthenticated")
        {
            if (MessageBox.Show(this, global::RemoteHub.L.F("Сейчас выполнен вход {0}. Выйти из этой учётной записи и войти заново?", st.email), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            Bitwarden.Logout();
        }
        Bitwarden.SetServer(url);
        return true;
    }

    async Task DoLogin()
    {
        _error.Text = "";
        if (_byPass.Checked && (_email.TextLength == 0 || _pass.TextLength == 0)) { _error.Text = global::RemoteHub.L.T("Введите e-mail и мастер-пароль."); return; }
        if (_byKey.Checked && (_clientId.TextLength == 0 || _secret.TextLength == 0 || _pass2.TextLength == 0)) { _error.Text = global::RemoteHub.L.T("Введите client_id, client_secret и мастер-пароль."); return; }
        if (_byPass.Checked && _method.SelectedIndex > 0 && _code.TextLength == 0) { _error.Text = global::RemoteHub.L.T("Введите код двухэтапного входа."); _code.Focus(); return; }
        UseWaitCursor = true; Enabled = false;
        try
        {
            if (!await Task.Run(() => Dialogs.InvokeUI(PrepareServer))) return;
            string email = _email.Text, pass = _pass.Text, code = _code.Text.Trim(), id = _clientId.Text, secret = _secret.Text, pass2 = _pass2.Text;
            int? method = _method.SelectedIndex switch { 1 => 0, 2 => 1, 3 => 3, _ => null };
            bool byPass = _byPass.Checked;
            var err = await Task.Run(() => byPass ? Bitwarden.LoginWithPassword(email, pass, method, method == null ? null : code)
                                                  : Bitwarden.LoginWithApiKey(id, secret, pass2));
            if (err == null) { DialogResult = DialogResult.OK; return; }
            _error.Text = Friendly(err);
        }
        catch (Exception ex) { _error.Text = Friendly(ex.Message); }
        finally { UseWaitCursor = false; Enabled = true; }
    }

    static string Friendly(string e)
    {
        var l = e.ToLowerInvariant();
        if (l.Contains("two-step") || l.Contains("two step") || l.Contains("2fa")) return global::RemoteHub.L.T("Нужен код двухэтапного входа: выберите способ и введите код.");
        if (l.Contains("new device") || l.Contains("device verification")) return global::RemoteHub.L.T("Сервер требует подтвердить новое устройство кодом из письма. Войдите по API-ключу или через консоль.");
        if (l.Contains("username or password is incorrect") || l.Contains("invalid_grant")) return global::RemoteHub.L.T("Неверный e-mail или мастер-пароль.");
        if (l.Contains("captcha")) return global::RemoteHub.L.T("Сервер запросил капчу. Войдите по API-ключу.");
        return e.Length > 400 ? e[..400] : e;
    }

    async void SendEmailCode()
    {
        if (_email.TextLength == 0 || _pass.TextLength == 0) { _error.Text = global::RemoteHub.L.T("Сначала введите e-mail и мастер-пароль."); return; }
        UseWaitCursor = true; Enabled = false;
        try
        {
            if (!await Task.Run(() => Dialogs.InvokeUI(PrepareServer))) return;
            string email = _email.Text, pass = _pass.Text;
            await Task.Run(() => Bitwarden.RequestEmailCode(email, pass));
            _error.Text = global::RemoteHub.L.T("Код отправлен на почту (если включён двухэтапный вход по e-mail). Введите его и нажмите «Войти».");
            _code.Focus();
        }
        catch (Exception ex) { _error.Text = Friendly(ex.Message); }
        finally { UseWaitCursor = false; Enabled = true; }
    }

    void ViaConsole()
    {
        try { if (!PrepareServer()) return; }
        catch (Exception ex) { _error.Text = Friendly(ex.Message); return; }
        var cli = Bitwarden.FindCli();
        _openConsole(global::RemoteHub.L.F("cmd.exe /k \"echo Сервер: {0} & \"{1}\" login\"", Chosen, cli));
        DialogResult = DialogResult.Cancel;
    }

    /// <summary>Test hook: shows the window without talking to the CLI.</summary>
    public static void Preview(IWin32Window owner)
    {
        using var f = new BitwardenLoginForm(("unauthenticated", null, null), "https://vault.example.ru", _ => { });
        f.ShowDialog(owner);
    }

    /// <summary>Shows the sign-in window. Returns true when the vault ended up logged in and unlocked.</summary>
    public static bool Run(IWin32Window owner, Action<string> openConsole)
    {
        if (Bitwarden.FindCli() == null) { MessageBox.Show(owner, global::RemoteHub.L.T("Bitwarden CLI (bw) не найден.\nУстановите: winget install Bitwarden.CLI — или укажите путь к bw.exe в Параметрах."), "Bitwarden"); return false; }
        (string status, string email, string server) st;
        try { Cursor.Current = Cursors.WaitCursor; st = Bitwarden.CachedStatus(); }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Bitwarden"); return false; }
        finally { Cursor.Current = Cursors.Default; }
        var current = !string.IsNullOrEmpty(Store.Settings.BitwardenServer) ? Store.Settings.BitwardenServer : st.server ?? "";
        using var f = new BitwardenLoginForm(st, current, openConsole);
        var ok = f.ShowDialog(owner) == DialogResult.OK;
        if (ok) MessageBox.Show(owner, global::RemoteHub.L.T("Вход в Bitwarden выполнен, хранилище разблокировано."), "Bitwarden");
        return ok;
    }
}

/// <summary>Quick vault actions used from terminals and menus.</summary>
public static class VaultActions
{
    static System.Windows.Forms.Timer _clearTimer;
    static string _copied;

    /// <summary>Picks a login item, pre-filtered by the session host (linked item first). Null if cancelled.</summary>
    public static VaultItem PickPassword(SessionInfo s, IWin32Window owner)
    {
        if (!Bitwarden.EnsureUnlocked(owner)) return null;
        VaultItem it = null;
        try { if (!string.IsNullOrEmpty(s?.BitwardenItemId)) it = Bitwarden.Find(s); } catch { }
        if (it is { IsSshKey: false } && it.Password != null && (ModifierKeysShift() == false)) return it;
        it = s != null ? VaultPickerForm.Pick(owner, s) : VaultPickerForm.Pick(owner, "");
        if (it == null) return null;
        if (it.IsSshKey || string.IsNullOrEmpty(it.Password))
        {
            MessageBox.Show(owner, global::RemoteHub.L.T("В выбранной записи нет пароля."), "Bitwarden");
            return null;
        }
        return it;
    }

    static bool ModifierKeysShift() => (Control.ModifierKeys & Keys.Shift) != 0 && (Control.ModifierKeys & Keys.Control) == 0;

    /// <summary>
    /// Puts a secret on the clipboard without Windows clipboard history / cloud sync, and wipes it after <paramref name="seconds"/>.
    /// </summary>
    public static void CopySecret(string secret, int seconds = 30)
    {
        var d = new DataObject();
        d.SetText(secret, TextDataFormat.UnicodeText);
        d.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream(new byte[] { 1, 0, 0, 0 }));
        d.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
        d.SetData("CanUploadToCloudClipboard", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
        try { Clipboard.SetDataObject(d, false, 5, 50); } catch { return; }
        _copied = secret;
        _clearTimer?.Dispose();
        _clearTimer = new System.Windows.Forms.Timer { Interval = seconds * 1000 };
        _clearTimer.Tick += (_, _) =>
        {
            _clearTimer.Dispose(); _clearTimer = null;
            try { if (Clipboard.ContainsText() && Clipboard.GetText() == _copied) Clipboard.Clear(); } catch { }
            _copied = null;
        };
        _clearTimer.Start();
    }

    /// <summary>On exit: a password still waiting to be wiped is wiped now.</summary>
    public static void ClearPending()
    {
        if (_copied == null) return;
        try { if (Clipboard.ContainsText() && Clipboard.GetText() == _copied) Clipboard.Clear(); } catch { }
        _copied = null;
    }
}

/// <summary>Resolves session credentials from the configured source before connecting.</summary>
public static class Vault
{
    /// <summary>Returns false if the user cancelled. Runs on the UI thread.</summary>
    public static bool Prepare(SessionInfo s)
    {
        if (s.CredSource == "profile") return ProfileEngine.Apply(s, Program.MainWin);
        if (s.CredSource != "bitwarden") return true;
        var owner = (IWin32Window)Program.MainWin;
        if (!Bitwarden.EnsureUnlocked(owner)) return false;
        VaultItem item;
        try { item = Bitwarden.Find(s); }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Bitwarden"); return false; }
        if (item == null)
        {
            item = VaultPickerForm.Pick(owner, s);
            if (item == null) return false;
            s.BitwardenItemId = item.Id; s.BitwardenItemName = item.Name;
            Program.MainWin?.SaveSessionChanges(s);
        }
        Apply(s, item);
        return true;
    }

    /// <summary>
    /// Credentials for the jump servers a session goes through (none = true at once).
    /// A server without any saved login method gets the usual login window.
    /// </summary>
    public static bool PrepareJumps(SessionInfo s)
    {
        if (string.IsNullOrEmpty(s.JumpSessionId)) return true;
        List<SessionInfo> chain;
        try { chain = RemoteHub.Sessions.JumpTunnel.Chain(s); }
        catch (Exception ex) { MessageBox.Show(Program.MainWin, ex.Message, global::RemoteHub.L.T("Промежуточный сервер")); return false; }
        foreach (var j in chain)
        {
            if (!Prepare(j)) return false;
            if (string.IsNullOrWhiteSpace(j.Username) || (!j.UseKey && !j.UseAgent && j.RuntimeKeyText == null && string.IsNullOrEmpty(j.EffectivePassword())))
                if (!AuthDialog.AskAndApply(j, AuthDialog.FieldsFor(Protocol.SSH), null)) return false;
        }
        return true;
    }

    public static void Apply(SessionInfo s, VaultItem item)
    {
        if (!string.IsNullOrEmpty(item.User))
        {
            var u = item.User;
            int bs = u.IndexOf('\\');
            if (bs > 0 && s.Protocol == Protocol.RDP) { s.Domain = u[..bs]; u = u[(bs + 1)..]; }
            s.Username = u;
        }
        if (item.IsSshKey) { s.RuntimeKeyText = item.PrivateKey; s.RuntimePassword = null; }
        else s.RuntimePassword = item.Password ?? "";
    }
}
