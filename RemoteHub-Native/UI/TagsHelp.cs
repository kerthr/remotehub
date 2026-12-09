using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Explains Bitwarden tags and (for a session) lists the exact tags that will match it.</summary>
public sealed class TagsHelpForm : Form
{
    public TagsHelpForm(SessionInfo s = null)
    {
        Text = L.T("Теги Bitwarden");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(640, s != null ? 600 : 520);
        MinimumSize = new Size(520, 400);

        var text = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical, Font = new Font("Segoe UI", 9.5f)
        };
        var bold = new Font("Segoe UI", 10f, FontStyle.Bold);
        var mono = new Font("Consolas", 9.5f);
        void H(string t) { text.SelectionFont = bold; text.AppendText(t + "\n"); }
        void P(string t) { text.SelectionFont = text.Font; text.AppendText(t + "\n"); }
        void C(string code, string desc)
        {
            text.SelectionFont = mono; text.AppendText("  " + code.PadRight(30));
            text.SelectionFont = text.Font; text.AppendText(desc + "\n");
        }

        H(L.T("Зачем нужны теги"));
        P(L.T("Тег связывает запись Bitwarden с сервером. Запись с подходящим тегом выбирается автоматически при подключении ") +
          L.T("(если в свойствах сессии источник пароля — Bitwarden) и стоит первой со звёздочкой ★ в окне выбора записи.\n"));
        H(L.T("Куда писать"));
        P(L.T("В заметки записи, в её название или в пользовательское поле (например, поле «tags»). ") +
          L.T("Тегов может быть несколько — через пробел, запятую или с новой строки. Регистр букв не важен. ") +
          L.T("Теги можно писать и в описании сессии RemoteHub.\n"));
        H(L.T("Виды тегов"));
        C("ssh-172.16.10.10", L.T("любой пользователь этого хоста (протокол-хост)"));
        C("rdp-srv-term2", L.T("по имени сессии вместо адреса"));
        C("ssh-root@172.16.10.10", L.T("точный: этот пользователь на этом хосте"));
        C(@"rdp-CORP\ivanov@172.16.10.33", L.T("точный, с доменом"));
        C("user-root", L.T("пользователь root на любом хосте и в любом домене"));
        C("user-ivanov@corp.lan", L.T("пользователь только из этого домена"));
        C(@"user-CORP\ivanov", L.T("то же, другая запись домена"));
        C("ssh-172.16.10.10 user-root", L.T("теги можно сочетать"));
        P(L.T("\nПротокол в теге: ssh, sftp, rdp, vnc, ftp, telnet. Для SSH подходят и теги sftp-…, и наоборот.\n"));
        H(L.T("Порядок в окне выбора"));
        P(L.T("1. Точный тег пользователь@хост (с совпавшим доменом — выше, чем без домена).\n") +
          L.T("2. Тег хоста, и пользователь совпадает (тег user-… или логин записи; с доменом — выше).\n") +
          L.T("3. Просто тег хоста.\n") +
          L.T("4. Совпадение адреса записи (ssh://172.16.10.10, rdp://…).\n") +
          L.T("5. Только тег user-… (без хоста).\n") +
          L.T("6. Остальные записи.\n"));
        H(L.T("Домен"));
        P(L.T("• Домен сессии берётся из поля «Домен» или из логина вида «DOMAIN\\ivanov» / «ivanov@domain».\n") +
          L.T("• Короткое и полное имя считаются одним доменом: CORP = corp.lan. Регистр не важен.\n") +
          L.T("• Тег без домена (user-ivanov) подходит пользователю ivanov в любом домене, но стоит ниже тега с совпавшим доменом.\n") +
          L.T("• Тег с другим доменом (user-ivanov@other.lan для сессии в corp.lan) пользователя не подтверждает.\n") +
          L.T("• Логин записи вида «CORP\\ivanov» сравнивается так же.\n"));
        H(L.T("Важно"));
        P(L.T("• Если в сессии логин не указан, теги пользователя не учитываются, а логин подставится из выбранной записи.\n") +
          L.T("• Одного тега user-… недостаточно для автоматического выбора пароля — нужен тег хоста или совпадение адреса.\n") +
          L.T("• Если сессия привязана к конкретной записи (кнопка «Выбрать…» в свойствах), теги не нужны — используется она."));

        Controls.Add(text);
        text.SelectionStart = 0; text.SelectionLength = 0;
        Shown += (_, _) => { text.SelectionStart = 0; text.ScrollToCaret(); };

        if (s != null)
        {
            var t = Bitwarden.TagsOf(s);
            var tags = t.Exact.Concat(t.Host).Concat(t.User).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var panel = new Panel { Dock = DockStyle.Top, Height = 92, Padding = new Padding(10, 8, 10, 6) };
            var cap = new Label { Text = L.F("Теги для сессии «{0}»:", (string.IsNullOrEmpty(s.Name) ? s.Host : s.Name)), Dock = DockStyle.Top, Height = 20, Font = bold };
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = mono, Text = string.Join(" ", tags), ScrollBars = ScrollBars.Vertical };
            var copy = new Button { Text = L.T("Копировать"), Dock = DockStyle.Right, Width = 100 };
            copy.Click += (_, _) => { try { Clipboard.SetText(box.Text); copy.Text = L.T("Скопировано"); } catch { } };
            var row = new Panel { Dock = DockStyle.Fill };
            row.Controls.Add(box); row.Controls.Add(copy);
            panel.Controls.Add(row); panel.Controls.Add(cap);
            Controls.Add(panel);
            if (string.IsNullOrEmpty(t.Login))
                cap.Text += L.T("  (логин не указан — тегов пользователя нет)");
        }

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var ok = new Button { Text = L.T("Закрыть"), DialogResult = DialogResult.OK, Size = new Size(90, 28) };
        bottom.Controls.Add(ok);
        AcceptButton = ok; CancelButton = ok;
        Controls.Add(bottom);
        Theme.Apply(this);
        text.BackColor = Theme.Panel; text.ForeColor = Theme.Text;
    }

    public static void Show(IWin32Window owner, SessionInfo s = null)
    {
        using var f = new TagsHelpForm(s);
        f.ShowDialog(owner);
    }
}
