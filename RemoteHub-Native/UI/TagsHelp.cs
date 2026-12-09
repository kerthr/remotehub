using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Explains Bitwarden tags and (for a session) lists the exact tags that will match it.</summary>
public sealed class TagsHelpForm : Form
{
    public TagsHelpForm(SessionInfo s = null)
    {
        Text = "Теги Bitwarden";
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

        H("Зачем нужны теги");
        P("Тег связывает запись Bitwarden с сервером. Запись с подходящим тегом выбирается автоматически при подключении " +
          "(если в свойствах сессии источник пароля — Bitwarden) и стоит первой со звёздочкой ★ в окне выбора записи.\n");
        H("Куда писать");
        P("В заметки записи, в её название или в пользовательское поле (например, поле «tags»). " +
          "Тегов может быть несколько — через пробел, запятую или с новой строки. Регистр букв не важен. " +
          "Теги можно писать и в описании сессии RemoteHub.\n");
        H("Виды тегов");
        C("ssh-172.16.10.10", "любой пользователь этого хоста (протокол-хост)");
        C("rdp-srv-term2", "по имени сессии вместо адреса");
        C("ssh-root@172.16.10.10", "точный: этот пользователь на этом хосте");
        C(@"rdp-CORP\ivanov@172.16.10.33", "точный, с доменом");
        C("user-root", "пользователь root на любом хосте и в любом домене");
        C("user-ivanov@corp.lan", "пользователь только из этого домена");
        C(@"user-CORP\ivanov", "то же, другая запись домена");
        C("ssh-172.16.10.10 user-root", "теги можно сочетать");
        P("\nПротокол в теге: ssh, sftp, rdp, vnc, ftp, telnet. Для SSH подходят и теги sftp-…, и наоборот.\n");
        H("Порядок в окне выбора");
        P("1. Точный тег пользователь@хост (с совпавшим доменом — выше, чем без домена).\n" +
          "2. Тег хоста, и пользователь совпадает (тег user-… или логин записи; с доменом — выше).\n" +
          "3. Просто тег хоста.\n" +
          "4. Совпадение адреса записи (ssh://172.16.10.10, rdp://…).\n" +
          "5. Только тег user-… (без хоста).\n" +
          "6. Остальные записи.\n");
        H("Домен");
        P("• Домен сессии берётся из поля «Домен» или из логина вида «DOMAIN\\ivanov» / «ivanov@domain».\n" +
          "• Короткое и полное имя считаются одним доменом: CORP = corp.lan. Регистр не важен.\n" +
          "• Тег без домена (user-ivanov) подходит пользователю ivanov в любом домене, но стоит ниже тега с совпавшим доменом.\n" +
          "• Тег с другим доменом (user-ivanov@other.lan для сессии в corp.lan) пользователя не подтверждает.\n" +
          "• Логин записи вида «CORP\\ivanov» сравнивается так же.\n");
        H("Важно");
        P("• Если в сессии логин не указан, теги пользователя не учитываются, а логин подставится из выбранной записи.\n" +
          "• Одного тега user-… недостаточно для автоматического выбора пароля — нужен тег хоста или совпадение адреса.\n" +
          "• Если сессия привязана к конкретной записи (кнопка «Выбрать…» в свойствах), теги не нужны — используется она.");

        Controls.Add(text);
        text.SelectionStart = 0; text.SelectionLength = 0;
        Shown += (_, _) => { text.SelectionStart = 0; text.ScrollToCaret(); };

        if (s != null)
        {
            var t = Bitwarden.TagsOf(s);
            var tags = t.Exact.Concat(t.Host).Concat(t.User).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var panel = new Panel { Dock = DockStyle.Top, Height = 92, Padding = new Padding(10, 8, 10, 6) };
            var cap = new Label { Text = $"Теги для сессии «{(string.IsNullOrEmpty(s.Name) ? s.Host : s.Name)}»:", Dock = DockStyle.Top, Height = 20, Font = bold };
            var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = mono, Text = string.Join(" ", tags), ScrollBars = ScrollBars.Vertical };
            var copy = new Button { Text = "Копировать", Dock = DockStyle.Right, Width = 100 };
            copy.Click += (_, _) => { try { Clipboard.SetText(box.Text); copy.Text = "Скопировано"; } catch { } };
            var row = new Panel { Dock = DockStyle.Fill };
            row.Controls.Add(box); row.Controls.Add(copy);
            panel.Controls.Add(row); panel.Controls.Add(cap);
            Controls.Add(panel);
            if (string.IsNullOrEmpty(t.Login))
                cap.Text += "  (логин не указан — тегов пользователя нет)";
        }

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var ok = new Button { Text = "Закрыть", DialogResult = DialogResult.OK, Size = new Size(90, 28) };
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
