using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Section caption with a thin rule after the text.</summary>
sealed class SectionLabel : Label
{
    public SectionLabel(string text)
    {
        Text = text;
        AutoSize = false;
        Height = 26;
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 10, 0, 2);
        Font = new Font("Segoe UI Semibold", 9.5f);
        TextAlign = ContentAlignment.MiddleLeft;
        UseMnemonic = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        var sz = TextRenderer.MeasureText(e.Graphics, Text, Font, Size, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(0, 0, Width, Height), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        int x = sz.Width + 8, y = Height / 2;
        if (x < Width)
        {
            using var p = new Pen(Theme.Border);
            e.Graphics.DrawLine(p, x, y, Width - 1, y);
        }
    }
}

/// <summary>Manages shared authentication profiles and their Bitwarden sync/storage modes.</summary>
public sealed class ProfilesDialog : Form
{
    readonly ListBox _list;
    readonly TextBox _name, _login, _domain, _pass, _key, _keyPass, _agentFilter, _tags;
    readonly CheckBox _useKey, _useAgent;
    readonly ComboBox _storage, _sync;
    readonly Label _syncInfo, _empty;
    readonly Button _browse, _eye, _ok, _add, _del;
    readonly Panel _left, _editorHost, _bw;
    readonly TableLayoutPanel _editor;
    readonly Font _bold;
    bool _loading;
    CredentialProfile _current;
    readonly List<CredentialProfile> _work;

    public ProfilesDialog()
    {
        Text = L.T("Профили авторизации");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(840, 700);
        MinimumSize = new Size(740, 600);
        _bold = new Font("Segoe UI Semibold", 9.5f);

        _work = Store.Profiles.Select(p => p.Clone()).ToList();

        // ---------- left: profile list ----------
        var listTitle = new Label { Text = L.T("Профили"), Dock = DockStyle.Top, Height = 30, Font = _bold, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(4, 0, 0, 0) };
        _list = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Font.Height * 2 + 14
        };
        _list.DrawItem += DrawProfile;
        _list.SelectedIndexChanged += (_, _) => { if (_renaming) return; LoadSelected(); _list.Invalidate(); };
        _list.Resize += (_, _) => _list.Invalidate();

        var leftBtns = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 76, ColumnCount = 2, RowCount = 2, Padding = new Padding(0, 6, 0, 0) };
        leftBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        leftBtns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        leftBtns.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        leftBtns.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var import = new Button { Text = L.T("Импорт из Xshell…"), Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0), Tag = Icons.Import, TextImageRelation = TextImageRelation.ImageBeforeText };
        new ToolTip().SetToolTip(import, L.T("Профили авторизации и пароли из Xshell (Common\\Credential), с привязкой к сессиям"));
        import.Click += (_, _) => { CommitCurrent(); SaveAll(); DialogResult = DialogResult.Retry; };
        leftBtns.Controls.Add(import, 0, 1); leftBtns.SetColumnSpan(import, 2);
        _add = new Button { Text = L.T("Добавить"), Dock = DockStyle.Fill, Margin = new Padding(0, 0, 3, 0), TextImageRelation = TextImageRelation.ImageBeforeText };
        _del = new Button { Text = L.T("Удалить"), Dock = DockStyle.Fill, Margin = new Padding(3, 0, 0, 0), TextImageRelation = TextImageRelation.ImageBeforeText };
        _add.Click += (_, _) => AddProfile();
        _del.Click += (_, _) => DeleteProfile();
        leftBtns.Controls.Add(_add, 0, 0); leftBtns.Controls.Add(_del, 1, 0);

        _left = new Panel { Dock = DockStyle.Left, Width = 250, Padding = new Padding(10, 8, 10, 10) };
        _left.Controls.Add(_list); _left.Controls.Add(leftBtns); _left.Controls.Add(listTitle);
        var divider = new Panel { Dock = DockStyle.Left, Width = 1 };

        // ---------- right: editor ----------
        var t = _editor = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(16, 4, 16, 8) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
        int row = 0;
        Button Small(string glyph, string tip)
        {
            var b = new Button { Width = 32, Height = 25, Margin = new Padding(6, 3, 0, 3), TabStop = false, Tag = glyph };
            new ToolTip().SetToolTip(b, tip);
            return b;
        }
        TextBox Row(string label, Control extra = null, bool pwd = false, string cue = null)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 6) }, 0, row);
            var tb = new TextBox { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4), UseSystemPasswordChar = pwd };
            if (cue != null) tb.PlaceholderText = cue;
            t.Controls.Add(tb, 1, row);
            if (extra != null) t.Controls.Add(extra, 2, row);
            row++;
            return tb;
        }
        void Wide(Control c) { t.Controls.Add(c, 0, row); t.SetColumnSpan(c, 3); row++; }

        Wide(new SectionLabel(L.T("Учётные данные")));
        _name = Row(L.T("Название:"), cue: L.T("например, Админ домена"));
        _login = Row(L.T("Логин:"), cue: L.T("user, DOMAIN\\user или user@domain"));
        _login.TextChanged += (_, _) => AutoSplitDomain();
        _domain = Row(L.T("Домен:"), cue: L.T("заполняется из логина; нужен для RDP"));
        _eye = Small(Icons.Info, L.T("Показать пароль (удерживать)"));
        _eye.Tag = "";
        _pass = Row(L.T("Пароль:"), _eye, pwd: true);
        _eye.MouseDown += (_, _) => _pass.UseSystemPasswordChar = false;
        _eye.MouseUp += (_, _) => _pass.UseSystemPasswordChar = true;

        Wide(new SectionLabel(L.T("SSH-ключ")));
        _useKey = new CheckBox { Text = L.T("Входить по ключу"), AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        Wide(_useKey);
        _browse = Small(Icons.FolderOpen, L.T("Выбрать файл ключа"));
        _key = Row(L.T("Файл ключа:"), _browse, cue: "id_ed25519, .pem, .ppk");
        _browse.Click += (_, _) => { using var d = new OpenFileDialog { Title = L.T("Закрытый ключ") }; if (d.ShowDialog(this) == DialogResult.OK) { _key.Text = d.FileName; _useKey.Checked = true; } };
        _keyPass = Row(L.T("Пароль ключа:"), pwd: true);
        _useAgent = new CheckBox { Text = L.T("Ключи из SSH-агента (Bitwarden Desktop, OpenSSH)"), AutoSize = true, Margin = new Padding(0, 6, 0, 2) };
        Wide(_useAgent);
        _agentFilter = Row(L.T("Ключ агента:"), cue: L.T("часть имени или комментария ключа; пусто — любой"));

        Wide(new SectionLabel(L.T("Теги — к каким серверам подходит")));
        _tags = new TextBox { Multiline = true, Height = 72, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f), Margin = new Padding(0, 4, 0, 4) };
        t.Controls.Add(_tags, 0, row); t.SetColumnSpan(_tags, 2);
        var tagsHelp = Small(Icons.Help, L.T("Справка по тегам"));
        tagsHelp.Anchor = AnchorStyles.Top;
        tagsHelp.Click += (_, _) => TagsHelpForm.Show(this);
        t.Controls.Add(tagsHelp, 2, row); row++;
        var hint = new Label { Text = L.T("По одному на строку или через пробел: ssh-172.16.10.10, rdp-srv-term2, user-root@corp.lan. По тегам профиль предлагается первым, в Bitwarden они хранятся в заметках."), AutoSize = true, Margin = new Padding(0, 2, 0, 0), Tag = "dim" };
        Wide(hint);
        t.SizeChanged += (_, _) => hint.MaximumSize = new Size(Math.Max(200, t.ClientSize.Width - t.Padding.Horizontal), 0);

        _empty = new Label { Text = L.T("Профилей пока нет.\nНажмите «Добавить», чтобы создать общий логин и пароль для нескольких сессий,\nили перенесите их из Xshell кнопкой «Импорт из Xshell…»."), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false, Tag = "dim" };
        _editorHost = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        _editorHost.Controls.Add(t);
        _editorHost.Controls.Add(_empty);

        // ---------- bottom: Bitwarden storage/sync ----------
        var m = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 3, Padding = new Padding(16, 0, 16, 8) };
        m.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        m.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        m.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        m.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        var bwTitle = new SectionLabel("Bitwarden");
        m.Controls.Add(bwTitle, 0, 0); m.SetColumnSpan(bwTitle, 4);
        m.Controls.Add(new Label { Text = L.T("Хранение паролей:"), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 0) }, 0, 1);
        _storage = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 12, 3) };
        _storage.Items.AddRange(new object[] { L.T("Только на этом ПК"), L.T("На ПК и в Bitwarden"), L.T("Только в Bitwarden") });
        m.Controls.Add(_storage, 1, 1);
        m.Controls.Add(new Label { Text = L.T("Синхронизация:"), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 0) }, 2, 1);
        _sync = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        _sync.Items.AddRange(new object[] { L.T("Выключена"), L.T("Вручную"), L.T("Автоматически") });
        m.Controls.Add(_sync, 3, 1);
        _syncInfo = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 8, 0, 0), Tag = "dim" };
        m.Controls.Add(_syncInfo, 0, 2); m.SetColumnSpan(_syncInfo, 3);
        var syncNow = new Button { Text = L.T("Синхронизировать сейчас"), AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(8, 0, 8, 0), Tag = Icons.Refresh, TextImageRelation = TextImageRelation.ImageBeforeText };
        syncNow.Click += (_, _) => DoSync();
        m.Controls.Add(syncNow, 3, 2);
        _bw = new Panel { Dock = DockStyle.Bottom, Height = 118 };
        _bw.Controls.Add(m);

        // ---------- dialog buttons ----------
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 50, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 10, 10, 8) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(100, 30), Margin = new Padding(6, 0, 0, 0) };
        _ok = new Button { Text = L.T("Сохранить"), Size = new Size(110, 30), Margin = new Padding(6, 0, 0, 0) };
        _ok.Click += (_, _) => { CommitCurrent(); SaveAll(); DialogResult = DialogResult.OK; };
        buttons.Controls.Add(cancel); buttons.Controls.Add(_ok);
        CancelButton = cancel;
        var bottomRule = new Panel { Dock = DockStyle.Bottom, Height = 1 };

        Controls.Add(_editorHost);
        Controls.Add(divider);
        Controls.Add(_left);
        Controls.Add(_bw);
        Controls.Add(bottomRule);
        Controls.Add(buttons);

        foreach (var c in new Control[] { _name, _login, _domain, _pass, _key, _keyPass, _agentFilter, _tags })
            c.TextChanged += (_, _) => { if (!_loading) CommitCurrent(); };
        _useKey.CheckedChanged += (_, _) => { UpdateKeyState(); if (!_loading) CommitCurrent(); };
        _useAgent.CheckedChanged += (_, _) => { UpdateKeyState(); if (!_loading) CommitCurrent(); };
        _storage.SelectedIndexChanged += (_, _) => { if (!_loading) { Store.Settings.ProfileStorage = _storage.SelectedIndex switch { 1 => "both", 2 => "bw", _ => "pc" }; UpdateSyncInfo(); } };
        _sync.SelectedIndexChanged += (_, _) => { if (!_loading) { Store.Settings.ProfileSync = _sync.SelectedIndex switch { 1 => "manual", 2 => "auto", _ => "off" }; UpdateSyncInfo(); } };

        // ---------- colours ----------
        Theme.Apply(this);
        BackColor = Theme.Window;
        Theme.MatchBackground(_left, Theme.PanelAlt);
        _list.BackColor = Theme.PanelAlt; _list.ForeColor = Theme.Text;
        Theme.MatchBackground(_editorHost, Theme.Window);
        Theme.MatchBackground(_bw, Theme.Window);
        Theme.MatchBackground(buttons, Theme.Window);
        divider.BackColor = bottomRule.BackColor = Theme.Border;
        foreach (var dim in Descendants(this).OfType<Label>().Where(l => "dim".Equals(l.Tag))) dim.ForeColor = Theme.TextDim;
        foreach (var b in Descendants(this).OfType<Button>().Where(b => b.Tag is string))
        {
            b.Image = Icons.Glyph((string)b.Tag, Theme.Text, 16);
            if (b.Text.Length == 0) b.ImageAlign = ContentAlignment.MiddleCenter;
        }
        _add.Image = Icons.Glyph(Icons.Add, Theme.Text, 16);
        _del.Image = Icons.Glyph(Icons.Delete, Theme.Text, 16);
        _ok.BackColor = Theme.Accent; _ok.ForeColor = Theme.AccentText;
        _ok.FlatAppearance.BorderColor = Theme.Accent;
        _ok.FlatAppearance.MouseOverBackColor = ControlPaint.Light(Theme.Accent, 0.15f);

        LoadList();
        _loading = true;
        _storage.SelectedIndex = Store.Settings.ProfileStorage switch { "both" => 1, "bw" => 2, _ => 0 };
        _sync.SelectedIndex = Store.Settings.ProfileSync switch { "manual" => 1, "auto" => 2, _ => 0 };
        _loading = false;
        UpdateSyncInfo();
        if (_list.Items.Count > 0) _list.SelectedIndex = 0; else SetEditor(false);
    }

    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var d in Descendants(c)) yield return d;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _bold.Dispose();
        base.Dispose(disposing);
    }

    void DrawProfile(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _work.Count) return;
        var p = _work[e.Index];
        bool sel = (e.State & DrawItemState.Selected) != 0;
        var g = e.Graphics;
        var r = e.Bounds;
        using (var bg = new SolidBrush(_list.BackColor)) g.FillRectangle(bg, r);
        if (sel)
        {
            var card = new Rectangle(r.X, r.Y + 1, r.Width, r.Height - 2);
            using var sb = new SolidBrush(Theme.Selected);
            g.FillRectangle(sb, card);
            using var ab = new SolidBrush(Theme.Accent);
            g.FillRectangle(ab, card.X, card.Y, 3, card.Height);
        }
        int pad = 12, h = r.Height / 2;
        var flags = TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, string.IsNullOrWhiteSpace(p.Name) ? L.T("Профиль") : p.Name, _bold,
            new Rectangle(r.X + pad, r.Y + 4, r.Width - pad - 6, h), Theme.Text, flags | TextFormatFlags.Bottom);

        var parts = new List<string>();
        var login = ProfileEngine.FullLogin(p);
        parts.Add(string.IsNullOrEmpty(login) ? L.T("без логина") : login);
        if (p.UseKey || p.UseAgent) parts.Add(L.T("ключ"));
        if (!string.IsNullOrEmpty(p.BitwardenItemId)) parts.Add("Bitwarden");
        int tags = (p.Tags ?? "").Split(new[] { ' ', '\n', '\r', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries).Length;
        if (tags > 0) parts.Add(L.F("тегов: {0}", tags));
        TextRenderer.DrawText(g, string.Join("  ·  ", parts), Font,
            new Rectangle(r.X + pad, r.Y + h, r.Width - pad - 6, h - 4), Theme.TextDim, flags | TextFormatFlags.Top);
    }

    void UpdateKeyState()
    {
        bool on = _current != null;
        _key.Enabled = _keyPass.Enabled = _browse.Enabled = on && _useKey.Checked;
        _agentFilter.Enabled = on && _useAgent.Checked;
    }

    void UpdateSyncInfo()
    {
        var store = Store.Settings.ProfileStorage switch { "both" => L.T("пароли на ПК и в Bitwarden"), "bw" => L.T("пароли только в Bitwarden"), _ => L.T("пароли только на этом ПК") };
        var sync = Store.Settings.ProfileSync switch { "manual" => L.T("по кнопке"), "auto" => L.T("автоматически"), _ => L.T("выключена") };
        var when = Store.Settings.ProfileSyncedAt is { } d ? L.F("  ·  последняя: {0:dd.MM HH:mm}", d) : "";
        _syncInfo.Text = L.F("Сейчас: {0}, синхронизация {1}{2}. Папка в Bitwarden: «{3}».", store, sync, when, Store.Settings.BitwardenFolder);
    }

    void LoadList()
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var p in _work) _list.Items.Add(p.Name);
        _list.EndUpdate();
    }

    void SetEditor(bool on)
    {
        _editor.Visible = on;
        _empty.Visible = !on && _work.Count == 0;
        _del.Enabled = on;
        foreach (Control c in new Control[] { _name, _login, _domain, _pass, _eye, _tags, _useKey, _useAgent })
            c.Enabled = on;
        UpdateKeyState();
    }

    void LoadSelected()
    {
        CommitCurrent();
        int i = _list.SelectedIndex;
        if (i < 0 || i >= _work.Count) { _current = null; SetEditor(false); return; }
        _current = _work[i];
        _loading = true;
        _name.Text = _current.Name;
        _login.Text = _current.Username;
        _domain.Text = _current.Domain;
        _pass.Text = _current.EffectivePassword() ?? "";
        _useKey.Checked = _current.UseKey;
        _key.Text = _current.KeyFile;
        _keyPass.Text = _current.KeyPassphrase ?? "";
        _useAgent.Checked = _current.UseAgent;
        _agentFilter.Text = _current.AgentKeyFilter;
        _tags.Text = (_current.Tags ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
        _loading = false;
        SetEditor(true);
    }

    bool _renaming;

    void CommitCurrent()
    {
        if (_current == null || _loading) return;
        _current.Name = string.IsNullOrWhiteSpace(_name.Text) ? L.T("Профиль") : _name.Text.Trim();
        _current.Username = _login.Text.Trim();
        _current.Domain = _domain.Text.Trim();
        _current.UseKey = _useKey.Checked; _current.KeyFile = _key.Text.Trim();
        _current.KeyPassphrase = _keyPass.Text.Length > 0 ? _keyPass.Text : null;
        _current.UseAgent = _useAgent.Checked; _current.AgentKeyFilter = _agentFilter.Text.Trim();
        _current.Tags = _tags.Text;
        _current.RuntimePassword = _pass.Text;   // held until SaveAll applies storage rules
        int i = _work.IndexOf(_current);
        if (i >= 0 && (string)_list.Items[i] != _current.Name)
        {
            // replacing a ListBox item re-selects it; without the guard the editor reloaded on every key press
            // and the "Name" box lost what was typed (trimmed text, caret at the start)
            _renaming = true;
            try { _list.Items[i] = _current.Name; if (_list.SelectedIndex != i) _list.SelectedIndex = i; }
            finally { _renaming = false; }
        }
        _list.Invalidate();
    }

    void AutoSplitDomain()
    {
        if (_loading) return;
        var (user, dom) = ProfileEngine.SplitLogin(_login.Text);
        if (dom != null && _domain.Text.Length == 0)
        {
            _loading = true;
            _login.Text = user; _domain.Text = dom;
            _login.SelectionStart = _login.Text.Length;
            _loading = false;
            CommitCurrent();
        }
    }

    void AddProfile()
    {
        CommitCurrent();
        var p = new CredentialProfile { Name = L.T("Новый профиль") };
        _work.Add(p);
        _list.Items.Add(p.Name);
        _list.SelectedIndex = _list.Items.Count - 1;
        _name.Focus(); _name.SelectAll();
    }

    void DeleteProfile()
    {
        int i = _list.SelectedIndex;
        if (i < 0) return;
        var p = _work[i];
        int used = Store.Root.AllSessions().Count(s => s.CredProfileId == p.Id);
        if (MessageBox.Show(this, L.F("Удалить профиль «{0}»?", p.Name) + (used > 0 ? L.F("\nОн используется в сессиях: {0}.", used) : ""), L.T("Профили"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _deleted.Add(p);
        _current = null;
        _work.RemoveAt(i);
        _list.Items.RemoveAt(i);
        if (_list.Items.Count > 0) _list.SelectedIndex = Math.Min(i, _list.Items.Count - 1); else SetEditor(false);
    }

    readonly List<CredentialProfile> _deleted = new();

    void SaveAll()
    {
        Store.SaveSettings();
        foreach (var p in _deleted)
        {
            var orig = Store.Profiles.FirstOrDefault(x => x.Id == p.Id);
            if (orig != null) ProfileEngine.Delete(orig, this);
        }
        _deleted.Clear();
        foreach (var w in _work)
        {
            var orig = Store.Profiles.FirstOrDefault(x => x.Id == w.Id);
            if (orig == null) { orig = new CredentialProfile { Id = w.Id }; Store.Profiles.Add(orig); }
            orig.Name = w.Name; orig.Username = w.Username; orig.Domain = w.Domain;
            orig.UseKey = w.UseKey; orig.KeyFile = w.KeyFile; orig.KeyPassphraseEnc = w.KeyPassphraseEnc;
            orig.UseAgent = w.UseAgent; orig.AgentKeyFilter = w.AgentKeyFilter; orig.Tags = w.Tags;
            orig.BitwardenItemId = w.BitwardenItemId;
            ProfileEngine.Save(orig, w.EffectivePassword() ?? "", this);
        }
        Store.SaveProfiles();
    }

    void DoSync()
    {
        CommitCurrent();
        SaveAll();
        try
        {
            Cursor = Cursors.WaitCursor;
            var msg = ProfileEngine.SyncNow(this);
            Cursor = Cursors.Default;
            _current = null;
            _work.Clear(); _work.AddRange(Store.Profiles.Select(p => p.Clone()));
            LoadList();
            UpdateSyncInfo();
            if (_list.Items.Count > 0) _list.SelectedIndex = 0; else SetEditor(false);
            MessageBox.Show(this, msg, L.T("Синхронизация Bitwarden"));
        }
        catch (OperationCanceledException) { Cursor = Cursors.Default; }
        catch (Exception ex) { Cursor = Cursors.Default; MessageBox.Show(this, ex.Message, L.T("Синхронизация Bitwarden")); }
    }
}
