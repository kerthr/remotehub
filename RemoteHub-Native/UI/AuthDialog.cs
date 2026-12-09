using RemoteHub.Core;

namespace RemoteHub.UI;

[Flags]
public enum AuthFields { User = 1, Domain = 2, Password = 4, Key = 8, All = User | Domain | Password | Key }

public sealed class AuthResult
{
    public string User, Domain, Password, KeyFile, KeyText;
    public bool Save, UseKey, SaveToVault;
}

/// <summary>Our own login window for every protocol (like Xshell's "User Authentication").</summary>
public sealed class AuthDialog : Form
{
    readonly TextBox _user, _domain, _pass, _key;
    readonly CheckBox _save, _useKey, _saveVault;
    string _vaultKeyText;
    readonly Label _error;

    /// <summary>Hook for secret providers (Bitwarden): fills the dialog from a vault item.</summary>
    public static Func<SessionInfo, IWin32Window, AuthResult> VaultPicker;

    AuthDialog(SessionInfo s, AuthFields fields, string error)
    {
        Text = L.T("Аутентификация");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 10);

        var head = new Panel { Dock = DockStyle.Top, Height = 58 };
        var icon = new PictureBox { Image = Icons.Glyph(Icons.ProtocolGlyph(s.Protocol), Icons.ProtocolColor(s.Protocol), 32), Size = new Size(32, 32), Location = new Point(14, 13) };
        var title = new Label { Text = string.IsNullOrEmpty(s.Name) ? s.Host : s.Name, Font = new Font("Segoe UI", 11f, FontStyle.Bold), AutoSize = true, Location = new Point(56, 10) };
        var sub = new Label { Text = $"{s.Protocol.ToString().ToUpperInvariant()} · {s.Host}{(s.Port > 0 ? ":" + s.Port : "")}", AutoSize = true, Location = new Point(57, 32) };
        head.Controls.AddRange(new Control[] { icon, title, sub });

        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(14, 6, 14, 4) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        int row = 0;
        _error = new Label { AutoSize = true, ForeColor = Color.IndianRed, MaximumSize = new Size(380, 0), Margin = new Padding(0, 0, 0, 6), Text = error ?? "" };
        if (!string.IsNullOrEmpty(error)) { t.Controls.Add(_error, 0, row); t.SetColumnSpan(_error, 3); row++; }

        // Rows are placed explicitly; hidden rows are not added at all (hidden cells shift TableLayoutPanel flow)
        TextBox Row(string label, bool visible, Control extra = null)
        {
            var tb = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 4, 0, 4) };
            if (!visible) return tb;
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 0, 7) }, 0, row);
            t.Controls.Add(tb, 1, row);
            if (extra != null) t.Controls.Add(extra, 2, row);
            row++;
            return tb;
        }
        void Wide(Control c, bool visible) { if (!visible) return; t.Controls.Add(c, 0, row); t.SetColumnSpan(c, 3); row++; }

        _user = Row(L.T("Пользователь:"), fields.HasFlag(AuthFields.User));
        _domain = Row(L.T("Домен:"), fields.HasFlag(AuthFields.Domain));
        var eye = new Button { Text = "👁", Width = 30, Height = 24, FlatStyle = FlatStyle.Flat, TabStop = false, Margin = new Padding(4, 3, 0, 3) };
        _pass = Row(L.T("Пароль:"), fields.HasFlag(AuthFields.Password), eye);
        _pass.UseSystemPasswordChar = true;
        eye.MouseDown += (_, _) => _pass.UseSystemPasswordChar = false;
        eye.MouseUp += (_, _) => _pass.UseSystemPasswordChar = true;

        _useKey = new CheckBox { Text = L.T("Вход по ключу SSH"), AutoSize = true, Margin = new Padding(0, 6, 0, 2) };
        Wide(_useKey, fields.HasFlag(AuthFields.Key));
        var browse = new Button { Text = "…", Width = 30, Height = 24, FlatStyle = FlatStyle.Flat, Margin = new Padding(4, 3, 0, 3) };
        _key = Row(L.T("Файл ключа:"), fields.HasFlag(AuthFields.Key), browse);
        _key.PlaceholderText = "%USERPROFILE%\\.ssh\\id_ed25519";
        browse.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Title = L.T("Закрытый ключ"), InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh") };
            if (d.ShowDialog(this) == DialogResult.OK) { _key.Text = d.FileName; _useKey.Checked = true; }
        };
        _useKey.CheckedChanged += (_, _) => { _key.Enabled = browse.Enabled = _useKey.Checked; if (_useKey.Checked && _pass.TextLength == 0) _pass.PlaceholderText = L.T("пароль ключа (если есть)"); };

        _save = new CheckBox { Text = s.IsTransient ? L.T("Запомнить (сессия не сохранена — только до закрытия)") : L.T("Сохранить пароль (шифрование Windows DPAPI)"), AutoSize = true, Margin = new Padding(0, 8, 0, 2), Enabled = !s.IsTransient };
        Wide(_save, true);
        _saveVault = new CheckBox { Text = L.T("Сохранить логин и пароль в Bitwarden"), AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        Wide(_saveVault, Bitwarden.FindCli() != null && fields.HasFlag(AuthFields.Password));

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
        var ok = new Button { Text = L.T("Подключить"), DialogResult = DialogResult.OK, Size = new Size(100, 28) };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        if (VaultPicker != null)
        {
            var vault = new Button { Text = L.T("Из Bitwarden…"), Size = new Size(120, 28) };
            vault.Click += (_, _) =>
            {
                var r = VaultPicker(s, this);
                if (r == null) return;
                if (!string.IsNullOrEmpty(r.User)) _user.Text = r.User;
                if (!string.IsNullOrEmpty(r.Domain)) _domain.Text = r.Domain;
                if (r.Password != null) _pass.Text = r.Password;
                if (r.KeyText != null) { _vaultKeyText = r.KeyText; _useKey.Checked = true; _key.Text = r.KeyFile ?? L.T("(ключ из Bitwarden)"); _key.ReadOnly = true; }
                else if (r.UseKey) { _useKey.Checked = true; _key.Text = r.KeyFile; }
            };
            buttons.Controls.Add(vault);
        }
        AcceptButton = ok; CancelButton = cancel;

        Controls.Add(buttons); Controls.Add(t); Controls.Add(head);

        // prefill
        var user = s.Username ?? "";
        _user.Text = user;
        _domain.Text = s.Domain ?? "";
        _useKey.Checked = s.UseKey;
        _key.Text = s.KeyFile ?? "";
        _key.Enabled = browse.Enabled = s.UseKey;
        _save.Checked = !s.IsTransient && !string.IsNullOrEmpty(s.PasswordEnc);

        Theme.Apply(this);
        head.BackColor = Theme.Panel;
        title.BackColor = sub.BackColor = icon.BackColor = Theme.Panel;
        sub.ForeColor = Theme.TextDim;
        _error.ForeColor = Color.IndianRed;
        Load += (_, _) => ClientSize = new Size(ClientSize.Width, head.Height + t.Height + buttons.Height);
        Shown += (_, _) =>
        {
            if (_user.Visible && _user.TextLength == 0) _user.Focus();
            else if (_pass.Visible) _pass.Focus();
            else _user.Focus();
        };
    }

    /// <summary>Shows the dialog on the UI thread (safe to call from workers).</summary>
    public static AuthResult Ask(SessionInfo s, AuthFields fields, string error = null)
    {
        return Dialogs.InvokeUI(() =>
        {
            using var d = new AuthDialog(s, fields, error);
            if (d.ShowDialog(Program.MainWin) != DialogResult.OK) return null;
            var user = d._user.Text.Trim();
            var domain = d._domain.Text.Trim();
            if (fields.HasFlag(AuthFields.Domain))
            {
                // accept DOMAIN\user and user@domain
                int bs = user.IndexOf('\\');
                if (bs > 0) { domain = user[..bs]; user = user[(bs + 1)..]; }
                else if (domain.Length == 0 && user.Contains('@') && s.Protocol == Protocol.RDP) { var p = user.Split('@', 2); user = p[0]; domain = p[1]; }
            }
            return new AuthResult
            {
                User = user, Domain = domain, Password = d._pass.Text,
                Save = d._save.Checked, UseKey = d._useKey.Checked, KeyFile = d._key.Text.Trim(),
                KeyText = d._vaultKeyText, SaveToVault = d._saveVault.Checked
            };
        });
    }

    /// <summary>Asks and applies the answer to the session (runtime password, optional save).</summary>
    public static bool AskAndApply(SessionInfo s, AuthFields fields, string error = null)
    {
        var r = Ask(s, fields, error);
        if (r == null) return false;
        if (fields.HasFlag(AuthFields.User)) s.Username = r.User;
        if (fields.HasFlag(AuthFields.Domain)) s.Domain = r.Domain;
        if (r.KeyText != null) { s.RuntimeKeyText = r.KeyText; s.RuntimePassword = null; return true; }
        if (r.SaveToVault && r.Password.Length > 0)
        {
            Dialogs.InvokeUI(() =>
            {
                try
                {
                    if (Bitwarden.EnsureUnlocked(Program.MainWin))
                        Bitwarden.SaveLogin(string.IsNullOrEmpty(s.Name) ? s.Host : s.Name,
                            string.IsNullOrEmpty(r.Domain) ? r.User : r.Domain + "\\" + r.User, r.Password,
                            $"{s.Protocol.ToString().ToLowerInvariant()}://{s.Host}");
                }
                catch (Exception ex) { MessageBox.Show(Program.MainWin, L.T("Не удалось сохранить в Bitwarden: ") + ex.Message, "Bitwarden"); }
            });
        }
        if (fields.HasFlag(AuthFields.Key))
        {
            s.UseKey = r.UseKey && r.KeyFile.Length > 0;
            if (s.UseKey) { s.KeyFile = r.KeyFile; if (r.Password.Length > 0) s.KeyPassphrase = r.Password; }
        }
        if (!s.UseKey || !fields.HasFlag(AuthFields.Key)) s.RuntimePassword = r.Password;
        if (r.Save && !s.IsTransient)
        {
            if (!s.UseKey) s.Password = r.Password;
            Dialogs.InvokeUI(() => Program.MainWin?.SaveSessionChanges(s));
        }
        else if (!s.IsTransient && (fields & (AuthFields.User | AuthFields.Domain | AuthFields.Key)) != 0)
            Dialogs.InvokeUI(() => Program.MainWin?.SaveSessionChanges(s));
        return true;
    }

    public static AuthFields FieldsFor(Protocol p) => p switch
    {
        Protocol.SSH or Protocol.SFTP => AuthFields.User | AuthFields.Password | AuthFields.Key,
        Protocol.RDP => AuthFields.User | AuthFields.Domain | AuthFields.Password,
        Protocol.VNC => AuthFields.Password,
        _ => AuthFields.User | AuthFields.Password
    };
}
