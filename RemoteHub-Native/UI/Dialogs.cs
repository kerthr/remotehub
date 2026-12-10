namespace RemoteHub.UI;

public static class Dialogs
{
    static Form Owner => Program.MainWin;

    public static string Input(string title, string prompt, bool password = false, string initial = "")
    {
        using var f = MakeForm(title, 380);
        var lbl = new Label { Text = prompt, AutoSize = true, Location = new Point(12, 12), MaximumSize = new Size(350, 0) };
        var tb = new TextBox { Location = new Point(12, 12 + LabelHeight(lbl) + 8), Width = 350, Text = initial, UseSystemPasswordChar = password };
        f.Controls.Add(lbl); f.Controls.Add(tb);
        AddButtons(f, tb.Bottom + 14);
        Theme.Apply(f);
        f.Shown += (_, _) => { tb.Focus(); tb.SelectAll(); };
        return f.ShowDialog(Owner) == DialogResult.OK ? tb.Text : null;
    }

    public static (string password, bool save)? Password(string prompt, bool allowSave)
    {
        using var f = MakeForm(L.T("Пароль"), 380);
        var lbl = new Label { Text = prompt, AutoSize = true, Location = new Point(12, 12), MaximumSize = new Size(350, 0) };
        // a long prompt wraps: the field goes under the whole text, not at a fixed height
        var tb = new TextBox { Location = new Point(12, 12 + LabelHeight(lbl) + 8), Width = 350, UseSystemPasswordChar = true };
        var cb = new CheckBox { Text = L.T("Сохранить пароль (шифруется для текущего пользователя Windows)"), AutoSize = true, Location = new Point(12, tb.Bottom + 8), Visible = allowSave };
        f.Controls.AddRange(new Control[] { lbl, tb, cb });
        AddButtons(f, (allowSave ? cb.Top + 30 : tb.Bottom + 14));
        Theme.Apply(f);
        f.Shown += (_, _) => tb.Focus();
        return f.ShowDialog(Owner) == DialogResult.OK ? (tb.Text, cb.Checked) : null;
    }

    /// <summary>Height of a wrapping label before it is laid out (AutoSize has not run yet).</summary>
    static int LabelHeight(Label l) => l.GetPreferredSize(new Size(l.MaximumSize.Width, 0)).Height;

    static Form MakeForm(string title, int width) => new()
    {
        Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
        StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(width, 120), ShowInTaskbar = false,
        Font = new Font("Segoe UI", 9f), AutoScaleMode = AutoScaleMode.Dpi
    };

    static void AddButtons(Form f, int top)
    {
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Size = new Size(85, 27), Location = new Point(f.ClientSize.Width - 186, top) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(85, 27), Location = new Point(f.ClientSize.Width - 95, top) };
        f.Controls.Add(ok); f.Controls.Add(cancel);
        f.AcceptButton = ok; f.CancelButton = cancel;
        f.ClientSize = new Size(f.ClientSize.Width, top + 40);
    }

    // ---- thread-safe helpers for worker threads

    public static T InvokeUI<T>(Func<T> fn)
    {
        var o = Owner;
        if (o == null || !o.InvokeRequired) return fn();
        return (T)o.Invoke(fn);
    }

    public static void InvokeUI(Action a)
    {
        var o = Owner;
        if (o == null || !o.InvokeRequired) a();
        else o.Invoke(a);
    }

    public static string InvokeInput(string title, string prompt, bool password) => InvokeUI(() => Input(title, prompt, password));

    public static DialogResult InvokeAsk(string text, MessageBoxIcon icon) => InvokeUI(() =>
    {
        using var f = MakeForm(L.T("Проверка ключа сервера"), 480);
        var lbl = new Label { Text = text, AutoSize = true, Location = new Point(12, 12), MaximumSize = new Size(456, 0), Font = new Font("Segoe UI", 9f) };
        f.Controls.Add(lbl);
        int top = lbl.Bottom + 16;
        var yes = new Button { Text = L.T("Принять и сохранить"), DialogResult = DialogResult.Yes, Size = new Size(150, 27), Location = new Point(12, top) };
        var once = new Button { Text = L.T("Только сейчас"), DialogResult = DialogResult.No, Size = new Size(120, 27), Location = new Point(168, top) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(90, 27), Location = new Point(378, top) };
        f.Controls.AddRange(new Control[] { yes, once, cancel });
        f.CancelButton = cancel;
        f.ClientSize = new Size(480, top + 40);
        if (icon == MessageBoxIcon.Warning) lbl.ForeColor = Color.Firebrick;
        Theme.Apply(f);
        if (icon == MessageBoxIcon.Warning) lbl.ForeColor = Color.IndianRed;
        // a changed key is a possible attack: Enter must not accept it
        var def = icon == MessageBoxIcon.Warning ? cancel : yes;
        f.Shown += (_, _) => def.Focus();
        return f.ShowDialog(Owner);
    });

    /// <summary>
    /// Yes/no question with custom button texts; thread-safe. With <paramref name="defaultNo"/> Enter answers "no".
    /// </summary>
    /// <param name="onTop">Shown above all windows: for questions that come while the user works in another program (an editor).</param>
    public static bool Confirm(string title, string text, string yesText, string noText, bool defaultNo, bool warning = true, bool onTop = false) => InvokeUI(() =>
    {
        using var f = MakeForm(title, 500);
        var lbl = new Label { Text = text, AutoSize = true, Location = new Point(12, 12), MaximumSize = new Size(476, 0), Font = new Font("Segoe UI", 9f) };
        f.Controls.Add(lbl);
        int top = lbl.Bottom + 16;
        var yes = new Button { Text = yesText, DialogResult = DialogResult.Yes, AutoSize = true, MinimumSize = new Size(110, 27) };
        var no = new Button { Text = noText, DialogResult = DialogResult.No, AutoSize = true, MinimumSize = new Size(110, 27) };
        f.Controls.Add(yes); f.Controls.Add(no);
        no.Location = new Point(500 - 12 - no.PreferredSize.Width, top);
        yes.Location = new Point(no.Left - 8 - yes.PreferredSize.Width, top);
        f.CancelButton = no;
        f.ClientSize = new Size(500, top + 40);
        Theme.Apply(f);
        if (warning) lbl.ForeColor = Color.IndianRed;
        var def = defaultNo ? no : yes;
        f.Shown += (_, _) => { if (onTop) f.Activate(); def.Focus(); };
        f.TopMost = onTop;
        return f.ShowDialog(Owner) == DialogResult.Yes;
    });
}
