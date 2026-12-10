using System.Collections.Concurrent;
using System.Diagnostics;
using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

/// <summary>One side of the two-panel file manager.</summary>
public class FilePane : UserControl, IThemed
{
    public readonly bool Remote;
    public string CurrentPath { get; private set; } = "";
    public readonly ListView List;
    readonly ToolStrip _bar;
    readonly ToolStripTextBox _path;
    readonly ToolStripLabel _caption;
    readonly Func<string, Task<List<FsItem>>> _lister;
    List<FsItem> _items = new();
    int _sortCol; bool _sortDesc;

    public event Action<FsItem> ItemOpened;
    /// <summary>The pane now shows another folder.</summary>
    public event Action PathChanged;
    public event Action TransferRequested;
    public event Action<List<FsItem>, FilePane> ItemsDropped;
    public event Action<string[]> FilesDroppedFromExplorer;
    public Action<ContextMenuStrip> BuildMenu;
    public Func<string, Task> MkdirAction, DeleteAction;
    public Func<FsItem, string, Task> RenameAction;

    public FilePane(bool remote, string caption, Func<string, Task<List<FsItem>>> lister)
    {
        Remote = remote; _lister = lister;
        List = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, AllowDrop = true, BorderStyle = BorderStyle.None, LabelEdit = true };
        List.Columns.Add(L.T("Имя"), 240); List.Columns.Add(L.T("Размер"), 80, HorizontalAlignment.Right); List.Columns.Add(L.T("Изменён"), 125); List.Columns.Add(remote ? L.T("Права") : L.T("Тип"), 85);
        if (remote) List.Columns.Add(L.T("Владелец"), 70);
        List.SmallImageList = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
        List.SmallImageList.Images.Add("dir", Icons.FolderIcon());
        List.SmallImageList.Images.Add("file", Icons.Glyph(Icons.Page, Color.Gray));
        List.SmallImageList.Images.Add("up", Icons.Glyph(Icons.Up, Color.Gray));
        List.SmallImageList.Images.Add("drive", Icons.Glyph("", Color.Gray));
        List.DoubleClick += (_, _) => OpenSelected();
        List.KeyDown += OnListKey;
        List.ColumnClick += (_, e) => { if (_sortCol == e.Column) _sortDesc = !_sortDesc; else { _sortCol = e.Column; _sortDesc = false; } Fill(); };
        List.ItemDrag += (_, _) => { var sel = Selected(); if (sel.Count > 0) List.DoDragDrop(new PaneDrag(this, sel), DragDropEffects.Copy); };
        List.DragEnter += (_, e) => e.Effect = (e.Data.GetDataPresent(typeof(PaneDrag)) && ((PaneDrag)e.Data.GetData(typeof(PaneDrag))).Source != this) || (Remote && e.Data.GetDataPresent(DataFormats.FileDrop)) ? DragDropEffects.Copy : DragDropEffects.None;
        List.DragDrop += (_, e) =>
        {
            if (e.Data.GetData(typeof(PaneDrag)) is PaneDrag pd && pd.Source != this) ItemsDropped?.Invoke(pd.Items, pd.Source);
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] files) FilesDroppedFromExplorer?.Invoke(files);
        };
        List.BeforeLabelEdit += (_, e) => { if (List.Items[e.Item].Tag is not FsItem) e.CancelEdit = true; };
        List.AfterLabelEdit += async (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Label) || List.Items[e.Item].Tag is not FsItem it || e.Label == it.Name) { e.CancelEdit = true; return; }
            e.CancelEdit = true;
            if (RenameAction != null) { await RenameAction(it, e.Label); await Refresh(); }
        };
        List.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var m = new ContextMenuStrip();
            BuildMenu?.Invoke(m);
            Theme.ApplyMenu(m);
            m.Show(List, e.Location);
        };

        _bar = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(2, 1, 2, 1) };
        _caption = new ToolStripLabel(caption) { Font = new Font("Segoe UI", 9f, FontStyle.Bold) };
        _path = new ToolStripTextBox { AutoSize = false, Width = 300 };
        _path.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await Navigate(_path.Text); } };
        _bar.Items.Add(_caption);
        _bar.Items.Add(new ToolStripButton(null, Icons.Tool(Icons.Up), async (_, _) => await Up()) { Tag = Icons.Up, ToolTipText = L.T("Вверх (Backspace)") });
        _bar.Items.Add(new ToolStripButton(null, Icons.Tool(Icons.Home), async (_, _) => await Navigate(HomePath)) { Tag = Icons.Home, ToolTipText = L.T("Домой") });
        _bar.Items.Add(new ToolStripButton(null, Icons.Tool(Icons.Refresh), async (_, _) => await Refresh()) { Tag = Icons.Refresh, ToolTipText = L.T("Обновить (F5)") });
        _bar.Items.Add(new ToolStripButton(null, Icons.Tool(Icons.NewFolder), async (_, _) => await NewFolder()) { Tag = Icons.NewFolder, ToolTipText = L.T("Новая папка (F7)") });
        _bar.Items.Add(new ToolStripButton(null, Icons.Tool(Icons.Delete), async (_, _) => await DeleteSelected()) { Tag = Icons.Delete, ToolTipText = L.T("Удалить (Del)") });
        _bar.Items.Add(new ToolStripButton(remote ? L.T("Скачать") : L.T("Загрузить"), Icons.Tool(remote ? Icons.Download : Icons.Upload), (_, _) => TransferRequested?.Invoke())
        { Tag = remote ? Icons.Download : Icons.Upload, ToolTipText = remote ? L.T("Скачать выделенное в левую панель (F5 в другой панели)") : L.T("Загрузить выделенное на сервер"), DisplayStyle = ToolStripItemDisplayStyle.ImageAndText });
        _pathBar = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(2, 0, 2, 2) };
        _pathBar.Items.Add(_path);
        _pathBar.Resize += (_, _) => FitPath();
        Controls.Add(List); Controls.Add(_pathBar); Controls.Add(_bar);
    }

    public string HomePath = "";

    readonly ToolStrip _pathBar;

    void FitPath() => _path.Width = Math.Max(100, _pathBar.ClientSize.Width - 10);

    public void ApplyTheme()
    {
        List.BackColor = Theme.Panel; List.ForeColor = Theme.Text;
        // the glyphs are drawn in the text colour: redraw them when the theme changes
        foreach (ToolStripItem it in _bar.Items) if (it.Tag is string g) it.Image = Icons.Tool(g);
    }

    public List<FsItem> Selected() => List.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).OfType<FsItem>().ToList();

    public async Task Navigate(string path)
    {
        try
        {
            var items = await _lister(path);
            bool moved = CurrentPath != path;
            _items = items; CurrentPath = path;
            if (moved) PathChanged?.Invoke();
            _path.Text = path.Length == 0 ? L.T("Этот компьютер") : path;
            Fill();
        }
        catch (Exception ex)
        {
            // the address box goes back to the folder still shown
            _path.Text = CurrentPath.Length == 0 ? L.T("Этот компьютер") : CurrentPath;
            var msg = ex is DirectoryNotFoundException or FileNotFoundException or Renci.SshNet.Common.SftpPathNotFoundException ? L.F("Папка не найдена: {0}", path)
                    : ex is UnauthorizedAccessException or Renci.SshNet.Common.SftpPermissionDeniedException ? L.F("Нет доступа к папке: {0}", path)
                    : ex.Message;
            MessageBox.Show(FindForm(), msg, L.T("Ошибка"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    public new Task Refresh() => Navigate(CurrentPath);

    void Fill()
    {
        IEnumerable<FsItem> q = _items;
        Func<FsItem, object> key = _sortCol switch { 1 => i => i.Size, 2 => i => i.Modified, 3 => i => i.Perms, 4 => i => i.Owner, _ => i => i.Name.ToLowerInvariant() };
        q = _sortDesc ? q.OrderByDescending(i => i.IsDir).ThenByDescending(key) : q.OrderByDescending(i => i.IsDir).ThenBy(key);
        List.BeginUpdate();
        List.Items.Clear();
        if (CurrentPath.Length > 0 && CurrentPath != "/") List.Items.Add(new ListViewItem("..", "up"));
        foreach (var i in q)
        {
            var li = new ListViewItem(i.Name, i.IsDir ? (i.Perms == "drive" ? "drive" : "dir") : "file") { Tag = i };
            li.SubItems.Add(i.IsDir ? "" : SshMonitor.Fmt(i.Size));
            li.SubItems.Add(i.Modified == default ? "" : i.Modified.ToString("dd.MM.yyyy HH:mm"));
            li.SubItems.Add(i.Perms == "drive" ? L.T("Диск") : i.Perms);
            if (Remote) li.SubItems.Add(i.Owner);
            List.Items.Add(li);
        }
        List.EndUpdate();
    }

    async Task Up()
    {
        if (Remote) await Navigate(RPath.Parent(CurrentPath));
        else
        {
            if (CurrentPath.Length == 0) return;
            var p = Directory.GetParent(CurrentPath.TrimEnd('\\') + "\\");
            var parent = Path.GetDirectoryName(CurrentPath.TrimEnd('\\'));
            await Navigate(string.IsNullOrEmpty(parent) ? "" : parent);
        }
    }

    async void OpenSelected()
    {
        if (List.SelectedItems.Count == 0) return;
        var li = List.SelectedItems[0];
        if (li.Text == ".." && li.Tag == null) { await Up(); return; }
        if (li.Tag is FsItem it)
        {
            if (it.IsDir) await Navigate(it.FullPath);
            else ItemOpened?.Invoke(it);
        }
    }

    async Task NewFolder()
    {
        if (MkdirAction == null || (!Remote && CurrentPath.Length == 0)) return;
        var name = Dialogs.Input(L.T("Новая папка"), L.T("Имя папки:"));
        if (string.IsNullOrWhiteSpace(name)) return;
        await MkdirAction(Remote ? RPath.Combine(CurrentPath, name) : Path.Combine(CurrentPath, name));
        await Refresh();
    }

    public async Task DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0 || DeleteAction == null) return;
        if (MessageBox.Show(L.F("Удалить {0}?", (sel.Count == 1 ? "«" + sel[0].Name + "»" : sel.Count + L.T(" объектов"))), L.T("Удаление"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        foreach (var s in sel) await DeleteAction(s.FullPath);
        await Refresh();
    }

    async void OnListKey(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter: OpenSelected(); e.Handled = true; break;
            case Keys.Back: await Up(); e.Handled = true; break;
            case Keys.F5: if (e.Shift) TransferRequested?.Invoke(); else await Refresh(); e.Handled = true; break;
            case Keys.F6: TransferRequested?.Invoke(); e.Handled = true; break;
            case Keys.F7: await NewFolder(); e.Handled = true; break;
            case Keys.F2: if (List.SelectedItems.Count > 0) List.SelectedItems[0].BeginEdit(); e.Handled = true; break;
            case Keys.Delete: await DeleteSelected(); e.Handled = true; break;
            case Keys.A when e.Control: foreach (ListViewItem i in List.Items) i.Selected = i.Tag != null; e.Handled = true; break;
        }
    }

    public FsItem FindItem(string name) => _items.FirstOrDefault(i => i.Name == name);

    class PaneDrag
    {
        public readonly FilePane Source; public readonly List<FsItem> Items;
        public PaneDrag(FilePane s, List<FsItem> i) { Source = s; Items = i; }
    }
}

public class FileBrowserView : SessionView, IThemed
{
    IRemoteFs _fs;
    readonly FilePane _local, _remote;
    readonly SplitContainer _split;
    readonly ProgressBar _progress;
    readonly Label _progressLabel;
    readonly ListBox _log;
    readonly BlockingCollection<Action> _queue = new();
    readonly Thread _worker;
    readonly Panel _overlay;
    readonly Label _overlayText;
    readonly List<FileSystemWatcher> _watchers = new();
    CancellationTokenSource _cancel = new();
    string _authError;

    public FileBrowserView(SessionInfo info) : base(info)
    {
        _local = new FilePane(false, L.T("Локально"), p => Task.Run(() => ListLocal(p))) { Dock = DockStyle.Fill, HomePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        _remote = new FilePane(true, L.T("Сервер"), p => RunFs(() => _fs.List(p))) { Dock = DockStyle.Fill };

        _split = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 5 };
        _split.Panel1.Controls.Add(_local);
        _split.Panel2.Controls.Add(_remote);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 110 };
        var pp = new Panel { Dock = DockStyle.Top, Height = 26, Padding = new Padding(4, 3, 4, 3) };
        _progress = new ProgressBar { Dock = DockStyle.Right, Width = 260, Height = 18 };
        _progressLabel = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = L.T("Готово") };
        var cancelBtn = new Button { Text = L.T("Отмена"), Dock = DockStyle.Right, Width = 70 };
        cancelBtn.Click += (_, _) => { _cancel.Cancel(); Log(L.T("Отмена передачи…")); };
        _syncBtn = new Button { Text = L.T("Синхронизировать…"), Dock = DockStyle.Left, AutoSize = true, Image = Icons.Tool(Icons.Refresh), TextImageRelation = TextImageRelation.ImageBeforeText };
        _syncBtn.Click += (_, _) => SyncFolders();
        pp.Controls.Add(_progressLabel); pp.Controls.Add(_syncBtn); pp.Controls.Add(_progress); pp.Controls.Add(cancelBtn);
        _log = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 8.5f) };
        bottom.Controls.Add(_log); bottom.Controls.Add(pp);

        _overlay = new Panel { Dock = DockStyle.Fill };
        _overlayText = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 11f), Text = L.T("Не подключено. Двойной щелчок — подключить.") };
        _overlayText.DoubleClick += (_, _) => Connect();
        _overlay.Controls.Add(_overlayText);

        Controls.Add(_split); Controls.Add(bottom); Controls.Add(_overlay);
        _overlay.BringToFront();

        WirePanes();
        _worker = new Thread(() => { foreach (var a in _queue.GetConsumingEnumerable()) { try { a(); } catch { } } }) { IsBackground = true, Name = "fs-worker" };
        _worker.Start();
        bool userMoved = false;
        _split.SplitterMoved += (_, _) => { if (_split.Focused) userMoved = true; };
        _split.SizeChanged += (_, _) => { if (!userMoved && _split.Width > 300) try { _split.SplitterDistance = _split.Width / 2; } catch { } };
    }

    public void ApplyTheme()
    {
        BackColor = Theme.Window; ForeColor = Theme.Text;
        _overlay.BackColor = Theme.Window; _overlayText.ForeColor = Theme.TextDim; _overlayText.BackColor = Theme.Window;
        _log.BackColor = Theme.Panel; _log.ForeColor = Theme.Text;
        _progressLabel.ForeColor = Theme.Text;
        _split.BackColor = Theme.Border;
        if (_syncBtn != null) _syncBtn.Image = Icons.Tool(Icons.Refresh);
    }

    Button _syncBtn;

    void WirePanes()
    {
        _local.MkdirAction = p => Task.Run(() => Directory.CreateDirectory(p));
        _local.DeleteAction = p => Task.Run(() => { if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); });
        _local.RenameAction = (it, n) => Task.Run(() => { var to = Path.Combine(Path.GetDirectoryName(it.FullPath)!, n); if (it.IsDir) Directory.Move(it.FullPath, to); else File.Move(it.FullPath, to); });
        _local.ItemOpened += it => { try { Process.Start(new ProcessStartInfo(it.FullPath) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(ex.Message); } };
        _local.TransferRequested += () => UploadItems(_local.Selected().Select(i => i.FullPath).ToArray());
        _local.ItemsDropped += (items, _) => DownloadItems(items);
        _local.BuildMenu = m =>
        {
            m.Items.Add(L.T("Загрузить на сервер"), Icons.Tool(Icons.Upload), (_, _) => UploadItems(_local.Selected().Select(i => i.FullPath).ToArray()));
            m.Items.Add(L.T("Открыть"), null, (_, _) => { foreach (var i in _local.Selected().Where(i => !i.IsDir)) Process.Start(new ProcessStartInfo(i.FullPath) { UseShellExecute = true }); });
            m.Items.Add(L.T("Показать в проводнике"), null, (_, _) => Process.Start("explorer.exe", _local.CurrentPath.Length > 0 ? $"\"{_local.CurrentPath}\"" : ""));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(L.T("Переименовать\tF2"), Icons.Tool(Icons.Rename), (_, _) => { if (_local.List.SelectedItems.Count > 0) _local.List.SelectedItems[0].BeginEdit(); });
            m.Items.Add(L.T("Удалить\tDel"), Icons.Tool(Icons.Delete), async (_, _) => await _local.DeleteSelected());
            m.Items.Add(L.T("Обновить"), Icons.Tool(Icons.Refresh), async (_, _) => await _local.Refresh());
        };

        _remote.MkdirAction = p => RunFs(() => { _fs.Mkdir(p); return true; });
        _remote.DeleteAction = p => RunFs(() => { _fs.Delete(_remote.FindItem(p.Split('/').Last()) ?? new FsItem { FullPath = p }); Log(L.T("Удалено: ") + p); return true; });
        _remote.RenameAction = (it, n) => RunFs(() => { _fs.Rename(it.FullPath, RPath.Combine(RPath.Parent(it.FullPath), n)); return true; });
        _remote.ItemOpened += it => EditRemote(it);
        _remote.PathChanged += UpdateStatus;      // the status bar showed the first folder only
        _remote.TransferRequested += () => DownloadItems(_remote.Selected());
        _remote.ItemsDropped += (items, _) => UploadItems(items.Select(i => i.FullPath).ToArray());
        _remote.FilesDroppedFromExplorer += UploadItems;
        _remote.BuildMenu = m =>
        {
            m.Items.Add(L.T("Скачать"), Icons.Tool(Icons.Download), (_, _) => DownloadItems(_remote.Selected()));
            m.Items.Add(L.T("Открыть / редактировать"), Icons.Tool(Icons.Edit), (_, _) => { foreach (var i in _remote.Selected().Where(i => !i.IsDir)) EditRemote(i); });
            m.Items.Add(L.F("Открыть в редакторе ({0})", EditorName()), null, (_, _) => { foreach (var i in _remote.Selected().Where(i => !i.IsDir)) EditRemote(i, true); });
            m.Items.Add(L.T("Выбрать текстовый редактор…"), null, (_, _) => ChooseEditor());
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(L.T("Переименовать\tF2"), Icons.Tool(Icons.Rename), (_, _) => { if (_remote.List.SelectedItems.Count > 0) _remote.List.SelectedItems[0].BeginEdit(); });
            m.Items.Add(L.T("Права доступа (chmod)…"), Icons.Tool(Icons.Lock), async (_, _) => await Chmod());
            m.Items.Add(L.T("Копировать путь"), Icons.Tool(Icons.Copy), (_, _) => { var s = _remote.Selected(); Clipboard.SetText(s.Count > 0 ? string.Join("\n", s.Select(i => i.FullPath)) : _remote.CurrentPath); });
            m.Items.Add(L.T("Удалить\tDel"), Icons.Tool(Icons.Delete), async (_, _) => await _remote.DeleteSelected());
            m.Items.Add(L.T("Обновить\tF5"), Icons.Tool(Icons.Refresh), async (_, _) => await _remote.Refresh());
        };
    }

    static List<FsItem> ListLocal(string path)
    {
        if (string.IsNullOrEmpty(path))
            return DriveInfo.GetDrives().Where(d => d.IsReady).Select(d => new FsItem
            {
                Name = $"{d.Name.TrimEnd('\\')} {d.VolumeLabel}".Trim(), FullPath = d.RootDirectory.FullName, IsDir = true, Perms = "drive", Size = d.TotalSize
            }).ToList();
        var di = new DirectoryInfo(path);
        var list = new List<FsItem>();
        foreach (var d in di.EnumerateDirectories())
            if ((d.Attributes & FileAttributes.Hidden) == 0) list.Add(new FsItem { Name = d.Name, FullPath = d.FullName, IsDir = true, Modified = d.LastWriteTime, Perms = L.T("Папка") });
        foreach (var f in di.EnumerateFiles())
            if ((f.Attributes & FileAttributes.Hidden) == 0) list.Add(new FsItem { Name = f.Name, FullPath = f.FullName, Size = f.Length, Modified = f.LastWriteTime, Perms = f.Extension.TrimStart('.').ToUpperInvariant() });
        return list;
    }

    Task<T> RunFs<T>(Func<T> fn)
    {
        var tcs = new TaskCompletionSource<T>();
        _queue.Add(() =>
        {
            try
            {
                if (_fs == null || !_fs.IsConnected) throw new Exception(L.T("Нет соединения"));
                tcs.SetResult(fn());
            }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    void Log(string s) => UI(() =>
    {
        _log.Items.Add($"{DateTime.Now:HH:mm:ss}  {s}");
        _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
    });

    public override async void Connect()
    {
        if (State is ConnState.Connecting or ConnState.Connected) return;
        var s = Info;
        if (_authError == null && !Vault.Prepare(s)) return;
        if (s.Protocol is Protocol.SFTP or Protocol.SSH && !Vault.PrepareJumps(s)) return;
        bool needs = s.Protocol is Protocol.SFTP or Protocol.SSH
            ? string.IsNullOrWhiteSpace(s.Username) || (!s.UseKey && !s.UseAgent && s.RuntimeKeyText == null && string.IsNullOrEmpty(s.EffectivePassword()))
            : !string.IsNullOrEmpty(s.Username) && s.Username != "anonymous" && string.IsNullOrEmpty(s.EffectivePassword());
        if (needs || _authError != null)
        {
            var err = _authError; _authError = null;
            if (!AuthDialog.AskAndApply(s, AuthDialog.FieldsFor(s.Protocol), err)) return;
        }

        SetState(ConnState.Connecting);
        _overlayText.Text = L.F("Подключение к {0}:{1}…", s.Host, s.Port);
        _overlay.Visible = true; _overlay.BringToFront();
        IRemoteFs fs = s.Protocol == Protocol.FTP ? new FtpFs(s) : new SftpFs(s);
        var tcs = new TaskCompletionSource();
        _queue.Add(() => { try { fs.Connect(); tcs.SetResult(); } catch (Exception ex) { tcs.SetException(ex); } });
        try { await tcs.Task; }
        catch (Exception ex)
        {
            fs.Dispose();
            Diag.Error("session", Who, ex);
            SetState(ConnState.Disconnected);
            _overlayText.Text = L.T("Ошибка: ") + SshAuth.FriendlyError(ex) + L.T("\n\nДвойной щелчок — переподключить.");
            if (ex is Renci.SshNet.Common.SshAuthenticationException || ex is FluentFTP.Exceptions.FtpAuthenticationException)
            {
                s.RuntimePassword = null;
                _authError = L.T("Сервер отклонил вход: неверное имя пользователя или пароль.");
                BeginInvoke(Connect);
            }
            return;
        }
        _fs = fs;
        _overlay.Visible = false;
        SetState(ConnState.Connected);
        s.LastConnected = DateTime.Now;
        Status.Ip = TerminalView.ResolveIp(s.Host);
        Status.Protocol = fs.Describe;
        Log(L.F("Подключено к {0} ({1})", s.Host, fs.Describe));
        _remote.HomePath = fs.Home;
        if (_local.CurrentPath.Length == 0) await _local.Navigate(_local.HomePath);
        await _remote.Navigate(string.IsNullOrWhiteSpace(s.RemoteStartPath) ? fs.Home : s.RemoteStartPath);
        UpdateStatus();
        _remote.List.Focus();
    }

    void UpdateStatus()
    {
        Status.Extra = L.T("Путь: ") + _remote.CurrentPath;
        NotifyStatus();
    }

    public override void Disconnect()
    {
        var fs = _fs; _fs = null;
        if (fs != null) _queue.Add(() => fs.Dispose());
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        if (State is ConnState.Connected or ConnState.Connecting)
        {
            SetState(ConnState.Disconnected);
            _overlayText.Text = L.T("Отключено. Двойной щелчок — переподключить.");
            _overlay.Visible = true; _overlay.BringToFront();
        }
    }

    // ---------------------------------------------------------- folder sync

    void SyncFolders()
    {
        if (_fs == null || State != ConnState.Connected) { MessageBox.Show(FindForm(), L.T("Нет соединения"), L.T("Синхронизация папок")); return; }
        var lroot = _local.CurrentPath; var rroot = _remote.CurrentPath;
        if (string.IsNullOrEmpty(lroot) || !Directory.Exists(lroot))
        {
            MessageBox.Show(FindForm(), L.T("Откройте слева локальную папку, а справа — папку на сервере, которые нужно синхронизировать."), L.T("Синхронизация папок"));
            return;
        }
        bool winServer = _fs is FtpFs;   // FTP servers on Windows ignore case; SFTP is treated as case-sensitive
        using var d = new FolderSyncDialog(lroot, rroot, (up, del, ct) => RunFs(() =>
        {
            var l = FolderSync.ScanLocal(lroot, ct);
            var r = FolderSync.ScanRemote(_fs, rroot, ct);
            return up ? FolderSync.Plan(l, r, del, winServer) : FolderSync.Plan(r, l, del, true);
        }));
        if (d.ShowDialog(FindForm()) != DialogResult.OK || d.Steps == null) return;
        var steps = d.Steps; bool upload = d.Upload;
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        _queue.Add(() =>
        {
            int ok = 0, failed = 0;
            foreach (var s in steps)
            {
                if (ct.IsCancellationRequested) { Log(L.T("Синхронизация отменена.")); break; }
                var rp = RPath.Combine(rroot, s.Rel);
                var lp = LocalSyncPath(lroot, s.Rel);
                try
                {
                    if (lp == null) throw new InvalidOperationException(L.T("недопустимое имя"));
                    switch (s.Kind)
                    {
                        case FolderSync.Kind.MakeDir:
                            if (upload) _fs.Mkdir(rp); else Directory.CreateDirectory(lp);
                            break;
                        case FolderSync.Kind.Delete:
                            if (upload) _fs.Delete(new FsItem { FullPath = rp, Name = s.Rel.Split('/').Last(), IsDir = s.IsDir });
                            else if (s.IsDir) { if (Directory.Exists(lp) && !Directory.EnumerateFileSystemEntries(lp).Any()) Directory.Delete(lp); }
                            else File.Delete(lp);
                            Log(L.T("Удалено: ") + s.Rel);
                            break;
                        default:
                            var sw = Stopwatch.StartNew();
                            if (upload)
                            {
                                using var fs = new CancellableStream(File.OpenRead(lp), ct);
                                _fs.Upload(fs, rp, done => Progress("↑ " + s.Rel, done, s.Size, sw));
                            }
                            else
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(lp)!);
                                using (var fs = new CancellableStream(File.Create(lp), ct))
                                    _fs.Download(rp, fs, done => Progress("↓ " + s.Rel, done, s.Size, sw));
                                try { if (s.Time > DateTime.MinValue) File.SetLastWriteTime(lp, s.Time); } catch { }
                            }
                            break;
                    }
                    ok++;
                }
                catch (OperationCanceledException) { Log(L.T("Синхронизация отменена.")); break; }
                catch (Exception ex) { failed++; Log($"{s.Rel}: {ex.Message}"); }
            }
            Log(L.F("Синхронизация: выполнено {0}, ошибок {1}.", ok, failed));
            Done(failed == 0 ? L.T("Готово") : L.T("Готово с ошибками"));
            UI(async () => { await _local.Refresh(); await _remote.Refresh(); });
        });
    }

    /// <summary>Local path for a relative path from the server; null if a name would leave the folder.</summary>
    static string LocalSyncPath(string root, string rel)
    {
        var parts = rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(SafeName).ToArray();
        if (parts.Length == 0) return null;
        var p = Path.Combine(new[] { root }.Concat(parts).ToArray());
        return IsInside(p, root) ? p : null;
    }

    // ---------------------------------------------------------- transfers

    void Progress(string name, long done, long total, Stopwatch sw) => UI(() =>
    {
        int pct = total > 0 ? (int)Math.Min(100, done * 100 / total) : 0;
        _progress.Value = pct;
        var speed = sw.Elapsed.TotalSeconds > 0.2 ? SshMonitor.Fmt((long)(done / sw.Elapsed.TotalSeconds)) + L.T("/с") : "";
        _progressLabel.Text = $"{name}  {SshMonitor.Fmt(done)} / {SshMonitor.Fmt(total)}  {speed}";
    });

    void Done(string text) => UI(() => { _progress.Value = 0; _progressLabel.Text = text; });

    void UploadItems(string[] localPaths)
    {
        if (_fs == null || localPaths.Length == 0) return;
        var target = _remote.CurrentPath;
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        _queue.Add(() =>
        {
            int n = 0;
            try { foreach (var p in localPaths) n += UploadOne(p, target, ct); Log(L.F("Загружено файлов: {0}", n)); }
            catch (OperationCanceledException) { Log(L.T("Передача отменена")); }
            catch (Exception ex) { Log(L.T("Ошибка загрузки: ") + ex.Message); }
            Done(L.T("Готово"));
            UI(async () => { await _remote.Refresh(); UpdateStatus(); });
        });
    }

    int UploadOne(string local, string remoteDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var name = Path.GetFileName(local.TrimEnd('\\'));
        var rp = RPath.Combine(remoteDir, name);
        if (Directory.Exists(local))
        {
            try { _fs.Mkdir(rp); } catch { }
            int n = 0;
            foreach (var e in Directory.EnumerateFileSystemEntries(local)) n += UploadOne(e, rp, ct);
            return n;
        }
        var len = new FileInfo(local).Length;
        var sw = Stopwatch.StartNew();
        using (var fs = new CancellableStream(File.OpenRead(local), ct))
            _fs.Upload(fs, rp, done => Progress("↑ " + name, done, len, sw));
        Log(L.F("↑ {0} ({1}) за {2:0.0} с", name, SshMonitor.Fmt(len), sw.Elapsed.TotalSeconds));
        return 1;
    }

    void DownloadItems(List<FsItem> items)
    {
        if (_fs == null || items.Count == 0) return;
        var target = _local.CurrentPath;
        if (string.IsNullOrEmpty(target)) { MessageBox.Show(L.T("Выберите локальную папку в левой панели.")); return; }
        _cancel = new CancellationTokenSource();
        var ct = _cancel.Token;
        _queue.Add(() =>
        {
            int n = 0;
            try { foreach (var i in items) n += DownloadOne(i, target, ct, 0); Log(L.F("Скачано файлов: {0}", n)); }
            catch (OperationCanceledException) { Log(L.T("Передача отменена")); }
            catch (Exception ex) { Log(L.T("Ошибка скачивания: ") + ex.Message); }
            Done(L.T("Готово"));
            UI(async () => await _local.Refresh());
        });
    }

    int DownloadOne(FsItem item, string localDir, CancellationToken ct, int depth)
    {
        ct.ThrowIfCancellationRequested();
        var lp = Path.Combine(localDir, SafeName(item.Name));
        // never write outside the folder chosen in the left panel, whatever names the server sends
        if (!IsInside(lp, localDir)) { Log(L.F("Пропущено (недопустимое имя): {0}", item.Name)); return 0; }
        if (item.IsDir)
        {
            // a link to a parent folder would recurse forever and fill the disk
            if (depth > 0 && item.IsLink) { Log(L.F("Пропущена ссылка на папку: {0}", item.FullPath)); return 0; }
            if (depth > 64) { Log(L.F("Слишком глубокая вложенность, пропущено: {0}", item.FullPath)); return 0; }
            Directory.CreateDirectory(lp);
            int n = 0;
            foreach (var ch in _fs.List(item.FullPath)) n += DownloadOne(ch, lp, ct, depth + 1);
            return n;
        }
        var sw = Stopwatch.StartNew();
        using (var fs = new CancellableStream(File.Create(lp), ct))
            _fs.Download(item.FullPath, fs, done => Progress("↓ " + item.Name, done, item.Size, sw));
        Log(L.F("↓ {0} ({1}) за {2:0.0} с", item.Name, SshMonitor.Fmt(item.Size), sw.Elapsed.TotalSeconds));
        return 1;
    }

    static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>
    /// A server-supplied name made safe as one Windows file name: no separators or ':' (alternate streams),
    /// no trailing dots/spaces (Windows drops them — "a.exe." would become "a.exe"), no "." / "..", no device names.
    /// </summary>
    internal static string SafeName(string n)
    {
        n ??= "";
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        n = n.TrimEnd('.', ' ');
        if (n.Length == 0 || n.Trim('.').Length == 0) n = "_" + n.Length;
        var stem = n.Split('.')[0].TrimEnd(' ');
        if (ReservedNames.Contains(stem)) n = "_" + n;
        if (n.Length > 200) n = n[..200];
        return n;
    }

    static bool IsInside(string path, string dir)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool AssocIsDangerous(string ext);

    /// <summary>Files Windows would run rather than open (exe, bat, ps1, lnk, hta, js, msi, reg, url …).</summary>
    internal static bool IsDangerous(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return false;
        try { if (AssocIsDangerous(ext)) return true; } catch { }
        return ext.ToLowerInvariant() is ".exe" or ".com" or ".bat" or ".cmd" or ".ps1" or ".psm1" or ".vbs" or ".vbe" or ".js" or ".jse"
            or ".wsf" or ".wsh" or ".hta" or ".lnk" or ".url" or ".scr" or ".pif" or ".msi" or ".msp" or ".cpl" or ".jar" or ".reg"
            or ".scf" or ".appref-ms" or ".application" or ".settingcontent-ms" or ".library-ms" or ".search-ms" or ".searchconnector-ms"
            or ".xll" or ".chm" or ".iso" or ".img" or ".vhd" or ".vhdx" or ".msc" or ".gadget" or ".inf" or ".diagcab" or ".appx" or ".msix";
    }

    static string TempRoot => Path.Combine(Path.GetTempPath(), "RemoteHub");

    /// <summary>Removes the session's temp copies of remote files (opened for editing) — they may hold secrets.</summary>
    void CleanTemp()
    {
        try { var d = Path.Combine(TempRoot, Info.Id); if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
    }

    /// <summary>On start-up: drops temp copies left by earlier runs (nothing uploads them back any more).</summary>
    public static void CleanStaleTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            // older than a day: a second running RemoteHub may still be editing fresher ones
            foreach (var d in Directory.GetDirectories(TempRoot))
                try { if (Directory.GetLastWriteTime(d) < DateTime.Now.AddDays(-1)) Directory.Delete(d, true); } catch { }
        }
        catch { }
    }

    /// <summary>The editor from the settings, or the first one found: VS Code, Notepad++, Notepad.</summary>
    static string EditorPath()
    {
        var set = Store.Settings.TextEditor;
        if (!string.IsNullOrWhiteSpace(set) && File.Exists(Environment.ExpandEnvironmentVariables(set))) return Environment.ExpandEnvironmentVariables(set);
        var la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var c in new[]
        {
            Path.Combine(la, "Programs", "Microsoft VS Code", "Code.exe"),
            Path.Combine(pf, "Microsoft VS Code", "Code.exe"),
            Path.Combine(pf, "Notepad++", "notepad++.exe"),
        })
            if (File.Exists(c)) return c;
        return "notepad.exe";
    }

    static string EditorName()
    {
        var p = EditorPath();
        return p.EndsWith("Code.exe", StringComparison.OrdinalIgnoreCase) ? "VS Code"
             : p.EndsWith("notepad++.exe", StringComparison.OrdinalIgnoreCase) ? "Notepad++"
             : Path.GetFileNameWithoutExtension(p);
    }

    void ChooseEditor()
    {
        using var d = new OpenFileDialog { Filter = L.T("Программы|*.exe"), Title = L.T("Текстовый редактор для файлов с сервера") };
        var cur = EditorPath();
        if (File.Exists(cur)) d.InitialDirectory = Path.GetDirectoryName(cur);
        if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
        Store.Settings.TextEditor = d.FileName;
        Store.SaveSettings();
        Log(L.F("Текстовый редактор: {0}", d.FileName));
    }

    /// <summary>Download to temp, open with the default app (or the text editor), upload back on save.</summary>
    void EditRemote(FsItem item, bool inEditor = false)
    {
        if (_fs == null) return;
        var dir = Path.Combine(TempRoot, Info.Id, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var lp = Path.Combine(dir, SafeName(item.Name));
        _queue.Add(() =>
        {
            try
            {
                var sw = Stopwatch.StartNew();
                using (var fs = File.Create(lp)) _fs.Download(item.FullPath, fs, d => Progress("↓ " + item.Name, d, item.Size, sw));
                Done(L.T("Готово"));
                UI(() =>
                {
                    // the server picks the name: a ".exe" / ".lnk" / ".hta" … would run on this PC, not open
                    bool asText = IsDangerous(lp) && !Dialogs.Confirm(L.T("Открыть файл"),
                        L.F("«{0}» — исполняемый файл (программа, скрипт или ярлык).\n", item.Name) +
                        L.T("Если его запустить, он выполнится на ЭТОМ компьютере с вашими правами.\n\nЗапустить? («Нет» — открыть как текст в Блокноте)"),
                        L.T("Запустить"), L.T("Нет"), defaultNo: true);
                    if (asText) Process.Start("notepad.exe", $"\"{lp}\"");
                    else if (inEditor)
                    {
                        var psi = new ProcessStartInfo(EditorPath()) { UseShellExecute = false };
                        psi.ArgumentList.Add(lp);
                        try { Process.Start(psi); } catch { Process.Start("notepad.exe", $"\"{lp}\""); }
                    }
                    else
                    {
                        try { Process.Start(new ProcessStartInfo(lp) { UseShellExecute = true }); }
                        catch { Process.Start("notepad.exe", $"\"{lp}\""); }
                    }
                    var w = new FileSystemWatcher(dir, Path.GetFileName(lp)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
                    DateTime last = DateTime.MinValue;
                    // what the server had when we downloaded / last uploaded: someone else's change is not overwritten silently
                    var known = (time: item.Modified, size: item.Size);
                    w.Changed += (_, _) =>
                    {
                        if ((DateTime.Now - last).TotalSeconds < 1.5) return;
                        last = DateTime.Now;
                        _queue.Add(() =>
                        {
                            Thread.Sleep(400);
                            try
                            {
                                var now = RemoteStat(item);
                                if (now != null && ((now.Modified - known.time).Duration().TotalSeconds > 2 || now.Size != known.size))
                                {
                                    bool overwrite = Dialogs.InvokeUI(() => Dialogs.Confirm(L.T("Файл изменён на сервере"),
                                        L.F("«{0}» изменили на сервере после того, как вы его открыли ({1:dd.MM HH:mm:ss}).\n\nЗаписать вашу версию поверх?", item.FullPath, now.Modified),
                                        L.T("Записать поверх"), L.T("Не записывать"), defaultNo: true, onTop: true));
                                    if (!overwrite) { Log(L.F("Не сохранено (файл изменён на сервере): {0}", item.FullPath)); return; }
                                }
                                using (var fs = new FileStream(lp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                                    _fs?.Upload(fs, item.FullPath, _ => { });
                                var after = RemoteStat(item);
                                if (after != null) known = (after.Modified, after.Size);
                                Log(L.F("Изменения сохранены на сервер: {0}", item.FullPath));
                            }
                            catch (Exception ex) { Log(L.T("Не удалось сохранить на сервер: ") + ex.Message); }
                        });
                    };
                    _watchers.Add(w);
                    Log(L.F("Открыт для редактирования: {0} (сохранение загрузит файл обратно)", item.FullPath));
                });
            }
            catch (Exception ex) { Log(L.T("Ошибка: ") + ex.Message); Done(L.T("Ошибка")); }
        });
    }

    /// <summary>Current size/time of a remote file (from its folder listing), or null. Runs on the worker.</summary>
    FsItem RemoteStat(FsItem item)
    {
        try { return _fs?.List(RPath.Parent(item.FullPath)).FirstOrDefault(x => x.Name == item.Name); }
        catch { return null; }
    }

    async Task Chmod()
    {
        var sel = _remote.Selected();
        if (sel.Count == 0) return;
        var cur = PermsToOctal(sel[0].Perms);
        var v = Dialogs.Input(L.T("Права доступа"), L.F("Восьмеричные права для {0} (например 755):", (sel.Count == 1 ? sel[0].Name : sel.Count + L.T(" объектов"))), false, cur);
        if (v == null) return;
        try
        {
            int mode = Convert.ToInt32(v.Trim(), 8);
            await RunFs(() => { foreach (var i in sel) _fs.Chmod(i.FullPath, mode); return true; });
            await _remote.Refresh();
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "chmod"); }
    }

    static string PermsToOctal(string p)
    {
        if (string.IsNullOrEmpty(p) || p.Length < 10) return "644";
        int v = 0;
        for (int i = 1; i < 10; i++) if (p[i] != '-') v |= 1 << (9 - i);
        return Convert.ToString(v, 8);
    }

    public override void FocusSession() => _remote.List.Focus();
    public override bool CanOpenSftp => false;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _cancel.Cancel();
            Disconnect();
            _queue.CompleteAdding();
            CleanTemp();
        }
        base.Dispose(disposing);
    }

    /// <summary>Wraps a stream so a transfer can be cancelled between reads/writes.</summary>
    class CancellableStream : Stream
    {
        readonly Stream _s; readonly CancellationToken _ct;
        public CancellableStream(Stream s, CancellationToken ct) { _s = s; _ct = ct; }
        public override int Read(byte[] b, int o, int c) { _ct.ThrowIfCancellationRequested(); return _s.Read(b, o, c); }
        public override void Write(byte[] b, int o, int c) { _ct.ThrowIfCancellationRequested(); _s.Write(b, o, c); }
        public override bool CanRead => _s.CanRead; public override bool CanSeek => _s.CanSeek; public override bool CanWrite => _s.CanWrite;
        public override long Length => _s.Length;
        public override long Position { get => _s.Position; set => _s.Position = value; }
        public override void Flush() => _s.Flush();
        public override long Seek(long o, SeekOrigin so) => _s.Seek(o, so);
        public override void SetLength(long v) => _s.SetLength(v);
        protected override void Dispose(bool d) { if (d) _s.Dispose(); base.Dispose(d); }
    }
}
