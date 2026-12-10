using System.Runtime.InteropServices;
using Microsoft.Win32;
using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Tools → App lock: when to lock the window and how to unlock it.</summary>
public static class AppLockSettings
{
    public static void Show(IWin32Window owner)
    {
        using var f = new Form
        {
            Text = L.T("Блокировка программы"), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, Font = new Font("Segoe UI", 9f), AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(500, 300),
        };
        var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14, 12, 14, 8), AutoSize = true };
        var info = new Label { AutoSize = true, MaximumSize = new Size(470, 0), Text = L.T("Закрывает окно RemoteHub экраном блокировки: вкладки и пароли не видны, пока не введён мастер-пароль. Подключения при этом не рвутся.") };
        var on = new CheckBox { AutoSize = true, Text = L.T("Включить блокировку"), Checked = Store.Settings.AppLockEnabled, Margin = new Padding(0, 10, 0, 2) };
        var start = new CheckBox { AutoSize = true, Text = L.T("При запуске программы"), Checked = Store.Settings.AppLockOnStart, Margin = new Padding(18, 2, 0, 2) };
        var win = new CheckBox { AutoSize = true, Text = L.T("Когда блокируется Windows (Win+L)"), Checked = Store.Settings.AppLockOnWinLock, Margin = new Padding(18, 2, 0, 2) };
        var idleRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(18, 2, 0, 2) };
        var idle = new NumericUpDown { Minimum = 0, Maximum = 1440, Width = 64, Value = Math.Clamp(Store.Settings.AppLockMinutes, 0, 1440) };
        idleRow.Controls.Add(new Label { AutoSize = true, Text = L.T("После простоя, мин (0 — нет):"), Padding = new Padding(0, 4, 4, 0) });
        idleRow.Controls.Add(idle);
        var state = new Label { AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Theme.TextDim, Margin = new Padding(0, 10, 0, 0) };
        var setMaster = new Button { AutoSize = true, Text = L.T("Задать мастер-пароль…"), Visible = !Secret.MasterEnabled };
        t.Controls.AddRange(new Control[] { info, on, start, win, idleRow, state, setMaster });
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var ok = new Button { Text = "OK", AutoSize = true, MinimumSize = new Size(85, 0) };
        var cancel = new Button { Text = L.T("Отмена"), AutoSize = true, DialogResult = DialogResult.Cancel, MinimumSize = new Size(85, 0) };
        var lockNow = new Button { Text = L.T("Заблокировать сейчас"), AutoSize = true };
        bottom.Controls.AddRange(new Control[] { cancel, ok, lockNow });
        f.Controls.Add(t); f.Controls.Add(bottom);
        f.CancelButton = cancel;

        void Sync()
        {
            bool m = Secret.MasterEnabled;
            on.Enabled = m;
            start.Enabled = win.Enabled = idleRow.Enabled = m && on.Checked;
            lockNow.Enabled = m && on.Checked;
            setMaster.Visible = !m;
            state.Text = !m ? L.T("Сначала задайте мастер-пароль RemoteHub: им снимается блокировка.")
                : L.T("Горячая клавиша блокировки: ") + (Hotkeys.Effective("app_lock") is { Length: > 0 } k ? k : L.T("не назначена"));
        }
        on.CheckedChanged += (_, _) => Sync();
        setMaster.Click += (_, _) => { MasterPassword.ShowSettings(f); Sync(); };
        void Save()
        {
            Store.Settings.AppLockEnabled = on.Checked && Secret.MasterEnabled;
            Store.Settings.AppLockOnStart = start.Checked; Store.Settings.AppLockOnWinLock = win.Checked;
            Store.Settings.AppLockMinutes = (int)idle.Value;
            Store.SaveSettings();
        }
        ok.Click += (_, _) => { Save(); f.DialogResult = DialogResult.OK; };
        bool lockAfter = false;
        lockNow.Click += (_, _) => { Save(); lockAfter = true; f.DialogResult = DialogResult.OK; };
        f.Load += (_, _) => { f.ClientSize = new Size(500, t.PreferredSize.Height + bottom.Height + 4); };
        Theme.Apply(f);
        Sync();
        f.ShowDialog(owner);
        if (lockAfter) AppLock.Lock();
    }
}

/// <summary>
/// Locks the whole window: at start, after idle time, when Windows is locked, or on demand.
/// Unlocks with the RemoteHub master password. Connections keep running underneath.
/// </summary>
public static class AppLock
{
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    static Form _main;
    static Panel _overlay;
    static readonly List<Control> _disabled = new();
    static Control _focus;
    static TextBox _pass;
    static Label _err;
    public static bool IsLocked => _overlay != null;
    public static bool Enabled => Store.Settings.AppLockEnabled && Secret.MasterEnabled;

    static TimeSpan Idle()
    {
        var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref li) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - li.dwTime)) : TimeSpan.Zero;
    }

    public static void Init(Form main)
    {
        _main = main;
        var t = new System.Windows.Forms.Timer { Interval = 5_000 };
        t.Tick += (_, _) =>
        {
            if (!Enabled || IsLocked) { _pending = false; return; }
            int min = Store.Settings.AppLockMinutes;
            if (_pending || (min > 0 && Idle().TotalMinutes >= min)) Lock();
        };
        t.Start();
        SessionSwitchEventHandler sw = (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock && Enabled && Store.Settings.AppLockOnWinLock)
                main.BeginInvoke(Lock);
        };
        SystemEvents.SessionSwitch += sw;
        main.FormClosed += (_, _) => { t.Dispose(); SystemEvents.SessionSwitch -= sw; };
        if (Enabled && Store.Settings.AppLockOnStart) main.Shown += (_, _) => Lock();
    }

    static bool _pending;

    /// <summary>A dialog of ours is open (it would stay on top of the lock screen).</summary>
    static bool DialogOpen() => Application.OpenForms.Cast<Form>().Any(f => f != _main && f.Visible && f.Modal);

    public static void Lock()
    {
        if (_main == null || IsLocked || !Enabled) return;
        // wait until the dialog is closed; the timer locks right after that
        if (DialogOpen()) { _pending = true; return; }
        _pending = false;
        VaultActions.ClearPending();
        // covers the menu and toolbars too; everything under it is disabled so keys can't reach a hidden terminal
        var o = new Panel { Bounds = _main.ClientRectangle, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.Window };
        var box = new Panel { Size = new Size(380, 210), BackColor = Theme.Panel };
        var icon = new PictureBox { Image = Icons.Glyph(Icons.Lock, Theme.Accent, 40), SizeMode = PictureBoxSizeMode.CenterImage, Size = new Size(380, 56), Location = new Point(0, 18) };
        var title = new Label { Text = L.T("RemoteHub заблокирован"), Font = new Font("Segoe UI Semibold", 13f), ForeColor = Theme.Text, TextAlign = ContentAlignment.MiddleCenter, Size = new Size(380, 30), Location = new Point(0, 78) };
        var sub = new Label { Text = L.T("Подключения продолжают работать. Введите мастер-пароль."), ForeColor = Theme.TextDim, TextAlign = ContentAlignment.MiddleCenter, Size = new Size(380, 20), Location = new Point(0, 108) };
        _pass = new TextBox { UseSystemPasswordChar = true, Location = new Point(40, 140), Width = 220, BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
        var ok = new Button { Text = L.T("Открыть"), Location = new Point(268, 139), Size = new Size(72, 25), BackColor = Theme.Accent, ForeColor = Theme.AccentText, FlatStyle = FlatStyle.Flat };
        ok.FlatAppearance.BorderSize = 0;
        _err = new Label { ForeColor = Color.IndianRed, TextAlign = ContentAlignment.MiddleCenter, Size = new Size(380, 20), Location = new Point(0, 170) };
        box.Controls.AddRange(new Control[] { icon, title, sub, _pass, ok, _err });
        box.Paint += (_, e) => { using var p = new Pen(Theme.Border); e.Graphics.DrawRectangle(p, 0, 0, box.Width - 1, box.Height - 1); };
        o.Controls.Add(box);
        void Center() => box.Location = new Point(Math.Max(0, (o.ClientSize.Width - box.Width) / 2), Math.Max(0, (o.ClientSize.Height - box.Height) / 2 - 40));
        o.Resize += (_, _) => Center();
        _pass.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; TryPassword(); } };
        ok.Click += (_, _) => TryPassword();
        _overlay = o;
        // the innermost focused control (a terminal, the tree…), to give the focus back after unlocking
        Control fc = _main.ActiveControl;
        while (fc is ContainerControl cc && cc.ActiveControl != null) fc = cc.ActiveControl;
        _focus = fc;
        _disabled.Clear();
        foreach (Control c in _main.Controls)
            if (c.Enabled) { c.Enabled = false; _disabled.Add(c); }
        _main.Controls.Add(o);
        o.BringToFront();
        Center();
        _pass.Focus();
    }

    static void TryPassword()
    {
        var pw = _pass.Text;
        _pass.Clear();
        _main.Cursor = Cursors.WaitCursor;
        bool ok = Secret.TryUnlock(pw);
        _main.Cursor = Cursors.Default;
        if (ok) Unlock();
        else { _err.Text = L.T("Неверный мастер-пароль."); _pass.Focus(); }
    }

    static void Unlock()
    {
        var o = _overlay;
        _overlay = null;
        _main.Controls.Remove(o);
        foreach (var c in _disabled) c.Enabled = true;
        _disabled.Clear();
        var f = _focus; _focus = null;
        if (f != null && !f.IsDisposed && f.CanFocus) f.Focus();
        else _main.SelectNextControl(null, true, true, true, true);
        o.Dispose();
    }
}
