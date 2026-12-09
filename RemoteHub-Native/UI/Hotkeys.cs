using RemoteHub.Core;

namespace RemoteHub.UI;

public sealed class HotkeyAction
{
    public string Id, Group, Title, Default;
    public Action Run;
}

/// <summary>
/// All keyboard shortcuts of the application in one place. Defaults are defined in code,
/// user overrides live in settings (Hotkeys: id → "Ctrl+Shift+I, Ctrl+F4"; empty string = no key).
/// </summary>
public static class Hotkeys
{
    public static readonly List<HotkeyAction> Actions = new();
    static readonly Dictionary<Keys, HotkeyAction> Map = new();
    public static event Action Changed;

    public static void Register(string id, string group, string title, string defaults, Action run)
    {
        Actions.RemoveAll(a => a.Id == id);
        Actions.Add(new HotkeyAction { Id = id, Group = group, Title = title, Default = defaults ?? "", Run = run });
    }

    public static string Effective(string id)
    {
        var a = Actions.FirstOrDefault(x => x.Id == id);
        if (a == null) return "";
        return Store.Settings.Hotkeys.TryGetValue(id, out var v) ? v ?? "" : a.Default;
    }

    public static void Rebuild()
    {
        Map.Clear();
        foreach (var a in Actions)
            foreach (var k in ParseList(Effective(a.Id)))
                Map.TryAdd(k, a);
        Changed?.Invoke();
    }

    public static HotkeyAction Find(Keys k) => Map.TryGetValue(k, out var a) ? a : null;
    public static bool IsBound(Keys k) => Map.ContainsKey(k);
    public static void Run(string id) => Actions.FirstOrDefault(a => a.Id == id)?.Run?.Invoke();

    // ---------------------------------------------------------------- text <-> Keys

    static readonly Dictionary<Keys, string> Names = new()
    {
        [Keys.Oemplus] = "=", [Keys.OemMinus] = "-", [Keys.Oemcomma] = ",", [Keys.OemPeriod] = ".",
        [Keys.OemQuestion] = "/", [Keys.Oemtilde] = "`", [Keys.OemOpenBrackets] = "[", [Keys.OemCloseBrackets] = "]",
        [Keys.OemPipe] = "\\", [Keys.OemSemicolon] = ";", [Keys.OemQuotes] = "'",
        [Keys.PageUp] = "PageUp", [Keys.PageDown] = "PageDown", [Keys.Enter] = "Enter", [Keys.Escape] = "Esc",
        [Keys.Back] = "Backspace", [Keys.Delete] = "Del", [Keys.Insert] = "Ins", [Keys.Space] = "Space",
        [Keys.Add] = "Num+", [Keys.Subtract] = "Num-", [Keys.Multiply] = "Num*", [Keys.Divide] = "Num/",
    };

    public static string Format(Keys k)
    {
        var parts = new List<string>();
        if ((k & Keys.Control) != 0) parts.Add("Ctrl");
        if ((k & Keys.Alt) != 0) parts.Add("Alt");
        if ((k & Keys.Shift) != 0) parts.Add("Shift");
        var code = k & Keys.KeyCode;
        string name = Names.TryGetValue(code, out var n) ? n
            : code is >= Keys.D0 and <= Keys.D9 ? ((char)('0' + (code - Keys.D0))).ToString()
            : code is >= Keys.NumPad0 and <= Keys.NumPad9 ? "Num" + (code - Keys.NumPad0)
            : code.ToString();
        parts.Add(name);
        return string.Join("+", parts);
    }

    public static Keys Parse(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return Keys.None;
        Keys mods = Keys.None, code = Keys.None;
        var tokens = s.Trim().Split('+');
        // a trailing "+" key (e.g. "Ctrl++") or "Num+" leaves empty tokens
        for (int i = 0; i < tokens.Length; i++)
        {
            var t = tokens[i].Trim();
            if (t.Length == 0) { if (i == tokens.Length - 1) code = Keys.Oemplus; continue; }
            switch (t.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= Keys.Control; continue;
                case "alt": mods |= Keys.Alt; continue;
                case "shift": mods |= Keys.Shift; continue;
            }
            var named = Names.FirstOrDefault(kv => string.Equals(kv.Value, t, StringComparison.OrdinalIgnoreCase));
            if (named.Value != null) code = named.Key;
            else if (t.Length == 1 && char.IsDigit(t[0])) code = Keys.D0 + (t[0] - '0');
            else if (t.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && t.Length == 4 && char.IsDigit(t[3])) code = Keys.NumPad0 + (t[3] - '0');
            else if (Enum.TryParse<Keys>(t, true, out var k)) code = k;
        }
        return code == Keys.None ? Keys.None : code | mods;
    }

    public static List<Keys> ParseList(string s) =>
        (s ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).Select(Parse).Where(k => k != Keys.None).Distinct().ToList();

    public static string FormatList(IEnumerable<Keys> keys) => string.Join(", ", keys.Select(Format));
}

/// <summary>Settings window: every action with its key combinations; press a combination to assign it.</summary>
public sealed class HotkeysDialog : Form
{
    readonly ListView _list;
    readonly TextBox _capture;
    readonly Label _hint;
    readonly Dictionary<string, List<Keys>> _work = new();

    public HotkeysDialog()
    {
        Text = L.T("Горячие клавиши");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(720, 560);
        MinimumSize = new Size(600, 400);

        foreach (var a in Hotkeys.Actions) _work[a.Id] = Hotkeys.ParseList(Hotkeys.Effective(a.Id));

        _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, ShowGroups = true };
        _list.Columns.Add(L.T("Действие"), 380); _list.Columns.Add(L.T("Сочетание"), 280);
        foreach (var g in Hotkeys.Actions.Select(a => a.Group).Distinct())
        {
            var grp = new ListViewGroup(g, g);
            _list.Groups.Add(grp);
            foreach (var a in Hotkeys.Actions.Where(a => a.Group == g))
                _list.Items.Add(new ListViewItem(new[] { a.Title, "" }, grp) { Tag = a });
        }
        RefreshRows();

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 118, Padding = new Padding(10) };
        var lbl = new Label { Text = L.T("Новое сочетание:"), AutoSize = true, Location = new Point(10, 12) };
        _capture = new TextBox { Location = new Point(130, 9), Width = 220, ReadOnly = true, PlaceholderText = L.T("выделите действие и нажмите клавиши") };
        _capture.KeyDown += OnCaptureKey;
        _capture.PreviewKeyDown += (_, e) => e.IsInputKey = true;
        var add = new Button { Text = L.T("Добавить"), Location = new Point(360, 8), Size = new Size(90, 26) };
        var replace = new Button { Text = L.T("Заменить"), Location = new Point(455, 8), Size = new Size(90, 26) };
        var clear = new Button { Text = L.T("Убрать все"), Location = new Point(550, 8), Size = new Size(90, 26) };
        var def = new Button { Text = L.T("По умолчанию"), Location = new Point(130, 40), Size = new Size(110, 26) };
        var resetAll = new Button { Text = L.T("Сбросить все"), Location = new Point(245, 40), Size = new Size(110, 26) };
        _hint = new Label { AutoSize = true, Location = new Point(10, 74), MaximumSize = new Size(690, 0), ForeColor = Theme.TextDim,
            Text = L.T("Сочетание действует везде, в том числе в терминале: оно перестаёт доходить до сервера. Поэтому лучше использовать Ctrl+Shift+…, Ctrl+Alt+… или F-клавиши с модификатором.") };
        Keys pending = Keys.None;
        _capture.Tag = (Action<Keys>)(k => pending = k);
        add.Click += (_, _) => Assign(pending, false);
        replace.Click += (_, _) => Assign(pending, true);
        clear.Click += (_, _) => { if (Sel is { } a) { _work[a.Id].Clear(); RefreshRows(); } };
        def.Click += (_, _) => { if (Sel is { } a) { _work[a.Id] = Hotkeys.ParseList(a.Default); RefreshRows(); } };
        resetAll.Click += (_, _) =>
        {
            if (MessageBox.Show(this, L.T("Вернуть все сочетания по умолчанию?"), Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            foreach (var a in Hotkeys.Actions) _work[a.Id] = Hotkeys.ParseList(a.Default);
            RefreshRows();
        };
        bottom.Controls.AddRange(new Control[] { lbl, _capture, add, replace, clear, def, resetAll, _hint });

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, Size = new Size(90, 28) };
        var ok = new Button { Text = "OK", Size = new Size(90, 28) };
        ok.Click += (_, _) => { Save(); DialogResult = DialogResult.OK; };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        CancelButton = cancel;

        Controls.Add(_list); Controls.Add(bottom); Controls.Add(buttons);
        _list.SelectedIndexChanged += (_, _) => { _capture.Text = ""; pending = Keys.None; };
        _list.DoubleClick += (_, _) => _capture.Focus();
        Theme.Apply(this);
        _hint.ForeColor = Theme.TextDim;
    }

    HotkeyAction Sel => _list.SelectedItems.Count > 0 ? (HotkeyAction)_list.SelectedItems[0].Tag : null;

    void OnCaptureKey(object sender, KeyEventArgs e)
    {
        e.SuppressKeyPress = true; e.Handled = true;
        var code = e.KeyCode;
        if (code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin) return;
        var k = e.KeyData;
        _capture.Text = Hotkeys.Format(k);
        ((Action<Keys>)_capture.Tag)(k);
    }

    void Assign(Keys k, bool replace)
    {
        var a = Sel;
        if (a == null) { MessageBox.Show(this, L.T("Выделите действие в списке."), Text); return; }
        if (k == Keys.None) { MessageBox.Show(this, L.T("Щёлкните в поле «Новое сочетание» и нажмите клавиши."), Text); _capture.Focus(); return; }
        var mods = k & Keys.Modifiers; var code = k & Keys.KeyCode;
        bool fkey = code is >= Keys.F1 and <= Keys.F24;
        if (mods == Keys.None && !fkey || mods == Keys.Shift && !fkey)
        {
            MessageBox.Show(this, L.T("Без Ctrl или Alt это сочетание мешало бы обычному вводу текста. Добавьте модификатор."), Text);
            return;
        }
        if (mods == Keys.Control && code is >= Keys.A and <= Keys.Z &&
            MessageBox.Show(this, L.F("{0} используется программами в терминале (например, Ctrl+C, Ctrl+R в bash). Всё равно назначить?", Hotkeys.Format(k)), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        var other = _work.FirstOrDefault(kv => kv.Key != a.Id && kv.Value.Contains(k));
        if (other.Key != null)
        {
            var oa = Hotkeys.Actions.First(x => x.Id == other.Key);
            if (MessageBox.Show(this, L.F("{0} уже назначено: «{1}». Переназначить?", Hotkeys.Format(k), oa.Title), Text, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            other.Value.Remove(k);
        }
        if (replace) _work[a.Id].Clear();
        if (!_work[a.Id].Contains(k)) _work[a.Id].Add(k);
        RefreshRows();
    }

    void RefreshRows()
    {
        foreach (ListViewItem li in _list.Items)
        {
            var a = (HotkeyAction)li.Tag;
            var text = Hotkeys.FormatList(_work[a.Id]);
            li.SubItems[1].Text = text;
            li.Font = text != Hotkeys.FormatList(Hotkeys.ParseList(a.Default)) ? new Font(_list.Font, FontStyle.Bold) : _list.Font;
        }
    }

    void Save()
    {
        var o = Store.Settings.Hotkeys;
        o.Clear();
        foreach (var a in Hotkeys.Actions)
        {
            var text = Hotkeys.FormatList(_work[a.Id]);
            if (text != Hotkeys.FormatList(Hotkeys.ParseList(a.Default))) o[a.Id] = text;
        }
        Store.SaveSettings();
        Hotkeys.Rebuild();
    }
}
