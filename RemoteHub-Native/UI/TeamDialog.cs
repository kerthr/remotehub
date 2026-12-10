using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Tools → Team sessions: create, attach and detach shared encrypted session files.</summary>
public sealed class TeamDialog : Form
{
    readonly ListView _list;
    readonly Button _create, _open, _detach, _rename, _pass, _retry;
    readonly Func<FolderNode> _selectedFolder;
    public bool Changed { get; private set; }

    TeamDialog(Func<FolderNode> selectedFolder)
    {
        _selectedFolder = selectedFolder;
        Text = L.T("Общие сессии команды");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(700, 420);
        MinimumSize = new Size(560, 340);

        var info = new Label
        {
            Dock = DockStyle.Top, Height = 74, Padding = new Padding(12, 10, 12, 0),
            Text = L.T("Общий файл — это папка сессий, которая хранится зашифрованной в общем месте (Nextcloud, OneDrive, сетевая папка). ") +
                   L.T("Все ПК, где файл подключён с тем же паролем, видят одну и ту же папку, изменения подхватываются сами. ") +
                   L.T("Сохранённые пароли в файл не попадают — используйте Bitwarden или профили авторизации."),
        };
        _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle };
        _list.Columns.Add(L.T("Папка"), 160);
        _list.Columns.Add(L.T("Сессий"), 70);
        _list.Columns.Add(L.T("Состояние"), 130);
        _list.Columns.Add(L.T("Файл"), 320);
        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 4) };
        mid.Controls.Add(_list);

        var side = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(10, 4, 10, 0), WrapContents = false };
        _create = new Button { Text = L.T("Создать файл…"), AutoSize = true };
        _open = new Button { Text = L.T("Подключить файл…"), AutoSize = true };
        _rename = new Button { Text = L.T("Переименовать…"), AutoSize = true };
        _pass = new Button { Text = L.T("Сменить пароль…"), AutoSize = true };
        _retry = new Button { Text = L.T("Повторить…"), AutoSize = true };
        _detach = new Button { Text = L.T("Отключить"), AutoSize = true };
        side.Controls.AddRange(new Control[] { _create, _open, _rename, _pass, _retry, _detach });

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var close = new Button { Text = L.T("Закрыть"), AutoSize = true, DialogResult = DialogResult.Cancel };
        bottom.Controls.Add(close);
        CancelButton = close;

        Controls.Add(mid); Controls.Add(info); Controls.Add(side); Controls.Add(bottom);

        _list.SelectedIndexChanged += (_, _) => Sync();
        _create.Click += (_, _) => Create();
        _open.Click += (_, _) => OpenFile();
        _detach.Click += (_, _) =>
        {
            if (Selected is not { } tf) return;
            if (MessageBox.Show(this, L.F("Отключить «{0}» на этом ПК? Файл и сессии в нём останутся, другие ПК ничего не заметят.", tf.Name), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Team.Detach(tf.Id); Changed = true; Fill();
        };
        _rename.Click += (_, _) =>
        {
            if (Selected is not { } tf) return;
            var n = Dialogs.Input(L.T("Переименовать"), L.T("Имя папки на этом ПК:"), false, tf.Name);
            if (string.IsNullOrWhiteSpace(n)) return;
            Team.Rename(tf.Id, n.Trim()); Changed = true; Fill();
        };
        _pass.Click += (_, _) =>
        {
            if (Selected is not { } tf) return;
            var pw = AskNewPassword(L.T("Новый пароль файла"));
            if (pw == null) return;
            try { Team.ChangePassword(tf.Id, pw); MessageBox.Show(this, L.T("Пароль изменён. Сообщите новый пароль коллегам: на их ПК файл нужно будет подключить заново («Повторить…»)."), Text); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        _retry.Click += (_, _) =>
        {
            if (Selected is not { } tf) return;
            string pw = null;
            if (Team.Errors.TryGetValue(tf.Id, out var err) && err.Contains(L.T("Неверный пароль")))
            {
                pw = Dialogs.Password(L.F("Пароль файла «{0}»:", tf.Name), false)?.password;
                if (pw == null) return;
            }
            try { Team.Reconnect(tf, pw); Changed = true; }
            catch (Exception ex) { Team.Errors[tf.Id] = ex.Message; MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            Fill();
        };
        Theme.Apply(this);
        Fill();
    }

    TeamFile Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as TeamFile : null;

    void Fill()
    {
        var sel = Selected?.Id;
        _list.Items.Clear();
        foreach (var tf in Store.Settings.TeamFiles)
        {
            var node = Store.Root.Folders.FirstOrDefault(f => f.TeamId == tf.Id);
            var state = node != null ? L.T("подключён") : Team.Errors.TryGetValue(tf.Id, out var e) ? e : L.T("не подключён");
            var it = new ListViewItem(new[] { tf.Name, node?.AllSessions().Count().ToString() ?? "—", state, tf.Path }) { Tag = tf };
            if (node == null) it.ForeColor = Color.IndianRed;
            _list.Items.Add(it);
            if (tf.Id == sel) it.Selected = true;
        }
        if (_list.SelectedItems.Count == 0 && _list.Items.Count > 0) _list.Items[0].Selected = true;
        Sync();
    }

    void Sync()
    {
        var tf = Selected;
        bool mounted = tf != null && Team.IsMounted(tf.Id);
        _detach.Enabled = tf != null;
        _rename.Enabled = _pass.Enabled = mounted;
        _retry.Enabled = tf != null && !mounted;
    }

    string AskNewPassword(string title)
    {
        string err = null;
        while (true)
        {
            var a = Dialogs.Password(L.F("{0} (не короче 10 символов, его вводят все участники):", title) + (err == null ? "" : "\n" + err), false);
            if (a == null) return null;
            if (a.Value.password.Length < 10) { err = L.T("Слишком короткий."); continue; }
            var b = Dialogs.Password(L.T("Повторите пароль:"), false);
            if (b == null) return null;
            if (b.Value.password != a.Value.password) { err = L.T("Пароли не совпали."); continue; }
            return a.Value.password;
        }
    }

    void Create()
    {
        using var d = new SaveFileDialog { Filter = L.T("Общие сессии RemoteHub|*.rhteam"), FileName = "team.rhteam", Title = L.T("Где хранить общий файл (папка, которую видят все)") };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var name = Dialogs.Input(L.T("Общие сессии"), L.T("Имя папки в списке сессий:"), false, Path.GetFileNameWithoutExtension(d.FileName));
        if (string.IsNullOrWhiteSpace(name)) return;
        FolderNode move = null;
        var sel = _selectedFolder();
        if (sel != null && sel != Store.Root && sel.TeamId == null && Store.Root.Folders.Contains(sel) &&
            MessageBox.Show(this, L.F("Перенести в общий файл папку «{0}» ({1} сес.)?\n\n«Нет» — создать пустую папку.", sel.Name, sel.AllSessions().Count()), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            move = sel;
        var pw = AskNewPassword(L.T("Пароль общего файла"));
        if (pw == null) return;
        try
        {
            UseWaitCursor = true;
            Team.Create(d.FileName, name.Trim(), pw, move);
            Changed = true;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { UseWaitCursor = false; }
        Fill();
    }

    void OpenFile()
    {
        using var d = new OpenFileDialog { Filter = L.T("Общие сессии RemoteHub|*.rhteam|*.*|*.*") };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var pw = Dialogs.Password(L.F("Пароль файла «{0}»:", Path.GetFileName(d.FileName)), false)?.password;
        if (pw == null) return;
        try { UseWaitCursor = true; Team.Open(d.FileName, pw); Changed = true; }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { UseWaitCursor = false; }
        Fill();
    }

    /// <summary>True if the tree needs a reload.</summary>
    public static bool ShowFor(IWin32Window owner, Func<FolderNode> selectedFolder)
    {
        using var d = new TeamDialog(selectedFolder);
        d.ShowDialog(owner);
        return d.Changed;
    }
}

/// <summary>File → Backup: save everything to one password-protected file, or restore from it.</summary>
public static class BackupUI
{
    public static void Save(IWin32Window owner)
    {
        if (Secret.MasterEnabled && !Secret.Unlocked && !MasterPassword.PromptUnlock(L.T("Чтобы сохранить пароли в резервную копию, введите мастер-пароль RemoteHub:"))) return;
        using var d = new SaveFileDialog { Filter = L.T("Резервная копия RemoteHub|*.rhbackup"), FileName = $"RemoteHub-{DateTime.Now:yyyy-MM-dd}.rhbackup" };
        if (d.ShowDialog(owner) != DialogResult.OK) return;
        string pw = null, err = null;
        while (pw == null)
        {
            var a = Dialogs.Password(L.T("Пароль резервной копии (не короче 10 символов). Без него копию не открыть — запишите его.") + (err == null ? "" : "\n" + err), false);
            if (a == null) return;
            if (a.Value.password.Length < 10) { err = L.T("Слишком короткий."); continue; }
            var b = Dialogs.Password(L.T("Повторите пароль:"), false);
            if (b == null) return;
            if (b.Value.password != a.Value.password) { err = L.T("Пароли не совпали."); continue; }
            pw = a.Value.password;
        }
        try
        {
            Cursor.Current = Cursors.WaitCursor;
            var (s, p) = Backup.Save(d.FileName, pw);
            MessageBox.Show(owner, L.F("Резервная копия сохранена: {0}\n\nСессий: {1}, профилей: {2}. Пароли внутри зашифрованы паролем копии.", d.FileName, s, p), L.T("Резервная копия"));
        }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, L.T("Резервная копия"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        finally { Cursor.Current = Cursors.Default; }
    }

    /// <summary>True when something was restored (the tree needs a reload).</summary>
    public static bool Restore(IWin32Window owner)
    {
        using var d = new OpenFileDialog { Filter = L.T("Резервная копия RemoteHub|*.rhbackup|*.*|*.*") };
        if (d.ShowDialog(owner) != DialogResult.OK) return false;
        Backup.Contents c = null;
        string err = null;
        while (c == null)
        {
            var a = Dialogs.Password(L.T("Пароль резервной копии:") + (err == null ? "" : "\n" + err), false);
            if (a == null) return false;
            try { Cursor.Current = Cursors.WaitCursor; c = Backup.Read(d.FileName, a.Value.password); }
            catch (System.Security.Cryptography.CryptographicException ex) { err = ex.Message; }
            catch (Exception ex) { MessageBox.Show(owner, ex.Message, L.T("Резервная копия"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
            finally { Cursor.Current = Cursors.Default; }
        }
        var text = L.F("Копия от {0:dd.MM.yyyy HH:mm} с ПК {1}.\nСессий: {2}, профилей: {3}, сохранённых паролей: {4}.\n\n", c.Made, c.Machine, c.Sessions, c.Profiles, c.Passwords) +
                   L.T("«Заменить» — сессии, профили и настройки станут как в копии (текущие пропадут).\n«Добавить» — сессии из копии появятся отдельной папкой, текущие останутся.");
        using var f = new Form
        {
            Text = L.T("Восстановление"), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent, Font = new Font("Segoe UI", 9f), AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(480, 200),
        };
        var lbl = new Label { Text = text, Location = new Point(14, 12), AutoSize = true, MaximumSize = new Size(452, 0) };
        var add = new Button { Text = L.T("Добавить"), DialogResult = DialogResult.Yes, AutoSize = true };
        var rep = new Button { Text = L.T("Заменить"), DialogResult = DialogResult.No, AutoSize = true };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, AutoSize = true };
        f.Controls.AddRange(new Control[] { lbl, add, rep, cancel });
        f.CancelButton = cancel; f.AcceptButton = add;
        f.Load += (_, _) =>
        {
            int y = lbl.Bottom + 16;
            cancel.Location = new Point(f.ClientSize.Width - 14 - cancel.Width, y);
            rep.Location = new Point(cancel.Left - 8 - rep.Width, y);
            add.Location = new Point(rep.Left - 8 - add.Width, y);
            f.ClientSize = new Size(f.ClientSize.Width, y + add.Height + 14);
        };
        Theme.Apply(f);
        var r = f.ShowDialog(owner);
        if (r == DialogResult.Cancel) return false;
        bool replace = r == DialogResult.No;
        if (replace && MessageBox.Show(owner, L.T("Заменить текущие сессии, профили и настройки содержимым копии? Это не отменить."), L.T("Восстановление"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        try { Backup.Restore(c, replace); }
        catch (Exception ex) { MessageBox.Show(owner, ex.Message, L.T("Восстановление"), MessageBoxButtons.OK, MessageBoxIcon.Warning); return false; }
        MessageBox.Show(owner, replace ? L.T("Восстановлено. Часть настроек (тема, шрифты) применится после перезапуска.") : L.T("Сессии из копии добавлены отдельной папкой."), L.T("Восстановление"));
        return true;
    }
}
