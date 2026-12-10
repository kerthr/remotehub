using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

/// <summary>
/// One-way folder sync between the local and the remote pane of the file browser.
/// A file is copied when it is missing on the other side, its size differs, or it is newer by more
/// than 2 s (servers keep whole seconds). Deleting extra files is off by default and is listed separately.
/// </summary>
public static class FolderSync
{
    public enum Kind { Copy, Delete, MakeDir }

    public sealed class Step
    {
        public Kind Kind;
        public string Rel;           // path relative to the synced folders, with '/'
        public bool IsDir;
        public long Size;
        public DateTime Time;
        public string Why = "";
        public override string ToString() => Rel;
    }

    public sealed class Entry { public bool IsDir; public long Size; public DateTime Time; }

    /// <summary>Everything under a local folder (hidden and system entries skipped), by relative path.</summary>
    public static Dictionary<string, Entry> ScanLocal(string root, CancellationToken ct)
    {
        var map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        void Walk(string dir, string rel, int depth)
        {
            if (depth > 40) return;
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
            {
                ct.ThrowIfCancellationRequested();
                if ((d.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                var r = rel + d.Name;
                map[r] = new Entry { IsDir = true, Time = d.LastWriteTime };
                Walk(d.FullName, r + "/", depth + 1);
            }
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles())
            {
                if ((f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                map[rel + f.Name] = new Entry { Size = f.Length, Time = f.LastWriteTime };
            }
        }
        Walk(root, "", 0);
        return map;
    }

    public static Dictionary<string, Entry> ScanRemote(IRemoteFs fs, string root, CancellationToken ct)
    {
        var map = new Dictionary<string, Entry>(StringComparer.Ordinal);
        void Walk(string dir, string rel, int depth)
        {
            if (depth > 40) return;
            foreach (var it in fs.List(dir))
            {
                ct.ThrowIfCancellationRequested();
                var r = rel + it.Name;
                if (it.IsDir)
                {
                    if (it.IsLink) continue;   // a link to a folder could loop or leave the tree
                    map[r] = new Entry { IsDir = true, Time = it.Modified };
                    Walk(it.FullPath, r + "/", depth + 1);
                }
                else map[r] = new Entry { Size = it.Size, Time = it.Modified };
            }
        }
        Walk(root, "", 0);
        return map;
    }

    /// <summary>What to do to make <paramref name="dst"/> like <paramref name="src"/>.</summary>
    public static List<Step> Plan(Dictionary<string, Entry> src, Dictionary<string, Entry> dst, bool deleteExtra, bool dstCaseInsensitive)
    {
        var cmp = dstCaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var d = new Dictionary<string, Entry>(dst, cmp);
        var steps = new List<Step>();
        foreach (var (rel, e) in src.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            d.TryGetValue(rel, out var o);
            if (e.IsDir)
            {
                if (o == null) steps.Add(new Step { Kind = Kind.MakeDir, Rel = rel, IsDir = true, Why = L.T("нет папки") });
                continue;
            }
            string why = o == null ? L.T("нет файла")
                : o.IsDir ? null
                : o.Size != e.Size ? L.T("другой размер")
                : (e.Time - o.Time).TotalSeconds > 2 ? L.T("новее")
                : null;
            if (why != null) steps.Add(new Step { Kind = Kind.Copy, Rel = rel, Size = e.Size, Time = e.Time, Why = why });
        }
        if (deleteExtra)
        {
            var s = new HashSet<string>(src.Keys, cmp);
            // deepest first, so a folder is already empty when its turn comes (FTP deletes empty folders only)
            foreach (var (rel, e) in dst.OrderByDescending(k => k.Key.Count(c => c == '/')).ThenBy(k => k.Key, StringComparer.Ordinal))
                if (!s.Contains(rel))
                    steps.Add(new Step { Kind = Kind.Delete, Rel = rel, IsDir = e.IsDir, Size = e.Size, Why = L.T("нет в источнике") });
        }
        return steps;
    }
}

/// <summary>Asks for the direction, shows the plan, runs nothing itself (the caller runs the steps).</summary>
public sealed class FolderSyncDialog : Form
{
    readonly RadioButton _up, _down;
    readonly CheckBox _delete;
    readonly ListView _list;
    readonly Label _summary;
    readonly Button _scan, _run;
    readonly Func<bool, bool, CancellationToken, Task<List<FolderSync.Step>>> _plan;
    CancellationTokenSource _cts;
    public List<FolderSync.Step> Steps { get; private set; }
    public bool Upload => _up.Checked;

    public FolderSyncDialog(string localPath, string remotePath, Func<bool, bool, CancellationToken, Task<List<FolderSync.Step>>> plan)
    {
        _plan = plan;
        Text = L.T("Синхронизация папок");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(720, 500);
        MinimumSize = new Size(560, 380);

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(12, 10, 12, 4) };
        top.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(690, 0), Text = L.F("Локально: {0}\nНа сервере: {1}", localPath, remotePath) });
        _up = new RadioButton { AutoSize = true, Checked = true, Text = L.T("С этого ПК на сервер (сервер станет как локальная папка)") };
        _down = new RadioButton { AutoSize = true, Text = L.T("С сервера на этот ПК (локальная папка станет как на сервере)") };
        _delete = new CheckBox { AutoSize = true, Text = L.T("Удалять файлы, которых нет в источнике") };
        _scan = new Button { AutoSize = true, Text = L.T("Сравнить") };
        top.Controls.Add(_up); top.Controls.Add(_down); top.Controls.Add(_delete); top.Controls.Add(_scan);

        _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle };
        _list.Columns.Add(L.T("Действие"), 110);
        _list.Columns.Add(L.T("Путь"), 420);
        _list.Columns.Add(L.T("Причина"), 140);
        _summary = new Label { Dock = DockStyle.Bottom, Height = 26, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var cancel = new Button { Text = L.T("Закрыть"), AutoSize = true, DialogResult = DialogResult.Cancel };
        _run = new Button { Text = L.T("Синхронизировать"), AutoSize = true, Enabled = false };
        bottom.Controls.Add(cancel); bottom.Controls.Add(_run);
        CancelButton = cancel;

        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 4, 12, 0) };
        mid.Controls.Add(_list);
        Controls.Add(mid); Controls.Add(top); Controls.Add(_summary); Controls.Add(bottom);

        void Stale() { Steps = null; _run.Enabled = false; _list.Items.Clear(); _summary.Text = L.T("Нажмите «Сравнить», чтобы увидеть, что изменится."); }
        _up.CheckedChanged += (_, _) => Stale();
        _delete.CheckedChanged += (_, _) => Stale();
        _scan.Click += async (_, _) => await Scan();
        _run.Click += (_, _) =>
        {
            if (Steps == null || Steps.Count == 0) return;
            int del = Steps.Count(s => s.Kind == FolderSync.Kind.Delete);
            if (del > 0 && MessageBox.Show(this, L.F("Будет удалено объектов: {0} ({1}). Продолжить?", del, Upload ? L.T("на сервере") : L.T("на этом ПК")), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            DialogResult = DialogResult.OK;
        };
        FormClosed += (_, _) => _cts?.Cancel();
        Theme.Apply(this);
        Stale();
    }

    async Task Scan()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _scan.Enabled = _run.Enabled = false;
        _summary.Text = L.T("Сравнение…");
        UseWaitCursor = true;
        try
        {
            Steps = await _plan(_up.Checked, _delete.Checked, _cts.Token);
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var s in Steps.Take(5000))
            {
                var act = s.Kind switch
                {
                    FolderSync.Kind.MakeDir => L.T("Создать папку"),
                    FolderSync.Kind.Delete => L.T("Удалить"),
                    _ => Upload ? L.T("Загрузить") : L.T("Скачать"),
                };
                var it = new ListViewItem(new[] { act, s.Rel, s.Why });
                if (s.Kind == FolderSync.Kind.Delete) it.ForeColor = Color.IndianRed;
                _list.Items.Add(it);
            }
            _list.EndUpdate();
            long bytes = Steps.Where(s => s.Kind == FolderSync.Kind.Copy).Sum(s => s.Size);
            _summary.Text = Steps.Count == 0 ? L.T("Папки уже совпадают.")
                : L.F("Файлов к передаче: {0} ({1}), папок создать: {2}, удалить: {3}.",
                    Steps.Count(s => s.Kind == FolderSync.Kind.Copy), SshMonitor.Fmt(bytes), Steps.Count(s => s.Kind == FolderSync.Kind.MakeDir), Steps.Count(s => s.Kind == FolderSync.Kind.Delete));
            _run.Enabled = Steps.Count > 0;
        }
        catch (OperationCanceledException) { _summary.Text = L.T("Отменено."); }
        catch (Exception ex) { _summary.Text = L.T("Ошибка: ") + ex.Message; }
        finally { _scan.Enabled = true; UseWaitCursor = false; }
    }
}
