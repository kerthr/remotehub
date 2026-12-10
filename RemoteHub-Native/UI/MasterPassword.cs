using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Unlock prompt and the settings window of the optional master password.</summary>
public static class MasterPassword
{
    static bool _prompting;

    /// <summary>Hooks the unlock prompt and the idle-lock timer. Call once on the UI thread.</summary>
    public static void Init(Form main)
    {
        Secret.UnlockPrompt = () => Dialogs.InvokeUI(() => PromptUnlock(null));
        var t = new System.Windows.Forms.Timer { Interval = 30_000 };
        t.Tick += (_, _) => Secret.LockIfIdle();
        t.Start();
        main.FormClosed += (_, _) => { t.Dispose(); Secret.Lock(); };
    }

    /// <summary>Asks for the master password until it is right or the user cancels.</summary>
    public static bool PromptUnlock(string reason)
    {
        if (Secret.Unlocked) return true;
        if (!Secret.MasterEnabled || _prompting) return false;
        _prompting = true;
        try
        {
            string err = null;
            for (int i = 0; i < 10; i++)
            {
                var r = Dialogs.Password((reason ?? L.T("Сохранённые пароли защищены мастер-паролем RemoteHub.\nВведите мастер-пароль:")) +
                                         (err == null ? "" : "\n\n" + err), false);
                if (r == null) return false;
                Cursor.Current = Cursors.WaitCursor;
                bool ok = Secret.TryUnlock(r.Value.password);
                Cursor.Current = Cursors.Default;
                if (ok) return true;
                err = L.T("Неверный мастер-пароль.");
            }
            return false;
        }
        finally { _prompting = false; }
    }

    /// <summary>The "Master password" window (Tools menu).</summary>
    public static void ShowSettings(IWin32Window owner)
    {
        using var f = new Form
        {
            Text = L.T("Мастер-пароль"), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, Font = new Font("Segoe UI", 9f),
            AutoScaleMode = AutoScaleMode.Dpi, ClientSize = new Size(520, 300)
        };
        var info = new Label { Location = new Point(14, 12), AutoSize = true, MaximumSize = new Size(492, 0) };
        var state = new Label { Location = new Point(14, 0), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
        var enable = new Button { Text = L.T("Задать мастер-пароль…"), AutoSize = true, MinimumSize = new Size(0, 28) };
        var change = new Button { Text = L.T("Сменить…"), AutoSize = true, MinimumSize = new Size(0, 28) };
        var disable = new Button { Text = L.T("Отключить…"), AutoSize = true, MinimumSize = new Size(0, 28) };
        var lockNow = new Button { Text = L.T("Заблокировать сейчас"), AutoSize = true, MinimumSize = new Size(0, 28) };
        var unlock = new Button { Text = L.T("Разблокировать…"), AutoSize = true, MinimumSize = new Size(0, 28) };
        var lblIdle = new Label { Text = L.T("Блокировать через (мин простоя, 0 — до закрытия программы):"), AutoSize = true };
        var idle = new NumericUpDown { Minimum = 0, Maximum = 1440, Width = 70, Value = Math.Clamp(Store.Settings.MasterLockMinutes, 0, 1440) };
        var close = new Button { Text = L.T("Закрыть"), DialogResult = DialogResult.Cancel, Size = new Size(95, 28) };
        f.Controls.AddRange(new Control[] { info, state, enable, change, disable, lockNow, unlock, lblIdle, idle, close });
        f.CancelButton = close;

        info.Text = L.T("Без мастер-пароля сохранённые пароли зашифрованы только средствами Windows (DPAPI): ") +
                    L.T("их может расшифровать любая программа, запущенная под вашей учётной записью (например, вирус-стилер).\n\n") +
                    L.T("С мастер-паролем пароли дополнительно шифруются ключом, который открывается только мастер-паролем. ") +
                    L.T("Его спросят при первом подключении после запуска (или после блокировки). ") +
                    L.T("Забытый мастер-пароль не восстановить — сохранённые пароли придётся ввести заново.");

        void Layout()
        {
            bool on = Secret.MasterEnabled, open = Secret.Unlocked;
            int S(int v) => f.LogicalToDeviceUnits(v);
            int W = S(520);
            info.MaximumSize = new Size(W - S(28), 0);
            info.Location = new Point(S(14), S(12));
            state.Left = S(14);
            state.Top = info.Bottom + S(14);
            state.Text = !on ? L.T("Мастер-пароль не задан") : open ? L.T("Мастер-пароль задан · пароли разблокированы") : L.T("Мастер-пароль задан · пароли заблокированы");
            state.ForeColor = on ? Theme.Accent : Theme.TextDim;
            int y = state.Bottom + S(12), x = S(14);
            foreach (var b in new[] { enable, unlock, change, lockNow, disable })
            {
                b.Visible = b == enable ? !on : b == unlock ? on && !open : on && open;
                if (!b.Visible) continue;
                b.Location = new Point(x, y); x += b.Width + S(8);
            }
            y += S(40);
            lblIdle.Visible = idle.Visible = on;
            lblIdle.Location = new Point(S(14), y + S(3)); idle.Location = new Point(lblIdle.Right + S(8), y);
            if (on) y += S(36);
            close.Location = new Point(W - S(14) - close.Width, y + S(6));
            f.ClientSize = new Size(W, close.Bottom + S(14));
        }

        enable.Click += (_, _) =>
        {
            var pw = AskNew(f, L.T("Новый мастер-пароль"));
            if (pw == null) return;
            try
            {
                Cursor.Current = Cursors.WaitCursor;
                int n = Secret.Enable(pw);
                MessageBox.Show(f, L.F("Мастер-пароль задан. Перешифровано сохранённых паролей: {0}.", n), L.T("Мастер-пароль"));
            }
            catch (Exception ex) { MessageBox.Show(f, ex.Message, L.T("Мастер-пароль"), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            finally { Cursor.Current = Cursors.Default; }
            Layout();
        };
        unlock.Click += (_, _) => { PromptUnlock(null); Layout(); };
        lockNow.Click += (_, _) => { Secret.Lock(); Layout(); };
        change.Click += (_, _) =>
        {
            // confirm the current one even while unlocked: someone at an unlocked PC must not change it
            Secret.Lock();
            if (!PromptUnlock(L.T("Введите ТЕКУЩИЙ мастер-пароль:"))) { Layout(); return; }
            var pw = AskNew(f, L.T("Новый мастер-пароль"));
            if (pw != null) { Secret.Change(pw); MessageBox.Show(f, L.T("Мастер-пароль изменён."), L.T("Мастер-пароль")); }
            Layout();
        };
        disable.Click += (_, _) =>
        {
            if (MessageBox.Show(f, L.T("Отключить мастер-пароль? Сохранённые пароли снова будут защищены только шифрованием Windows."),
                    L.T("Мастер-пароль"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            Secret.Lock();
            if (!PromptUnlock(L.T("Введите мастер-пароль, чтобы отключить его:"))) { Layout(); return; }
            try { int n = Secret.Disable(); MessageBox.Show(f, L.F("Мастер-пароль отключён. Перешифровано паролей: {0}.", n), L.T("Мастер-пароль")); }
            catch (Exception ex) { MessageBox.Show(f, ex.Message, L.T("Мастер-пароль")); }
            Layout();
        };
        idle.ValueChanged += (_, _) => { Store.Settings.MasterLockMinutes = (int)idle.Value; Store.SaveSettings(); };

        Theme.Apply(f);
        f.Load += (_, _) => Layout();      // after the DPI scaling, so sizes and positions agree
        f.ShowDialog(owner);
    }

    /// <summary>New password typed twice; null on cancel.</summary>
    static string AskNew(IWin32Window owner, string title)
    {
        string err = null;
        while (true)
        {
            var a = Dialogs.Password(L.F("{0} (не короче 8 символов):", title) + (err == null ? "" : "\n" + err), false);
            if (a == null) return null;
            if (a.Value.password.Length < 8) { err = L.T("Слишком короткий."); continue; }
            var b = Dialogs.Password(L.T("Повторите мастер-пароль:"), false);
            if (b == null) return null;
            if (b.Value.password != a.Value.password) { err = L.T("Пароли не совпали."); continue; }
            return a.Value.password;
        }
    }
}
