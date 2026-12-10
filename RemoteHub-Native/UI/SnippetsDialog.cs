using System.Text.RegularExpressions;
using RemoteHub.Core;
using RemoteHub.Sessions;

namespace RemoteHub.UI;

/// <summary>Runs saved commands: variables {host} {user} {port} {name}, {?Question} asks once per run.</summary>
public static class SnippetRunner
{
    static readonly Regex Var = new(@"\{(\?[^{}]{1,60}|host|user|port|name)\}", RegexOptions.IgnoreCase);

    /// <summary>Questions the text asks ({?Service} → "Service"), in order, without repeats.</summary>
    public static List<string> Questions(string text) =>
        Var.Matches(text ?? "").Select(m => m.Groups[1].Value).Where(v => v.StartsWith('?')).Select(v => v[1..].Trim()).Distinct().ToList();

    public static string Expand(string text, SessionInfo s, Dictionary<string, string> answers) =>
        Var.Replace(text ?? "", m =>
        {
            var v = m.Groups[1].Value;
            if (v.StartsWith('?')) return answers.TryGetValue(v[1..].Trim(), out var a) ? a : "";
            return v.ToLowerInvariant() switch
            {
                "host" => s?.Host ?? "",
                "user" => s?.Username ?? "",
                "port" => s == null ? "" : s.Port.ToString(),
                _ => s?.Name ?? "",
            };
        });

    /// <summary>Sends the snippet to the terminals; asks the {?…} questions first. False if cancelled or nothing to send to.</summary>
    public static bool Run(IWin32Window owner, Snippet sn, IEnumerable<SessionView> targets)
    {
        var list = targets.Where(v => v != null && v.IsTerminal && v.State == ConnState.Connected).ToList();
        if (list.Count == 0)
        {
            MessageBox.Show(owner, L.T("Нет подключённого терминала, куда отправить команду."), L.T("Команды"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }
        var answers = new Dictionary<string, string>();
        foreach (var q in Questions(sn.Text))
        {
            var a = Dialogs.Input(sn.Name, q + ":");
            if (a == null) return false;
            answers[q] = a;
        }
        foreach (var v in list)
        {
            var text = Expand(sn.Text, v.Info, answers).Replace("\r\n", "\r").Replace("\n", "\r");
            v.SendText(text + (sn.Enter ? "\r" : ""));
        }
        list[0].FocusSession();
        return true;
    }
}

/// <summary>Tools → Commands: list on the left, editor on the right, run buttons.</summary>
public sealed class SnippetsDialog : Form
{
    readonly TreeView _list;
    readonly TextBox _name, _group, _text;
    readonly CheckBox _enter;
    readonly List<Snippet> _items;
    readonly Func<SessionView> _active;
    readonly Func<IEnumerable<SessionView>> _all;
    bool _loading;

    SnippetsDialog(Func<SessionView> active, Func<IEnumerable<SessionView>> all)
    {
        _active = active; _all = all;
        _items = Store.Settings.Snippets.Select(x => new Snippet { Name = x.Name, Group = x.Group, Text = x.Text, Enter = x.Enter }).ToList();
        Text = L.T("Команды (сниппеты)");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(820, 480);
        MinimumSize = new Size(640, 380);
        ShowInTaskbar = false; MinimizeBox = false;

        _list = new TreeView { Dock = DockStyle.Fill, HideSelection = false, FullRowSelect = true, ShowLines = false, ItemHeight = 24, BorderStyle = BorderStyle.FixedSingle };
        var left = new Panel { Dock = DockStyle.Left, Width = 300, Padding = new Padding(10, 10, 6, 10) };
        var leftBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 6, 0, 0) };
        var add = new Button { Text = L.T("Добавить"), AutoSize = true };
        var del = new Button { Text = L.T("Удалить"), AutoSize = true };
        var dup = new Button { Text = L.T("Копия"), AutoSize = true };
        leftBtns.Controls.AddRange(new Control[] { add, dup, del });
        left.Controls.Add(_list); left.Controls.Add(leftBtns);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(6, 10, 12, 10) };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _name = new TextBox { Dock = DockStyle.Fill };
        _group = new TextBox { Dock = DockStyle.Fill, PlaceholderText = L.T("необязательно: Linux, Docker…") };
        _text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 10f), AcceptsReturn = true };
        _enter = new CheckBox { Text = L.T("Нажать Enter после команды"), AutoSize = true, Checked = true };
        void R(string label, Control c, SizeType st = SizeType.AutoSize, float h = 0)
        {
            right.RowStyles.Add(new RowStyle(st, h));
            right.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 6, 0) });
            right.Controls.Add(c);
        }
        R(L.T("Название:"), _name);
        R(L.T("Группа:"), _group);
        R(L.T("Команда:"), _text, SizeType.Percent, 100);
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.Controls.Add(new Label());
        right.Controls.Add(_enter);
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.Controls.Add(new Label());
        right.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(470, 0), ForeColor = Theme.TextDim,
            Text = L.T("Переменные: {host}, {user}, {port}, {name} — из сессии вкладки; {?Вопрос} — спросить при запуске. Несколько строк отправляются по очереди. Быстрый запуск: Ctrl+Shift+J."),
        });

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var close = new Button { Text = L.T("Сохранить и закрыть"), AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = L.T("Отмена"), AutoSize = true, DialogResult = DialogResult.Cancel };
        var runAll = new Button { Text = L.T("Во все терминалы"), AutoSize = true };
        var run = new Button { Text = L.T("Выполнить в текущей вкладке"), AutoSize = true };
        bottom.Controls.AddRange(new Control[] { close, cancel, runAll, run });
        AcceptButton = null; CancelButton = cancel;

        Controls.Add(right); Controls.Add(left); Controls.Add(bottom);

        _list.AfterSelect += (_, _) => ShowSelected();
        _list.NodeMouseDoubleClick += (_, e) => { if (e.Node.Tag is Snippet) RunSelected(false); };
        _name.TextChanged += (_, _) => Store_();
        _group.TextChanged += (_, _) => Store_();
        _text.TextChanged += (_, _) => Store_();
        _enter.CheckedChanged += (_, _) => Store_();
        _group.Leave += (_, _) => Fill(Selected);
        _name.Leave += (_, _) => Fill(Selected);
        add.Click += (_, _) => { var sn = new Snippet { Name = L.T("Новая команда"), Group = Selected?.Group ?? "" }; _items.Add(sn); Fill(sn); _name.Focus(); _name.SelectAll(); };
        dup.Click += (_, _) => { if (Selected is { } s) { var c = new Snippet { Name = s.Name + L.T(" (копия)"), Group = s.Group, Text = s.Text, Enter = s.Enter }; _items.Add(c); Fill(c); } };
        del.Click += (_, _) =>
        {
            if (Selected is not { } s) return;
            if (MessageBox.Show(this, L.F("Удалить команду «{0}»?", s.Name), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            int i = _items.IndexOf(s); _items.Remove(s);
            Fill(_items.Count == 0 ? null : _items[Math.Min(i, _items.Count - 1)]);
        };
        run.Click += (_, _) => RunSelected(false);
        runAll.Click += (_, _) => RunSelected(true);
        FormClosing += (_, e) =>
        {
            if (DialogResult != DialogResult.OK) return;
            Store.Settings.Snippets = _items.Where(x => !string.IsNullOrWhiteSpace(x.Text) || !string.IsNullOrWhiteSpace(x.Name)).ToList();
            Store.SaveSettings();
        };
        Theme.Apply(this);
        // group rows bold: the tree font is bold and command rows set the normal one (bold node fonts get clipped)
        _list.Font = new Font(Font, FontStyle.Bold);
        Fill(_items.FirstOrDefault());
    }

    Snippet Selected => _list.SelectedNode?.Tag as Snippet;

    void Fill(Snippet select)
    {
        _loading = true;
        _list.BeginUpdate();
        _list.Nodes.Clear();
        var groups = new Dictionary<string, TreeNode>(StringComparer.CurrentCultureIgnoreCase);
        TreeNode pick = null;
        foreach (var s in _items.OrderBy(x => string.IsNullOrWhiteSpace(x.Group) ? 1 : 0).ThenBy(x => x.Group ?? "", StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var gname = string.IsNullOrWhiteSpace(s.Group) ? L.T("Без группы") : s.Group.Trim();
            if (!groups.TryGetValue(gname, out var g))
            {
                g = new TreeNode(gname) { ForeColor = Theme.TextDim };
                groups[gname] = g; _list.Nodes.Add(g);
            }
            var n = new TreeNode(string.IsNullOrWhiteSpace(s.Name) ? s.Text : s.Name) { Tag = s, NodeFont = Font };
            g.Nodes.Add(n);
            if (s == select) pick = n;
        }
        _list.ExpandAll();
        _list.EndUpdate();
        _list.SelectedNode = pick;
        pick?.EnsureVisible();
        _loading = false;
        ShowSelected();
    }

    void ShowSelected()
    {
        var s = Selected;
        _loading = true;
        _name.Text = s?.Name ?? ""; _group.Text = s?.Group ?? ""; _text.Text = (s?.Text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n"); _enter.Checked = s?.Enter ?? true;
        _name.Enabled = _group.Enabled = _text.Enabled = _enter.Enabled = s != null;
        _loading = false;
    }

    void Store_()
    {
        if (_loading || Selected is not { } s) return;
        s.Name = _name.Text; s.Group = _group.Text; s.Text = _text.Text.Replace("\r\n", "\n"); s.Enter = _enter.Checked;
        if (_list.SelectedNode != null) _list.SelectedNode.Text = string.IsNullOrWhiteSpace(s.Name) ? s.Text : s.Name;
    }

    void RunSelected(bool all)
    {
        if (Selected is not { } s || string.IsNullOrWhiteSpace(s.Text)) return;
        SnippetRunner.Run(this, s, all ? _all() : new[] { _active() });
    }

    public static void ShowFor(Form owner, Func<SessionView> active, Func<IEnumerable<SessionView>> all)
    {
        using var d = new SnippetsDialog(active, all);
        d.ShowDialog(owner);
    }
}
