using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Shells this PC can open besides PowerShell/CMD: WSL distributions, Docker containers, Kubernetes pods.</summary>
public static class LocalTargets
{
    public enum Kind { Wsl, Docker, Kubernetes }

    public sealed class Target
    {
        public string Name, Detail, Command;
        public override string ToString() => Name;
    }

    // names go into a command line: only what these tools allow in names
    static readonly Regex SafeName = new(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,252}$");
    const string ShellInside = "sh -c \"command -v bash >/dev/null && exec bash || exec sh\"";

    public static string Title(Kind k) => k switch { Kind.Wsl => "WSL", Kind.Docker => "Docker", _ => "Kubernetes" };

    /// <summary>Lists the targets of one kind. Throws with a readable message when the tool is missing or fails.</summary>
    public static List<Target> List(Kind k) => k switch
    {
        Kind.Wsl => Wsl(),
        Kind.Docker => Docker(),
        _ => Pods(),
    };

    static List<Target> Wsl()
    {
        var wsl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");
        if (!File.Exists(wsl)) throw new InvalidOperationException(L.T("WSL не установлен на этом ПК."));
        var (code, o, _) = Run(wsl, Encoding.Unicode, "-l", "-q");
        var list = o.Split('\n').Select(x => x.Trim('\r', ' ', '\0')).Where(x => x.Length > 0 && SafeName.IsMatch(x))
            .Select(n => new Target { Name = n, Detail = L.T("дистрибутив WSL"), Command = $"wsl.exe -d {n}" }).ToList();
        if (list.Count == 0) throw new InvalidOperationException(code == 0 ? L.T("В WSL нет установленных дистрибутивов (wsl --install).") : L.T("WSL не установлен на этом ПК."));
        return list;
    }

    static List<Target> Docker()
    {
        var (code, o, e) = Run("docker", Encoding.UTF8, "ps", "--format", "{{.Names}}\t{{.Image}}\t{{.Status}}");
        if (code != 0) throw new InvalidOperationException(L.T("Docker не отвечает: ") + FirstLine(e, o));
        var list = new List<Target>();
        foreach (var line in o.Split('\n'))
        {
            var p = line.Trim('\r').Split('\t');
            if (p.Length < 3 || !SafeName.IsMatch(p[0])) continue;
            list.Add(new Target { Name = p[0], Detail = $"{p[1]} · {p[2]}", Command = $"docker exec -it {p[0]} {ShellInside}" });
        }
        if (list.Count == 0) throw new InvalidOperationException(L.T("Нет запущенных контейнеров."));
        return list;
    }

    static List<Target> Pods()
    {
        var (code, o, e) = Run("kubectl", Encoding.UTF8, "get", "pods", "-A", "--no-headers",
            "-o", "custom-columns=NS:.metadata.namespace,NAME:.metadata.name,PHASE:.status.phase");
        if (code != 0) throw new InvalidOperationException(L.T("kubectl не отвечает: ") + FirstLine(e, o));
        var list = new List<Target>();
        foreach (var line in o.Split('\n'))
        {
            var p = line.Trim('\r').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 3 || !SafeName.IsMatch(p[0]) || !SafeName.IsMatch(p[1])) continue;
            if (p[2] != "Running") continue;
            list.Add(new Target { Name = p[1], Detail = L.F("пространство {0}", p[0]), Command = $"kubectl exec -it -n {p[0]} {p[1]} -- {ShellInside}" });
        }
        if (list.Count == 0) throw new InvalidOperationException(L.T("Нет работающих подов в текущем контексте kubectl."));
        return list;
    }

    static string FirstLine(string a, string b)
    {
        var s = (string.IsNullOrWhiteSpace(a) ? b : a) ?? "";
        return s.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
    }

    static (int code, string stdout, string stderr) Run(string exe, Encoding enc, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = enc, StandardErrorEncoding = enc,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(L.F("Программа {0} не найдена (её нет в PATH).", exe));
        }
        using (p)
        {
            var err = p.StandardError.ReadToEndAsync();
            var o = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(20000)) { try { p.Kill(true); } catch { } throw new InvalidOperationException(L.F("{0} не ответил за 20 с.", exe)); }
            return (p.ExitCode, o, err.Result);
        }
    }
}

/// <summary>File → WSL / Docker / Kubernetes: pick a distribution, container or pod and open a terminal in it.</summary>
public sealed class LocalTargetPicker : Form
{
    readonly ComboBox _kind;
    readonly ListView _list;
    readonly Label _status;
    readonly Button _open, _save, _refresh;
    readonly bool _forDialog;
    public LocalTargets.Target Picked { get; private set; }
    public bool SaveAsSession { get; private set; }

    LocalTargetPicker(bool forDialog)
    {
        _forDialog = forDialog;
        Text = "WSL / Docker / Kubernetes";
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false; MinimizeBox = false;
        ClientSize = new Size(580, 400);
        MinimumSize = new Size(460, 300);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(10, 9, 10, 0), WrapContents = false };
        _kind = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160 };
        foreach (var k in Enum.GetValues<LocalTargets.Kind>()) _kind.Items.Add(LocalTargets.Title(k));
        _kind.SelectedIndex = Math.Clamp(Store.Settings.LocalTargetKind, 0, 2);
        _refresh = new Button { Text = L.T("Обновить"), AutoSize = true, Image = Icons.Tool(Icons.Refresh), TextImageRelation = TextImageRelation.ImageBeforeText };
        top.Controls.Add(_kind); top.Controls.Add(_refresh);

        _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle };
        _list.Columns.Add(L.T("Имя"), 200);
        _list.Columns.Add(L.T("Подробности"), 340);
        var mid = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 10, 0) };
        mid.Controls.Add(_list);
        _status = new Label { Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(10, 0, 10, 0), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.TextDim };

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var cancel = new Button { Text = L.T("Отмена"), AutoSize = true, DialogResult = DialogResult.Cancel };
        _open = new Button { Text = forDialog ? L.T("Выбрать") : L.T("Открыть"), AutoSize = true, Enabled = false };
        _save = new Button { Text = L.T("Сохранить как сессию"), AutoSize = true, Enabled = false, Visible = !forDialog };
        bottom.Controls.Add(cancel); bottom.Controls.Add(_open); bottom.Controls.Add(_save);
        CancelButton = cancel;

        Controls.Add(mid); Controls.Add(top); Controls.Add(_status); Controls.Add(bottom);

        _kind.SelectedIndexChanged += async (_, _) => { Store.Settings.LocalTargetKind = _kind.SelectedIndex; await Fill(); };
        _refresh.Click += async (_, _) => await Fill();
        _list.SelectedIndexChanged += (_, _) => _open.Enabled = _save.Enabled = _list.SelectedItems.Count > 0;
        _list.DoubleClick += (_, _) => Accept(false);
        _list.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Accept(false); } };
        _open.Click += (_, _) => Accept(false);
        _save.Click += (_, _) => Accept(true);
        Shown += async (_, _) => await Fill();
        Theme.Apply(this);
    }

    void Accept(bool save)
    {
        if (_list.SelectedItems.Count == 0) return;
        Picked = (LocalTargets.Target)_list.SelectedItems[0].Tag;
        SaveAsSession = save;
        DialogResult = DialogResult.OK;
    }

    async Task Fill()
    {
        var kind = (LocalTargets.Kind)_kind.SelectedIndex;
        _list.Items.Clear(); _open.Enabled = _save.Enabled = false;
        _status.ForeColor = Theme.TextDim;
        _status.Text = L.T("Поиск…");
        _refresh.Enabled = _kind.Enabled = false;
        try
        {
            var list = await Task.Run(() => LocalTargets.List(kind));
            if (IsDisposed || _kind.SelectedIndex != (int)kind) return;
            foreach (var t in list) _list.Items.Add(new ListViewItem(new[] { t.Name, t.Detail }) { Tag = t });
            if (_list.Items.Count > 0) _list.Items[0].Selected = true;
            _status.Text = L.F("Найдено: {0}", list.Count);
        }
        catch (Exception ex)
        {
            if (IsDisposed) return;
            _status.ForeColor = Color.IndianRed;
            _status.Text = ex.Message;
        }
        finally { if (!IsDisposed) { _refresh.Enabled = _kind.Enabled = true; } }
    }

    /// <summary>File menu: returns the picked target (null = cancelled).</summary>
    public static (LocalTargets.Target target, bool save) Pick(IWin32Window owner)
    {
        using var f = new LocalTargetPicker(false);
        return f.ShowDialog(owner) == DialogResult.OK ? (f.Picked, f.SaveAsSession) : (null, false);
    }

    /// <summary>Session properties: only picks a command.</summary>
    public static LocalTargets.Target PickCommand(IWin32Window owner)
    {
        using var f = new LocalTargetPicker(true);
        return f.ShowDialog(owner) == DialogResult.OK ? f.Picked : null;
    }
}
