using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using RemoteHub.Core;
using RemoteHub.Sessions;
using Renci.SshNet;

namespace RemoteHub.UI;

/// <summary>A key pair made on this PC (private key kept only in memory until saved).</summary>
public sealed class SshKeyPair
{
    public string Private, Public, Fingerprint, Comment;

    /// <summary>Ed25519 through Windows' own ssh-keygen; RSA 4096 is made in .NET (no extra programs).</summary>
    public static SshKeyPair Generate(bool ed25519, string comment)
    {
        comment = new string((comment ?? "").Where(ch => ch >= ' ' && ch != '\'' && ch != '"' && ch != '\\' && ch != '`' && ch != '$').ToArray()).Trim();
        if (ed25519)
        {
            var keygen = KeygenPath() ?? throw new InvalidOperationException(L.T("Не найден ssh-keygen (компонент Windows «Клиент OpenSSH»). Выберите RSA 4096 — он создаётся без внешних программ."));
            var dir = Path.Combine(Path.GetTempPath(), "RemoteHub", "k" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "id");
            try
            {
                Exec(keygen, "-q", "-t", "ed25519", "-N", "", "-C", comment, "-f", file);
                var k = new SshKeyPair { Private = File.ReadAllText(file), Public = File.ReadAllText(file + ".pub").Trim(), Comment = comment };
                k.Fingerprint = FingerprintOf(k.Public);
                return k;
            }
            finally
            {
                foreach (var f in new[] { file, file + ".pub" })
                    try { if (File.Exists(f)) { File.WriteAllBytes(f, new byte[new FileInfo(f).Length]); File.Delete(f); } } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }
        using var rsa = RSA.Create(4096);
        var p = rsa.ExportParameters(false);
        var blob = new MemoryStream();
        void Str(byte[] b) { var len = BitConverter.GetBytes(b.Length); Array.Reverse(len); blob.Write(len); blob.Write(b); }
        byte[] Mpint(byte[] b) => b.Length > 0 && (b[0] & 0x80) != 0 ? new byte[] { 0 }.Concat(b).ToArray() : b;
        Str(Encoding.ASCII.GetBytes("ssh-rsa")); Str(Mpint(p.Exponent)); Str(Mpint(p.Modulus));
        var pub = "ssh-rsa " + Convert.ToBase64String(blob.ToArray()) + (comment.Length > 0 ? " " + comment : "");
        var kp = new SshKeyPair { Private = rsa.ExportRSAPrivateKeyPem() + "\n", Public = pub, Comment = comment };
        kp.Fingerprint = FingerprintOf(pub);
        return kp;
    }

    /// <summary>"SHA256:…" of an OpenSSH public key line, the way ssh-keygen -l prints it.</summary>
    public static string FingerprintOf(string publicLine)
    {
        var parts = (publicLine ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return "";
        try { return "SHA256:" + Convert.ToBase64String(SHA256.HashData(Convert.FromBase64String(parts[1]))).TrimEnd('='); }
        catch { return ""; }
    }

    static string KeygenPath()
    {
        var sys = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "OpenSSH", "ssh-keygen.exe");
        if (File.Exists(sys)) return sys;
        var native = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative", "OpenSSH", "ssh-keygen.exe");
        return File.Exists(native) ? native : null;
    }

    static void Exec(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var pr = Process.Start(psi);
        pr.StandardInput.Close();
        var err = pr.StandardError.ReadToEnd();
        pr.WaitForExit(30000);
        if (pr.ExitCode != 0) throw new InvalidOperationException("ssh-keygen: " + err.Trim());
    }

    /// <summary>Appends the public key to ~/.ssh/authorized_keys of the session's account (once). Blocking.</summary>
    public static void InstallOn(SessionInfo s, string publicLine)
    {
        var line = publicLine.Trim();
        if (line.Contains('\'') || line.Contains('\n')) throw new InvalidOperationException("bad key");
        using var jump = JumpTunnel.Open(s);
        using var c = new SshClient(SshAuth.Build(s, jump?.Host, jump?.Port ?? 0));
        SshAuth.AttachHostKeyCheck(c, s);
        c.Connect();
        var cmd = "umask 077; mkdir -p ~/.ssh && touch ~/.ssh/authorized_keys && chmod 700 ~/.ssh && chmod 600 ~/.ssh/authorized_keys && " +
                  $"(grep -qxF '{line}' ~/.ssh/authorized_keys && echo RH_EXISTS || (echo '{line}' >> ~/.ssh/authorized_keys && echo RH_ADDED))";
        var r = c.RunCommand(cmd);
        c.Disconnect();
        if (!r.Result.Contains("RH_")) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.Error) ? L.T("Сервер не подтвердил запись ключа.") : r.Error.Trim());
    }
}

/// <summary>Tools → SSH keys: make a key, keep it in Bitwarden, put it on a server.</summary>
public sealed class SshKeyDialog : Form
{
    SshKeyPair _key;
    string _bwId, _bwName;
    readonly ComboBox _type, _server;
    readonly TextBox _comment, _pub, _bwNameBox;
    readonly Label _fp, _status;
    readonly Button _gen, _fromBw, _copy, _saveBw, _saveFile, _install;
    readonly CheckBox _bind;

    sealed class SrvItem { public SessionInfo S; public override string ToString() => $"{S.Name}  ({(string.IsNullOrEmpty(S.Username) ? "" : S.Username + "@")}{S.Host})"; }

    SshKeyDialog(SessionInfo preselect)
    {
        Text = L.T("SSH-ключи");
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = false;
        ClientSize = new Size(640, 620);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14, 10, 14, 10), AutoScroll = true };
        Label H(string t) => new() { Text = t, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), Padding = new Padding(0, 8, 0, 4) };
        Label Note(string t) => new() { Text = t, AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.TextDim, Padding = new Padding(0, 2, 0, 4) };
        FlowLayoutPanel Line(params Control[] cs) { var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) }; f.Controls.AddRange(cs); return f; }

        // 1. the key
        _type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
        _type.Items.AddRange(new object[] { L.T("Ed25519 (рекомендуется)"), "RSA 4096" });
        _type.SelectedIndex = 0;
        _comment = new TextBox { Width = 260, Text = $"{Environment.UserName}@{Environment.MachineName} {DateTime.Now:yyyy-MM-dd}" };
        _gen = new Button { Text = L.T("Создать ключ"), AutoSize = true };
        _fromBw = new Button { Text = L.T("Взять из Bitwarden…"), AutoSize = true };
        _pub = new TextBox { Multiline = true, ReadOnly = true, Width = 600, Height = 64, Font = new Font("Consolas", 8.5f), ScrollBars = ScrollBars.Vertical };
        _fp = new Label { AutoSize = true, ForeColor = Theme.TextDim };
        _copy = new Button { Text = L.T("Копировать открытый ключ"), AutoSize = true, Enabled = false };

        // 2. where to keep it
        _bwNameBox = new TextBox { Width = 300 };
        _saveBw = new Button { Text = L.T("Сохранить в Bitwarden"), AutoSize = true, Enabled = false };
        _saveFile = new Button { Text = L.T("Сохранить в файл…"), AutoSize = true, Enabled = false };

        // 3. put it on a server
        _server = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 380 };
        foreach (var s in Store.Root.AllSessions().Where(x => x.Protocol is Protocol.SSH or Protocol.SFTP).OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var it = new SrvItem { S = s };
            _server.Items.Add(it);
            if (s == preselect) _server.SelectedItem = it;
        }
        if (_server.SelectedIndex < 0 && _server.Items.Count > 0) _server.SelectedIndex = 0;
        _install = new Button { Text = L.T("Установить на сервер"), AutoSize = true, Enabled = false };
        _bind = new CheckBox { Text = L.T("Входить в эту сессию по ключу из Bitwarden"), AutoSize = true, Checked = true, Enabled = false };
        _status = new Label { AutoSize = true, MaximumSize = new Size(600, 0), Padding = new Padding(0, 8, 0, 0) };

        root.Controls.Add(H(L.T("1. Ключ")));
        root.Controls.Add(Line(new Label { Text = L.T("Тип:"), AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, _type, new Label { Text = L.T("Комментарий:"), AutoSize = true, Padding = new Padding(8, 6, 0, 0) }, _comment));
        root.Controls.Add(Line(_gen, _fromBw));
        root.Controls.Add(_pub);
        root.Controls.Add(Line(_copy, _fp));
        root.Controls.Add(H(L.T("2. Хранение")));
        root.Controls.Add(Note(L.T("Рекомендуем Bitwarden: закрытый ключ хранится зашифрованным в хранилище, на диск не пишется, и RemoteHub подставляет его при входе.")));
        root.Controls.Add(Line(new Label { Text = L.T("Имя записи:"), AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, _bwNameBox));
        root.Controls.Add(Line(_saveBw, _saveFile));
        root.Controls.Add(H(L.T("3. Установка на сервер")));
        root.Controls.Add(Note(L.T("Открытый ключ дописывается в ~/.ssh/authorized_keys учётной записи сессии (как ssh-copy-id). Вход — тем способом, что сейчас настроен в сессии.")));
        root.Controls.Add(Line(_server, _install));
        root.Controls.Add(_bind);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 8, 10, 8) };
        var close = new Button { Text = L.T("Закрыть"), AutoSize = true, DialogResult = DialogResult.Cancel };
        bottom.Controls.Add(close);
        CancelButton = close;
        // the status sits above the buttons, outside the scrolling area: a two-line message (a path) stays whole
        _status.Dock = DockStyle.Bottom;
        _status.Padding = new Padding(14, 6, 14, 0);
        _status.MaximumSize = new Size(ClientSize.Width, 0);
        Controls.Add(root); Controls.Add(_status); Controls.Add(bottom);

        _gen.Click += async (_, _) =>
        {
            if (_key != null && _bwId == null && MessageBox.Show(this, L.T("Текущий ключ ещё не сохранён. Создать новый вместо него?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Busy(L.T("Создание ключа…"));
            try
            {
                bool ed = _type.SelectedIndex == 0; var cm = _comment.Text;
                var k = await Task.Run(() => SshKeyPair.Generate(ed, cm));
                SetKey(k, null, null);
                Done(L.T("Ключ создан. Сохраните его — закрытая часть пока только в памяти."));
            }
            catch (Exception ex) { Done(ex.Message, true); }
        };
        _fromBw.Click += (_, _) =>
        {
            if (!Bitwarden.EnsureUnlocked(this)) return;
            var it = VaultPickerForm.Pick(this, "");
            if (it == null) return;
            if (!it.IsSshKey || string.IsNullOrWhiteSpace(it.PublicKey)) { Done(L.T("Выбранная запись — не SSH-ключ."), true); return; }
            SetKey(new SshKeyPair { Private = it.PrivateKey, Public = it.PublicKey.Trim(), Fingerprint = string.IsNullOrEmpty(it.Fingerprint) ? SshKeyPair.FingerprintOf(it.PublicKey) : it.Fingerprint }, it.Id, it.Name);
            Done(L.F("Взят ключ «{0}» из Bitwarden.", it.Name));
        };
        _copy.Click += (_, _) => { try { Clipboard.SetText(_key.Public); Done(L.T("Открытый ключ скопирован.")); } catch { } };
        _saveBw.Click += async (_, _) =>
        {
            if (_key == null || !Bitwarden.EnsureUnlocked(this)) return;
            var name = string.IsNullOrWhiteSpace(_bwNameBox.Text) ? "SSH " + _key.Comment : _bwNameBox.Text.Trim();
            Busy(L.T("Сохранение в Bitwarden…"));
            try
            {
                var k = _key; var folder = Store.Settings.BitwardenFolder;
                var id = await Task.Run(() =>
                {
                    string fid = null;
                    try { if (!string.IsNullOrWhiteSpace(folder)) fid = Bitwarden.EnsureFolder(folder); } catch { }
                    return Bitwarden.SaveSshKey(name, k.Private, k.Public, k.Fingerprint, L.T("Создано RemoteHub"), fid);
                });
                _bwId = id; _bwName = name;
                Done(L.F("Сохранено в Bitwarden: «{0}».", name));
            }
            catch (Exception ex) { Done(L.T("Bitwarden не сохранил ключ: ") + ex.Message, true); }
            Sync();
        };
        _saveFile.Click += (_, _) =>
        {
            if (_key == null) return;
            using var d = new SaveFileDialog { FileName = _type.SelectedIndex == 0 ? "id_ed25519" : "id_rsa", Filter = L.T("Закрытый ключ|*.*"), InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh") };
            if (d.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                File.WriteAllText(d.FileName, _key.Private.Replace("\r\n", "\n"));
                File.WriteAllText(d.FileName + ".pub", _key.Public + "\n");
                Done(L.F("Сохранено: {0} и {0}.pub. Файл не защищён паролем — храните его только у себя.", d.FileName));
            }
            catch (Exception ex) { Done(ex.Message, true); }
        };
        _install.Click += async (_, _) =>
        {
            if (_key == null || _server.SelectedItem is not SrvItem si) return;
            var s = si.S;
            if (!Vault.Prepare(s) || !Vault.PrepareJumps(s)) return;
            if (string.IsNullOrWhiteSpace(s.Username) || (!s.UseKey && !s.UseAgent && s.RuntimeKeyText == null && string.IsNullOrEmpty(s.EffectivePassword())))
                if (!AuthDialog.AskAndApply(s, AuthDialog.FieldsFor(Protocol.SSH))) return;
            Busy(L.F("Установка ключа на {0}…", s.Host));
            try
            {
                var pub = _key.Public;
                await Task.Run(() => SshKeyPair.InstallOn(s, pub));
                var msg = L.F("Ключ установлен на {0} для {1}.", s.Host, s.Username);
                if (_bind.Checked && _bind.Enabled && _bwId != null)
                {
                    s.CredSource = "bitwarden"; s.BitwardenItemId = _bwId; s.BitwardenItemName = _bwName;
                    s.UseKey = false;
                    Program.MainWin?.SaveSessionChanges(s);
                    msg += " " + L.T("Сессия теперь входит по ключу из Bitwarden.");
                }
                Done(msg);
            }
            catch (Exception ex) { Done(SshAuth.FriendlyError(ex), true); }
        };
        Theme.Apply(this);
        Sync();
    }

    void SetKey(SshKeyPair k, string bwId, string bwName)
    {
        _key = k; _bwId = bwId; _bwName = bwName;
        _pub.Text = k.Public;
        _fp.Text = k.Fingerprint;
        _bwNameBox.Text = bwName ?? "SSH " + (string.IsNullOrEmpty(k.Comment) ? DateTime.Now.ToString("yyyy-MM-dd") : k.Comment);
        Sync();
    }

    void Sync()
    {
        bool has = _key != null;
        _copy.Enabled = _saveFile.Enabled = _install.Enabled = has && _server.Items.Count > 0 || has;
        _install.Enabled = has && _server.Items.Count > 0;
        _saveFile.Enabled = has && !string.IsNullOrEmpty(_key?.Private);
        _saveBw.Enabled = has && _bwId == null;
        _bind.Enabled = _bwId != null;
        _bwNameBox.Enabled = _bwId == null;
        // the recommended path stands out until it is done
        _saveBw.BackColor = _saveBw.Enabled ? Theme.Accent : Theme.Panel;
        _saveBw.ForeColor = _saveBw.Enabled ? Theme.AccentText : Theme.TextDim;
    }

    void Busy(string text) { UseWaitCursor = true; Enabled = false; _status.ForeColor = Theme.TextDim; _status.Text = text; }
    void Done(string text, bool error = false)
    {
        UseWaitCursor = false; Enabled = true;
        _status.ForeColor = error ? Color.IndianRed : Theme.Text;
        _status.Text = text;
        Sync();
    }

    public static void ShowFor(IWin32Window owner, SessionInfo preselect = null)
    {
        using var d = new SshKeyDialog(preselect);
        d.ShowDialog(owner);
    }
}
