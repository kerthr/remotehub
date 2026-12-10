using System.Text.RegularExpressions;
using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Tools → Output highlighting: regex → colour rules for terminal text left in the default colour.</summary>
public sealed class HighlightDialog : Form
{
    readonly DataGridView _grid;
    readonly CheckBox _enabled;

    /// <summary>Compiles the rules from the settings into the terminal renderer.</summary>
    public static void Apply()
    {
        var list = new List<(Regex, int)>();
        if (Store.Settings.HighlightEnabled)
            foreach (var r in Store.Settings.Highlights ?? new())
            {
                if (!r.On || string.IsNullOrWhiteSpace(r.Pattern)) continue;
                try { list.Add((new Regex(r.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(20)), ParseColor(r.Color))); }
                catch { }
            }
        Terminal.TerminalControl.Highlights = list.ToArray();
    }

    static int ParseColor(string c)
    {
        try { var col = ColorTranslator.FromHtml(c); return (col.R << 16) | (col.G << 8) | col.B; }
        catch { return 0xE06C75; }
    }

    HighlightDialog()
    {
        Text = L.T("Подсветка вывода");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(640, 400);
        MinimumSize = new Size(520, 320);

        _enabled = new CheckBox { Text = L.T("Подсвечивать слова в выводе терминала"), AutoSize = true, Checked = Store.Settings.HighlightEnabled, Dock = DockStyle.Top, Padding = new Padding(12, 10, 0, 4) };
        var note = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = 40, Padding = new Padding(12, 0, 12, 0), ForeColor = Theme.TextDim,
            Text = L.T("Регулярные выражения без учёта регистра. Красится только текст, который сервер вывел обычным цветом, — цветной вывод программ не меняется. Цвет — двойной щелчок по образцу."),
        };
        _grid = new DataGridView
        {
            Dock = DockStyle.Fill, AllowUserToAddRows = true, AllowUserToDeleteRows = true, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect, BorderStyle = BorderStyle.None,
        };
        _grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = L.T("Вкл."), FillWeight = 10 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L.T("Шаблон (regex)"), FillWeight = 70 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = L.T("Цвет"), FillWeight = 20, ReadOnly = true });
        foreach (var r in Store.Settings.Highlights ?? new()) AddRow(r.On, r.Pattern, r.Color);
        _grid.DefaultValuesNeeded += (_, e) => { e.Row.Cells[0].Value = true; e.Row.Cells[2].Value = "#E5B94A"; };
        _grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex != 2 || e.Value is not string s) return;
            try { var c = ColorTranslator.FromHtml(s); e.CellStyle.BackColor = c; e.CellStyle.SelectionBackColor = c; e.CellStyle.ForeColor = c.GetBrightness() > 0.55 ? Color.Black : Color.White; e.CellStyle.SelectionForeColor = e.CellStyle.ForeColor; } catch { }
        };
        _grid.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 2) return;
            using var cd = new ColorDialog { FullOpen = true };
            try { cd.Color = ColorTranslator.FromHtml(_grid.Rows[e.RowIndex].Cells[2].Value as string ?? "#E5B94A"); } catch { }
            if (cd.ShowDialog(this) == DialogResult.OK) _grid.Rows[e.RowIndex].Cells[2].Value = $"#{cd.Color.R:X2}{cd.Color.G:X2}{cd.Color.B:X2}";
        };

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var ok = new Button { Text = "OK", AutoSize = true, MinimumSize = new Size(85, 0) };
        var cancel = new Button { Text = L.T("Отмена"), AutoSize = true, DialogResult = DialogResult.Cancel, MinimumSize = new Size(85, 0) };
        var reset = new Button { Text = L.T("По умолчанию"), AutoSize = true };
        bottom.Controls.AddRange(new Control[] { ok, cancel, reset });
        CancelButton = cancel;
        reset.Click += (_, _) => { _grid.Rows.Clear(); foreach (var r in HighlightRule.Defaults()) AddRow(r.On, r.Pattern, r.Color); };
        ok.Click += (_, _) =>
        {
            _grid.EndEdit();
            var rules = new List<HighlightRule>();
            foreach (DataGridViewRow row in _grid.Rows)
            {
                if (row.IsNewRow) continue;
                var pat = (row.Cells[1].Value as string ?? "").Trim();
                if (pat.Length == 0) continue;
                try { _ = new Regex(pat); }
                catch (ArgumentException ex)
                {
                    _grid.CurrentCell = row.Cells[1];
                    MessageBox.Show(this, L.F("Ошибка в шаблоне «{0}»:\n{1}", pat, ex.Message), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                rules.Add(new HighlightRule { On = row.Cells[0].Value is true, Pattern = pat, Color = row.Cells[2].Value as string ?? "#E5B94A" });
            }
            Store.Settings.Highlights = rules;
            Store.Settings.HighlightEnabled = _enabled.Checked;
            Store.SaveSettings();
            Apply();
            DialogResult = DialogResult.OK;
        };
        Controls.Add(_grid); Controls.Add(note); Controls.Add(_enabled); Controls.Add(bottom);
        Theme.Apply(this);
        StyleGrid(_grid);
    }

    /// <summary>DataGridView ignores the app theme: header, cells and the empty area are set here.</summary>
    internal static void StyleGrid(DataGridView g)
    {
        g.EnableHeadersVisualStyles = false;
        g.BackgroundColor = Theme.Panel;
        g.GridColor = Theme.Border;
        g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        g.ColumnHeadersDefaultCellStyle.BackColor = Theme.PanelAlt;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextDim;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.PanelAlt;
        g.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 3, 4, 3);
        g.DefaultCellStyle.BackColor = Theme.Input;
        g.DefaultCellStyle.ForeColor = Theme.Text;
        g.DefaultCellStyle.SelectionBackColor = Theme.Selected;
        g.DefaultCellStyle.SelectionForeColor = Theme.Text;
        g.RowTemplate.Height = 26;
        foreach (DataGridViewRow r in g.Rows) r.Height = 26;
    }

    void AddRow(bool on, string pattern, string color) => _grid.Rows.Add(on, pattern, color);

    public static bool ShowFor(IWin32Window owner)
    {
        using var d = new HighlightDialog();
        return d.ShowDialog(owner) == DialogResult.OK;
    }
}
