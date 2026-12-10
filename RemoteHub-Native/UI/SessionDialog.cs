using System.IO.Ports;
using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Session properties: category list on the left, page on the right (Xshell style).</summary>
public class SessionDialog : Form
{
    readonly SessionInfo _s;
    readonly ListBox _cats;
    readonly Panel _host;
    readonly Dictionary<string, Control> _pages = new();

    // General
    TextBox _name, _host_, _desc;
    ComboBox _proto, _jump;
    NumericUpDown _port;
    // Auth
    TextBox _user, _pass, _keyFile, _keyPass, _domain;
    CheckBox _savePass, _useKey, _useAgent;
    ComboBox _credSrc, _profile; TextBox _bwItem, _agentFilter; string _bwItemId;

    /// <summary>
    /// Refills the profile list keeping the current choice (the session's own profile on first fill).
    /// Picks the first profile only when the user switches the source to "profile" and nothing is chosen —
    /// never silently for a session that already has a profile.
    /// </summary>
    void FillProfiles()
    {
        var cur = (_profile.SelectedItem as ProfItem)?.Id ?? _profileId;
        _profile.Items.Clear();
        foreach (var p in Store.Profiles) _profile.Items.Add(new ProfItem { Id = p.Id, Name = p.Name });
        var sel = _profile.Items.Cast<ProfItem>().FirstOrDefault(x => x.Id == cur);
        if (sel != null) _profile.SelectedItem = sel;
        else if (_credSrc.SelectedIndex == 2 && cur == null && _profile.Items.Count > 0) _profile.SelectedIndex = 0;
        else _profile.SelectedIndex = -1;
        _profile.Enabled = _credSrc.SelectedIndex == 2;
    }

    string _profileId;
    sealed class ProfItem { public string Id, Name; public override string ToString() => Name; }
    sealed class JumpItem { public string Id, Text; public override string ToString() => Text; }
    // Terminal
    ComboBox _enc, _font, _scheme, _cursor, _termType;
    NumericUpDown _fontSize, _scroll, _keepAlive;
    CheckBox _copySel, _rcPaste, _sysmon;
    TextBox _startup;
    // Local
    ComboBox _shell; TextBox _startDir;
    // Tunnels
    TextBox _forwards;
    // RDP
    ComboBox _rdpWin, _rdpResize, _rdpScale, _rdpDepth, _rdpSound, _rdpKbd;
    NumericUpDown _rdpW, _rdpH;
    CheckBox _rdpClip, _rdpDrives, _rdpPrinters, _rdpAdmin, _rdpNla, _rdpMic;
    static readonly int[] RdpScales = { 0, 100, 125, 150, 175, 200, 250, 300 };
    static readonly int[] RdpDepths = { 15, 16, 24, 32 };
    static readonly string[] RdpResizeModes = { "dynamic", "reconnect", "scale", "none" };
    // VNC
    CheckBox _vncView, _vncScale, _vncShared;
    // FTP
    ComboBox _ftpEnc; CheckBox _ftpPassive; TextBox _remotePath;
    // Serial
    ComboBox _com, _parity, _stop; NumericUpDown _baud, _dataBits;

    public SessionDialog(SessionInfo s, bool isNew)
    {
        _s = s;
        Text = isNew ? L.T("Новая сессия") : L.T("Свойства сессии — ") + s.Name;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false; ShowInTaskbar = false;
        ClientSize = new Size(700, 500);
        MinimumSize = new Size(600, 420);

        _cats = new ListBox { Dock = DockStyle.Left, Width = 170, IntegralHeight = false, BorderStyle = BorderStyle.None, ItemHeight = 22, DrawMode = DrawMode.OwnerDrawFixed };
        _cats.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using var b = new SolidBrush(sel ? Theme.Selected : Theme.Panel);
            e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, _cats.Items[e.Index].ToString(), Font, new Rectangle(e.Bounds.X + 10, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height), Theme.Text, TextFormatFlags.VerticalCenter);
        };
        _cats.SelectedIndexChanged += (_, _) => ShowPage(_cats.SelectedItem as string);
        _host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 10, 16, 10), AutoScroll = true };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
        var ok = new Button { Text = isNew ? L.T("Создать") : "OK", Size = new Size(90, 28) };
        var connect = new Button { Text = L.T("Подключить"), Size = new Size(100, 28) };
        ok.Click += (_, _) => { if (Commit()) { DialogResult = DialogResult.OK; } };
        connect.Click += (_, _) => { if (Commit()) { ConnectAfter = true; DialogResult = DialogResult.OK; } };
        buttons.Controls.AddRange(new Control[] { cancel, ok, connect });
        AcceptButton = ok; CancelButton = cancel;

        var sep = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };
        Controls.Add(_host); Controls.Add(sep); Controls.Add(_cats); Controls.Add(buttons);

        BuildPages();
        Load_();
        UpdateCats();
        Theme.Apply(this);
        _cats.BackColor = Theme.Panel; _host.BackColor = Theme.Panel;
        ShowPage(_cats.SelectedItem as string); // re-apply colours to the first page now that the host colour is final
        foreach (var p in _pages.Values) Theme.Apply(p);
        Shown += (_, _) => { if (isNew) { _host_.Focus(); } else _name.Focus(); };
    }

    public bool ConnectAfter { get; private set; }

    /// <summary>Category to open first (e.g. "Аутентификация").</summary>
    public string StartPage { set { if (value != null && _cats.Items.Contains(value)) _cats.SelectedItem = value; } }

    // -------------------------------------------------------- page building helpers

    TableLayoutPanel Page(string name)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 4, 0, 0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var title = new Label { Text = name, Font = new Font("Segoe UI", 11f, FontStyle.Bold), AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        t.Controls.Add(title); t.SetColumnSpan(title, 2);
        _pages[name] = t;
        return t;
    }

    static T Row<T>(TableLayoutPanel t, string label, T c) where T : Control
    {
        var l = new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 8, 6) };
        if (c is TextBox or ComboBox or NumericUpDown) { c.Anchor = AnchorStyles.Left | AnchorStyles.Right; c.Margin = new Padding(0, 3, 0, 3); }
        t.Controls.Add(l); t.Controls.Add(c);
        return c;
    }

    static T Wide<T>(TableLayoutPanel t, T c) where T : Control
    {
        c.Margin = new Padding(0, 4, 0, 4);
        if (c is TextBox) c.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        t.Controls.Add(c); t.SetColumnSpan(c, 2);
        return c;
    }

    static void Hint(TableLayoutPanel t, string text) =>
        Wide(t, new Label { Text = text, AutoSize = true, ForeColor = Theme.TextDim, MaximumSize = new Size(470, 0), Margin = new Padding(0, 2, 0, 8) });

    static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        c.Items.AddRange(items);
        return c;
    }

    static ComboBox EditCombo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
        c.Items.AddRange(items);
        return c;
    }

    static NumericUpDown Num(int min, int max) => new() { Minimum = min, Maximum = max, Width = 100 };

    void BuildPages()
    {
        // Connection
        var g = Page(L.T("Соединение"));
        _name = Row(g, L.T("Имя:"), new TextBox());
        _proto = Row(g, L.T("Протокол:"), Combo(Enum.GetNames<Protocol>()));
        _proto.SelectedIndexChanged += (_, _) =>
        {
            var p = Enum.Parse<Protocol>(_proto.Text);
            var oldDefault = Enum.GetValues<Protocol>().Any(x => ProtocolInfo.DefaultPort(x) == (int)_port.Value);
            if (oldDefault || _port.Value == 0) _port.Value = ProtocolInfo.DefaultPort(p);
            UpdateCats();
        };
        _host_ = Row(g, L.T("Хост:"), new TextBox { PlaceholderText = L.T("IP-адрес или имя хоста") });
        _port = Row(g, L.T("Порт:"), Num(0, 65535));
        _jump = Row(g, L.T("Через сервер:"), Combo());
        _jump.Width = 320;
        _desc = Row(g, L.T("Описание:"), new TextBox { Multiline = true, Height = 60 });
        Hint(g, L.T("«Через сервер» — промежуточный SSH-сервер (jump host, как ssh -J): подключение к хосту пойдёт через туннель с него. Работает для SSH, SFTP, RDP и VNC; у промежуточного сервера может быть свой промежуточный."));
        Hint(g, L.T("Протоколы: SSH, Telnet, RDP (встроенный клиент Windows), VNC, SFTP и FTP (двухпанельный файловый менеджер), Local (локальная консоль), Serial (COM-порт)."));

        // Auth
        var a = Page(L.T("Аутентификация"));
        _user = Row(a, L.T("Пользователь:"), new TextBox());
        _domain = Row(a, L.T("Домен (RDP):"), new TextBox());
        _pass = Row(a, L.T("Пароль:"), new TextBox { UseSystemPasswordChar = true });
        _savePass = Wide(a, new CheckBox { Text = L.T("Сохранить пароль (шифруется Windows DPAPI для текущего пользователя)"), AutoSize = true });
        _useKey = Wide(a, new CheckBox { Text = L.T("Аутентификация по ключу (SSH / SFTP)"), AutoSize = true });
        var kp = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        kp.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); kp.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _keyFile = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "%USERPROFILE%\\.ssh\\id_ed25519" };
        var browse = new Button { Text = "…", Width = 32, Height = 24 };
        browse.Click += (_, _) =>
        {
            using var d = new OpenFileDialog { Title = L.T("Закрытый ключ"), InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh"), Filter = L.T("Все файлы|*.*") };
            if (d.ShowDialog(this) == DialogResult.OK) { _keyFile.Text = d.FileName; _useKey.Checked = true; }
        };
        kp.Controls.Add(_keyFile); kp.Controls.Add(browse);
        Row(a, L.T("Файл ключа:"), kp);
        _keyPass = Row(a, L.T("Пароль ключа:"), new TextBox { UseSystemPasswordChar = true });
        _useAgent = Wide(a, new CheckBox { Text = L.T("Ключи из SSH-агента (Bitwarden Desktop, OpenSSH, KeePassXC)"), AutoSize = true });
        _agentFilter = Row(a, L.T("Ключ агента (комментарий):"), new TextBox { PlaceholderText = L.T("часть комментария ключа; пусто — ключи с именем хоста, иначе первые 5") });
        _credSrc = Row(a, L.T("Источник пароля:"), Combo(L.T("RemoteHub (поля выше / запрос)"), "Bitwarden", L.T("Профиль авторизации")));
        _profile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left | AnchorStyles.Right };
        var profEdit = new Button { Text = L.T("Профили…"), AutoSize = true, Height = 24 };
        profEdit.Click += (_, _) => { using var pd = new ProfilesDialog(); pd.ShowDialog(this); FillProfiles(); };
        var profRow = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        profRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); profRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        profRow.Controls.Add(_profile); profRow.Controls.Add(profEdit);
        Row(a, L.T("Профиль:"), profRow);
        _credSrc.SelectedIndexChanged += (_, _) => FillProfiles();
        var bw = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        bw.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bw.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bw.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _bwItem = new TextBox { ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = L.T("авто: по адресу хоста") };
        var pick = new Button { Text = L.T("Выбрать…"), AutoSize = true, Height = 24 };
        var clear = new Button { Text = L.T("Авто"), AutoSize = true, Height = 24 };
        pick.Click += (_, _) =>
        {
            var tmp = new SessionInfo { Host = _host_.Text.Trim(), Name = _name.Text.Trim(), Description = _desc.Text, Protocol = Enum.TryParse<Protocol>(_proto.Text, out var pp) ? pp : Protocol.SSH };
            var it = VaultPickerForm.Pick(this, tmp);
            if (it == null) return;
            _bwItemId = it.Id; _bwItem.Text = it.Name; _credSrc.SelectedIndex = 1;
            if (string.IsNullOrWhiteSpace(_user.Text) && !string.IsNullOrEmpty(it.User)) _user.Text = it.User;
        };
        clear.Click += (_, _) => { _bwItemId = null; _bwItem.Text = ""; };
        bw.Controls.Add(_bwItem); bw.Controls.Add(pick); bw.Controls.Add(clear);
        Row(a, L.T("Запись Bitwarden:"), bw);
        var tagsLink = new LinkLabel { Text = L.T("Как работают теги (ssh-хост, user-логин)…"), AutoSize = true };
        tagsLink.LinkClicked += (_, _) =>
        {
            var tmp = new SessionInfo { Host = _host_.Text.Trim(), Name = _name.Text.Trim(), Description = _desc.Text, Username = _user.Text.Trim(),
                Domain = _domain.Text.Trim(), Protocol = Enum.TryParse<Protocol>(_proto.Text, out var tp) ? tp : Protocol.SSH };
            TagsHelpForm.Show(this, tmp);
        };
        Wide(a, tagsLink);
        Hint(a, L.T("Поддерживаются ключи OpenSSH (RSA, ECDSA, Ed25519) и PuTTY .ppk. Если пароль не сохранён — он будет запрошен при подключении. Для RDP пароль тоже спрашивается окном RemoteHub (окно Windows не используется)."));

        // Terminal
        var t = Page(L.T("Терминал"));
        _enc = Row(t, L.T("Кодировка:"), EditCombo("utf-8", "windows-1251", "koi8-r", "cp866", "iso-8859-1"));
        _termType = Row(t, L.T("Тип терминала:"), EditCombo("xterm-256color", "xterm", "vt100", "linux"));
        _font = Row(t, L.T("Шрифт:"), EditCombo("", "Consolas", "Cascadia Mono", "Cascadia Code", "Courier New", "Lucida Console", "JetBrains Mono", "Fira Code"));
        _fontSize = Row(t, L.T("Размер шрифта (0 = общий):"), Num(0, 48));
        _scheme = Row(t, L.T("Цветовая схема:"), Combo("", "Xshell", "Dark", "Light", "Solarized", "Monokai", "Green"));
        _cursor = Row(t, L.T("Курсор:"), Combo("block", "underline", "bar"));
        _scroll = Row(t, L.T("Буфер прокрутки (строк):"), Num(100, 1000000));
        _keepAlive = Row(t, L.T("Keepalive (сек, 0 = выкл):"), Num(0, 3600));
        _copySel = Wide(t, new CheckBox { Text = L.T("Копировать при выделении"), AutoSize = true });
        _rcPaste = Wide(t, new CheckBox { Text = L.T("Правый клик — вставка (как в PuTTY), иначе контекстное меню"), AutoSize = true });
        _sysmon = Wide(t, new CheckBox { Text = L.T("Показывать нагрузку в строке состояния (Linux-сервер или этот ПК)"), AutoSize = true });
        _startup = Row(t, L.T("Команда после входа:"), new TextBox { Multiline = true, Height = 50 });

        // Local shell
        var l = Page(L.T("Локальная оболочка"));
        _shell = Row(l, L.T("Команда:"), EditCombo("powershell.exe", "pwsh.exe", "cmd.exe", "wsl.exe", "ssh.exe user@host", @"C:\Program Files\Git\bin\bash.exe --login -i"));
        _startDir = Row(l, L.T("Рабочая папка:"), new TextBox());
        var pickTarget = Row(l, "", new Button { Text = L.T("WSL / Docker / Kubernetes…"), AutoSize = true });
        pickTarget.Click += (_, _) =>
        {
            var t = LocalTargetPicker.PickCommand(this);
            if (t == null) return;
            _shell.Text = t.Command;
            if (string.IsNullOrWhiteSpace(_name.Text)) _name.Text = t.Name;
        };

        // Tunnels
        var f = Page(L.T("Туннели SSH"));
        _forwards = Wide(f, new TextBox { Multiline = true, Height = 140, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9.5f), Width = 470 });
        Hint(f, L.T("По одному правилу в строке:\n  L 8080 localhost:80        — локальный проброс\n  L 0.0.0.0:3390 10.0.0.5:3389\n  R 9000 localhost:22         — удалённый проброс\n  D 1080                     — SOCKS-прокси"));

        // RDP
        var r = Page("RDP");
        Wide(r, new SectionLabel(L.T("Отображение")));
        _rdpWin = Row(r, L.T("Размер окна:"), Combo(L.T("Рабочая область (размер вкладки)"), L.T("Весь экран монитора"), L.T("Фиксированный")));
        var wh = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        _rdpW = new NumericUpDown { Minimum = 640, Maximum = 8192, Width = 80, Value = 1920 };
        _rdpH = new NumericUpDown { Minimum = 480, Maximum = 8192, Width = 80, Value = 1080 };
        wh.Controls.Add(_rdpW); wh.Controls.Add(new Label { Text = "×", AutoSize = true, Margin = new Padding(6, 6, 6, 0) }); wh.Controls.Add(_rdpH);
        Row(r, L.T("Ширина × высота:"), wh);
        _rdpWin.SelectedIndexChanged += (_, _) => _rdpW.Enabled = _rdpH.Enabled = _rdpWin.SelectedIndex == 2;
        _rdpResize = Row(r, L.T("При изменении размера:"), Combo(L.T("Менять разрешение на лету"), L.T("Умное переподключение"), L.T("Масштабировать изображение"), L.T("Не менять (полосы прокрутки)")));
        _rdpScale = Row(r, L.T("Масштаб экрана:"), Combo(L.T("Авто (как на этом ПК)"), "100%", "125%", "150%", "175%", "200%", "250%", "300%"));
        _rdpDepth = Row(r, L.T("Качество:"), Combo(L.T("High Color (15 бит)"), L.T("High Color (16 бит)"), L.T("True Color (24 бит)"), L.T("Наивысшее (32 бит)")));
        Hint(r, L.T("«На лету» — как mstsc: разрешение подстраивается под вкладку без переподключения (Windows 8.1 / Server 2012 R2 и новее). ") +
                L.T("«Умное переподключение» — после изменения размера сеанс быстро переподключается с новым разрешением. ") +
                L.T("Масштаб — размер текста и значков на удалённом рабочем столе."));

        Wide(r, new SectionLabel(L.T("Устройства")));
        _rdpKbd = Row(r, L.T("Сочетания клавиш Windows:"), Combo(L.T("На этом компьютере"), L.T("На удалённом компьютере"), L.T("Только в полноэкранном режиме")));
        _rdpClip = Wide(r, new CheckBox { Text = L.T("Общий буфер обмена"), AutoSize = true });
        _rdpDrives = Wide(r, new CheckBox { Text = L.T("Поделиться дисками этого компьютера с удалённым"), AutoSize = true });
        _rdpPrinters = Wide(r, new CheckBox { Text = L.T("Подключать принтеры"), AutoSize = true });

        Wide(r, new SectionLabel(L.T("Звук")));
        _rdpSound = Row(r, L.T("Воспроизведение:"), Combo(L.T("На этом компьютере"), L.T("На удалённом компьютере"), L.T("Не воспроизводить")));
        _rdpMic = Wide(r, new CheckBox { Text = L.T("Запись с этого компьютера (микрофон)"), AutoSize = true });

        Wide(r, new SectionLabel(L.T("Безопасность")));
        _rdpNla = Wide(r, new CheckBox { Text = L.T("Проверка подлинности на уровне сети (NLA / CredSSP)"), AutoSize = true });
        _rdpAdmin = Wide(r, new CheckBox { Text = L.T("Административный сеанс (/admin)"), AutoSize = true });

        // VNC
        var v = Page("VNC");
        _vncScale = Wide(v, new CheckBox { Text = L.T("Масштабировать под размер окна"), AutoSize = true });
        _vncView = Wide(v, new CheckBox { Text = L.T("Только просмотр"), AutoSize = true });
        _vncShared = Wide(v, new CheckBox { Text = L.T("Общий сеанс (не отключать других)"), AutoSize = true });
        Hint(v, L.T("Пароль VNC задаётся на странице «Аутентификация». Кодировки: ZRLE, Hextile, CopyRect, Raw."));

        // FTP / SFTP
        var p = Page(L.T("Файлы (SFTP/FTP)"));
        _ftpEnc = Row(p, L.T("Шифрование FTP:"), Combo("none", "explicit", "implicit"));
        _ftpPassive = Wide(p, new CheckBox { Text = L.T("Пассивный режим FTP"), AutoSize = true });
        _remotePath = Row(p, L.T("Начальная папка:"), new TextBox { PlaceholderText = L.T("домашняя по умолчанию") });

        // Serial
        var sp = Page(L.T("Последовательный порт"));
        _com = Row(sp, L.T("Порт:"), EditCombo(SafePorts()));
        _baud = Row(sp, L.T("Скорость:"), Num(50, 4000000));
        _dataBits = Row(sp, L.T("Биты данных:"), Num(5, 8));
        _parity = Row(sp, L.T("Чётность:"), Combo(Enum.GetNames<Parity>()));
        _stop = Row(sp, L.T("Стоп-биты:"), Combo("One", "OnePointFive", "Two"));
    }

    static string[] SafePorts() { try { return SerialPort.GetPortNames(); } catch { return Array.Empty<string>(); } }

    void UpdateCats()
    {
        var p = Enum.TryParse<Protocol>(_proto.Text, out var x) ? x : Protocol.SSH;
        var sel = _cats.SelectedItem as string;
        var list = new List<string> { L.T("Соединение") };
        if (p is not (Protocol.Local or Protocol.Serial or Protocol.Telnet)) list.Add(L.T("Аутентификация"));
        if (ProtocolInfo.IsTerminal(p)) list.Add(L.T("Терминал"));
        if (p == Protocol.Local) list.Add(L.T("Локальная оболочка"));
        if (p == Protocol.SSH) list.Add(L.T("Туннели SSH"));
        if (p == Protocol.RDP) list.Add("RDP");
        if (p == Protocol.VNC) list.Add("VNC");
        if (p is Protocol.SFTP or Protocol.FTP) list.Add(L.T("Файлы (SFTP/FTP)"));
        if (p == Protocol.Serial) list.Add(L.T("Последовательный порт"));
        _cats.Items.Clear();
        _cats.Items.AddRange(list.ToArray());
        _cats.SelectedItem = list.Contains(sel) ? sel : list[0];
        _host_.Enabled = ProtocolInfo.NeedsHost(p);
        _port.Enabled = ProtocolInfo.NeedsHost(p);
        _domain.Enabled = p == Protocol.RDP;
        _jump.Enabled = p is Protocol.SSH or Protocol.SFTP or Protocol.RDP or Protocol.VNC;
        _useKey.Enabled = _keyFile.Enabled = _keyPass.Enabled = _useAgent.Enabled = _agentFilter.Enabled = p is Protocol.SSH or Protocol.SFTP;
    }

    void ShowPage(string name)
    {
        if (name == null || !_pages.TryGetValue(name, out var page)) return;
        _host.Controls.Clear();
        _host.Controls.Add(page);
        // colours are applied once the page sits in the host, so it inherits the host background
        Theme.Apply(page);
        Theme.MatchBackground(page, _host.BackColor);
        page.PerformLayout();
        page.Invalidate(true);
        // WinForms selects the whole text of an editable combo when it is laid out: no blue text in fields without focus
        if (IsHandleCreated) BeginInvoke(() => Unselect(page));
    }

    static void Unselect(Control root)
    {
        foreach (Control c in root.Controls)
        {
            if (c is ComboBox { DropDownStyle: ComboBoxStyle.DropDown } cb && !cb.Focused && cb.IsHandleCreated) cb.SelectionLength = 0;
            if (c.HasChildren) Unselect(c);
        }
    }

    static void SetCombo(ComboBox c, string value)
    {
        if (c.DropDownStyle == ComboBoxStyle.DropDownList)
        {
            int i = c.Items.IndexOf(value ?? "");
            c.SelectedIndex = i >= 0 ? i : (c.Items.Count > 0 ? 0 : -1);
        }
        else c.Text = value ?? "";
    }

    void Load_()
    {
        var s = _s;
        _name.Text = s.Name;
        SetCombo(_proto, s.Protocol.ToString());
        _host_.Text = s.Host; _port.Value = Math.Clamp(s.Port, 0, 65535); _desc.Text = s.Description;
        _user.Text = s.Username; _domain.Text = s.Domain;
        var pw = s.Password;
        _pass.Text = pw ?? ""; _savePass.Checked = !string.IsNullOrEmpty(pw);
        _useKey.Checked = s.UseKey; _keyFile.Text = s.KeyFile; _keyPass.Text = s.KeyPassphrase ?? "";
        _useAgent.Checked = s.UseAgent; _agentFilter.Text = s.AgentKeyFilter ?? "";
        // the session's profile must be known before the source switch fills the list
        _profileId = s.CredProfileId;
        FillJumps(s);
        _credSrc.SelectedIndex = s.CredSource switch { "bitwarden" => 1, "profile" => 2, _ => 0 };
        _bwItemId = s.BitwardenItemId; _bwItem.Text = s.BitwardenItemName ?? "";
        FillProfiles();
        SetCombo(_enc, s.Encoding); SetCombo(_termType, s.TerminalType); SetCombo(_font, s.FontFamily);
        _fontSize.Value = Math.Clamp(s.FontSize, 0, 48); SetCombo(_scheme, s.ColorScheme); SetCombo(_cursor, s.CursorStyle);
        _scroll.Value = Math.Clamp(s.Scrollback, 100, 1000000); _keepAlive.Value = Math.Clamp(s.KeepAliveSec, 0, 3600);
        _copySel.Checked = s.CopyOnSelect; _rcPaste.Checked = s.RightClickPaste; _sysmon.Checked = s.SysMonitor;
        _startup.Text = s.StartupCommand;
        SetCombo(_shell, s.LocalShell); _startDir.Text = s.StartDirectory;
        _forwards.Text = string.Join(Environment.NewLine, s.Forwards);
        if (s.RdpResolution == "fullscreen") _rdpWin.SelectedIndex = 1;
        else if (s.RdpResolution?.Split('x') is { Length: 2 } wp && int.TryParse(wp[0], out var rw) && int.TryParse(wp[1], out var rh))
        {
            _rdpWin.SelectedIndex = 2;
            _rdpW.Value = Math.Clamp(rw, (int)_rdpW.Minimum, (int)_rdpW.Maximum);
            _rdpH.Value = Math.Clamp(rh, (int)_rdpH.Minimum, (int)_rdpH.Maximum);
        }
        else _rdpWin.SelectedIndex = 0;
        _rdpW.Enabled = _rdpH.Enabled = _rdpWin.SelectedIndex == 2;
        _rdpResize.SelectedIndex = Math.Max(0, Array.IndexOf(RdpResizeModes, s.RdpResize ?? "dynamic"));
        _rdpScale.SelectedIndex = Math.Max(0, Array.IndexOf(RdpScales, s.RdpScale));
        _rdpDepth.SelectedIndex = Math.Max(0, Array.IndexOf(RdpDepths, s.RdpColorDepth) is var di and >= 0 ? di : 3);
        _rdpMic.Checked = s.RdpMicrophone;
        _rdpSound.SelectedIndex = Math.Clamp(s.RdpSound, 0, 2); _rdpKbd.SelectedIndex = Math.Clamp(s.RdpKeyboardHook, 0, 2);
        _rdpClip.Checked = s.RdpClipboard; _rdpDrives.Checked = s.RdpDrives; _rdpPrinters.Checked = s.RdpPrinters; _rdpNla.Checked = s.RdpNla; _rdpAdmin.Checked = s.RdpAdmin;
        _vncScale.Checked = s.VncScale; _vncView.Checked = s.VncViewOnly; _vncShared.Checked = s.VncShared;
        SetCombo(_ftpEnc, s.FtpEncryption); _ftpPassive.Checked = s.FtpPassive; _remotePath.Text = s.RemoteStartPath;
        SetCombo(_com, s.SerialPort); _baud.Value = Math.Clamp(s.BaudRate, 50, 4000000); _dataBits.Value = Math.Clamp(s.DataBits, 5, 8);
        SetCombo(_parity, s.Parity); SetCombo(_stop, s.StopBits);
    }

    void FillJumps(SessionInfo s)
    {
        _jump.Items.Clear();
        _jump.Items.Add(new JumpItem { Id = null, Text = L.T("(напрямую)") });
        // any saved SSH session except this one and the ones that already go through it (no loops)
        bool ThroughThis(SessionInfo x)
        {
            var cur = x;
            for (int i = 0; cur != null && i <= Sessions.JumpTunnel.MaxDepth + 1; i++, cur = Sessions.JumpTunnel.JumpOf(cur))
                if (cur.Id == s.Id) return true;
            return false;
        }
        foreach (var x in Store.Root.AllSessions().Where(x => x.Protocol == Protocol.SSH && !ThroughThis(x)).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            _jump.Items.Add(new JumpItem { Id = x.Id, Text = $"{x.Name}  ({(string.IsNullOrEmpty(x.Username) ? "" : x.Username + "@")}{x.Host})" });
        _jump.SelectedIndex = 0;
        for (int i = 1; i < _jump.Items.Count; i++)
            if (((JumpItem)_jump.Items[i]).Id == s.JumpSessionId) { _jump.SelectedIndex = i; break; }
        if (_jump.SelectedIndex == 0 && !string.IsNullOrEmpty(s.JumpSessionId))
        {
            _jump.Items.Add(new JumpItem { Id = s.JumpSessionId, Text = L.T("(сессия не найдена)") });
            _jump.SelectedIndex = _jump.Items.Count - 1;
        }
    }

    bool Commit()
    {
        var p = Enum.Parse<Protocol>(_proto.Text);
        if (ProtocolInfo.NeedsHost(p) && string.IsNullOrWhiteSpace(_host_.Text))
        {
            _cats.SelectedIndex = 0; _host_.Focus();
            MessageBox.Show(this, L.T("Укажите хост."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        var s = _s;
        s.Protocol = p;
        s.Host = _host_.Text.Trim();
        s.Name = string.IsNullOrWhiteSpace(_name.Text) ? (p == Protocol.Local ? _shell.Text : s.Host) : _name.Text.Trim();
        s.Port = (int)_port.Value; s.Description = _desc.Text;
        s.Username = _user.Text.Trim(); s.Domain = _domain.Text.Trim();
        if (_savePass.Checked && _pass.Text.Length > 0) s.Password = _pass.Text;
        else { s.PasswordEnc = null; s.RuntimePassword = _pass.Text.Length > 0 ? _pass.Text : null; }
        s.UseKey = _useKey.Checked; s.KeyFile = _keyFile.Text.Trim(); s.KeyPassphrase = _keyPass.Text.Length > 0 ? _keyPass.Text : null;
        s.UseAgent = _useAgent.Checked; s.AgentKeyFilter = _agentFilter.Text.Trim();
        s.CredSource = _credSrc.SelectedIndex switch { 1 => "bitwarden", 2 => "profile", _ => "" };
        // keep the stored profile when another source is chosen, so switching back restores it
        if (_credSrc.SelectedIndex == 2) s.CredProfileId = (_profile.SelectedItem as ProfItem)?.Id;
        s.BitwardenItemId = _bwItemId; s.BitwardenItemName = string.IsNullOrEmpty(_bwItemId) ? null : _bwItem.Text;
        s.Encoding = string.IsNullOrWhiteSpace(_enc.Text) ? "utf-8" : _enc.Text.Trim(); s.TerminalType = _termType.Text.Trim();
        s.FontFamily = _font.Text.Trim(); s.FontSize = (int)_fontSize.Value; s.ColorScheme = _scheme.Text; s.CursorStyle = _cursor.Text;
        s.Scrollback = (int)_scroll.Value; s.KeepAliveSec = (int)_keepAlive.Value;
        s.CopyOnSelect = _copySel.Checked; s.RightClickPaste = _rcPaste.Checked; s.SysMonitor = _sysmon.Checked;
        s.StartupCommand = _startup.Text;
        s.LocalShell = string.IsNullOrWhiteSpace(_shell.Text) ? "powershell.exe" : _shell.Text.Trim(); s.StartDirectory = _startDir.Text.Trim();
        s.JumpSessionId = _jump.Enabled ? (_jump.SelectedItem as JumpItem)?.Id : null;
        s.Forwards = _forwards.Lines.Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        s.RdpResolution = _rdpWin.SelectedIndex switch { 1 => "fullscreen", 2 => $"{(int)_rdpW.Value}x{(int)_rdpH.Value}", _ => "fit" };
        s.RdpResize = RdpResizeModes[Math.Max(0, _rdpResize.SelectedIndex)];
        s.RdpScale = RdpScales[Math.Max(0, _rdpScale.SelectedIndex)];
        s.RdpColorDepth = RdpDepths[Math.Max(0, _rdpDepth.SelectedIndex)];
        s.RdpMicrophone = _rdpMic.Checked;
        s.RdpSound = _rdpSound.SelectedIndex; s.RdpKeyboardHook = _rdpKbd.SelectedIndex;
        s.RdpClipboard = _rdpClip.Checked; s.RdpDrives = _rdpDrives.Checked; s.RdpPrinters = _rdpPrinters.Checked; s.RdpNla = _rdpNla.Checked; s.RdpAdmin = _rdpAdmin.Checked;
        s.VncScale = _vncScale.Checked; s.VncViewOnly = _vncView.Checked; s.VncShared = _vncShared.Checked;
        s.FtpEncryption = _ftpEnc.Text; s.FtpPassive = _ftpPassive.Checked; s.RemoteStartPath = _remotePath.Text.Trim();
        s.SerialPort = _com.Text.Trim(); s.BaudRate = (int)_baud.Value; s.DataBits = (int)_dataBits.Value; s.Parity = _parity.Text; s.StopBits = _stop.Text;
        try { ProfileEngine.AddHostTag(s); } catch { }   // the bound profile learns this server's address as a tag
        return true;
    }
}
