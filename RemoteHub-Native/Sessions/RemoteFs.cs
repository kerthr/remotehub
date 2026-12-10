using FluentFTP;
using RemoteHub.Core;
using Renci.SshNet;

namespace RemoteHub.Sessions;

public class FsItem
{
    public string Name;
    public string FullPath;
    public bool IsDir;
    public bool IsLink;
    public long Size;
    public DateTime Modified;
    public string Perms = "";
    public string Owner = "";
}

public interface IRemoteFs : IDisposable
{
    void Connect();
    bool IsConnected { get; }
    string Home { get; }
    List<FsItem> List(string path);
    void Download(string remote, Stream local, Action<long> progress);
    void Upload(Stream local, string remote, Action<long> progress);
    void Mkdir(string path);
    void Delete(FsItem item);
    void Rename(string from, string to);
    void Chmod(string path, int mode);
    string Describe { get; }
}

public static class RPath
{
    public static string Combine(string dir, string name) => (dir.EndsWith("/") ? dir : dir + "/") + name;
    public static string Parent(string p)
    {
        if (string.IsNullOrEmpty(p) || p == "/") return "/";
        p = p.TrimEnd('/');
        var i = p.LastIndexOf('/');
        return i <= 0 ? "/" : p[..i];
    }
}

public class SftpFs : IRemoteFs
{
    readonly SessionInfo _s; SftpClient _c; JumpTunnel _jump;
    public SftpFs(SessionInfo s) { _s = s; }
    public string Describe => "SFTP";

    public void Connect()
    {
        _jump?.Dispose();
        _jump = JumpTunnel.Open(_s);
        _c = new SftpClient(SshAuth.Build(_s, _jump?.Host, _jump?.Port ?? 0));
        SshAuth.AttachHostKeyCheck(_c, _s);
        if (_s.KeepAliveSec > 0) _c.KeepAliveInterval = TimeSpan.FromSeconds(_s.KeepAliveSec);
        _c.OperationTimeout = TimeSpan.FromMinutes(2);
        _c.Connect();
        Home = _c.WorkingDirectory;
    }

    public bool IsConnected => _c?.IsConnected == true;
    public string Home { get; private set; } = "/";

    public List<FsItem> List(string path) =>
        _c.ListDirectory(path).Where(f => f.Name != "." && f.Name != "..").Select(f => new FsItem
        {
            Name = f.Name, FullPath = f.FullName, IsDir = f.IsDirectory || (f.IsSymbolicLink && IsDirLink(f.FullName)), IsLink = f.IsSymbolicLink,
            Size = f.Length, Modified = f.LastWriteTime, Perms = PermString(f), Owner = $"{f.UserId}:{f.GroupId}"
        }).ToList();

    bool IsDirLink(string p) { try { return _c.GetAttributes(p).IsDirectory; } catch { return false; } }

    static string PermString(Renci.SshNet.Sftp.ISftpFile f)
    {
        char T(bool b, char c) => b ? c : '-';
        return (f.IsDirectory ? "d" : f.IsSymbolicLink ? "l" : "-") +
            T(f.OwnerCanRead, 'r') + T(f.OwnerCanWrite, 'w') + T(f.OwnerCanExecute, 'x') +
            T(f.GroupCanRead, 'r') + T(f.GroupCanWrite, 'w') + T(f.GroupCanExecute, 'x') +
            T(f.OthersCanRead, 'r') + T(f.OthersCanWrite, 'w') + T(f.OthersCanExecute, 'x');
    }

    public void Download(string remote, Stream local, Action<long> progress) => _c.DownloadFile(remote, local, n => progress((long)n));
    public void Upload(Stream local, string remote, Action<long> progress) => _c.UploadFile(local, remote, true, n => progress((long)n));
    public void Mkdir(string path) => _c.CreateDirectory(path);
    public void Delete(FsItem item)
    {
        if (item.IsDir && !item.IsLink)
        {
            foreach (var ch in List(item.FullPath)) Delete(ch);
            _c.DeleteDirectory(item.FullPath);
        }
        else _c.DeleteFile(item.FullPath);
    }
    public void Rename(string from, string to) => _c.RenameFile(from, to);
    public void Chmod(string path, int mode) => _c.ChangePermissions(path, (short)mode);
    public void Dispose() { try { _c?.Disconnect(); _c?.Dispose(); } catch { } _jump?.Dispose(); _jump = null; }
}

public class FtpFs : IRemoteFs
{
    readonly SessionInfo _s; FtpClient _c;
    public FtpFs(SessionInfo s) { _s = s; }
    public string Describe => _s.FtpEncryption == "none" ? "FTP" : "FTPS";

    public void Connect()
    {
        var user = string.IsNullOrEmpty(_s.Username) ? "anonymous" : _s.Username;
        var pass = _s.EffectivePassword() ?? (user == "anonymous" ? "anonymous@" : "");
        _c = new FtpClient(_s.Host, user, pass, _s.Port);
        _c.Config.EncryptionMode = _s.FtpEncryption switch { "explicit" => FtpEncryptionMode.Explicit, "implicit" => FtpEncryptionMode.Implicit, _ => FtpEncryptionMode.None };
        _c.Config.DataConnectionType = _s.FtpPassive ? FtpDataConnectionType.AutoPassive : FtpDataConnectionType.AutoActive;
        _c.Config.ConnectTimeout = 15000;
        _c.ValidateCertificate += (_, e) => e.Accept = CheckCertificate(e.Certificate, e.PolicyErrors);
        try { _c.Encoding = System.Text.Encoding.GetEncoding(_s.Encoding); } catch { }
        _c.Connect();
        Home = _c.GetWorkingDirectory();
    }

    public bool IsConnected => _c?.IsConnected == true;
    public string Home { get; private set; } = "/";

    /// <summary>
    /// FTPS certificate: one trusted by Windows is accepted; otherwise (self-signed, wrong name…) it is pinned on first
    /// use like an SSH host key, and a different one later is reported as a possible interception.
    /// </summary>
    bool CheckCertificate(System.Security.Cryptography.X509Certificates.X509Certificate cert, System.Net.Security.SslPolicyErrors errors)
    {
        if (cert == null) return false;
        if (errors == System.Net.Security.SslPolicyErrors.None) return true;
        using var c2 = new System.Security.Cryptography.X509Certificates.X509Certificate2(cert);
        var fp = "SHA256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(c2.RawData));
        var id = $"ftps:{_s.Host}:{_s.Port}";
        var known = Store.Settings.KnownHosts.TryGetValue(id, out var k) ? k : null;
        if (known == fp) return true;
        var why = errors.HasFlag(System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) ? L.T("имя в сертификате не совпадает с адресом сервера")
                : errors.HasFlag(System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors) ? L.T("сертификат не подписан доверенным центром (самоподписанный?)")
                : L.T("сертификат не прошёл проверку");
        string msg = known == null
            ? L.F("FTPS {0}:{1}: {2}.\n\nКому выдан: {3}\nКем: {4}\nДействует до: {5:dd.MM.yyyy}\nОтпечаток: {6}\n\nДоверять этому сертификату?", _s.Host, _s.Port, why, c2.Subject, c2.Issuer, c2.NotAfter, fp)
            : L.F("ВНИМАНИЕ! Сертификат FTPS-сервера {0}:{1} изменился!\n\nБыл:   {2}\nСтал:  {3}\nКому выдан: {4}\n\nВозможен перехват соединения и пароля. Всё равно подключиться и заменить сертификат?", _s.Host, _s.Port, known, fp, c2.Subject);
        var r = UI.Dialogs.InvokeAsk(msg, known == null ? MessageBoxIcon.Question : MessageBoxIcon.Warning);
        if (r == DialogResult.Yes) { UI.Dialogs.InvokeUI(() => { Store.Settings.KnownHosts[id] = fp; Store.SaveSettings(); }); return true; }
        return r == DialogResult.No;
    }

    public List<FsItem> List(string path) =>
        _c.GetListing(path).Where(f => f.Name != "." && f.Name != "..").Select(f => new FsItem
        {
            Name = f.Name, FullPath = f.FullName, IsDir = f.Type == FtpObjectType.Directory, IsLink = f.Type == FtpObjectType.Link,
            Size = f.Size, Modified = f.Modified, Perms = f.RawPermissions ?? "", Owner = f.RawOwner ?? ""
        }).ToList();

    public void Download(string remote, Stream local, Action<long> progress) => _c.DownloadStream(local, remote, 0, p => progress(p.TransferredBytes));
    public void Upload(Stream local, string remote, Action<long> progress) => _c.UploadStream(local, remote, FtpRemoteExists.Overwrite, false, p => progress(p.TransferredBytes));
    public void Mkdir(string path) => _c.CreateDirectory(path);
    public void Delete(FsItem item) { if (item.IsDir) _c.DeleteDirectory(item.FullPath); else _c.DeleteFile(item.FullPath); }
    public void Rename(string from, string to) => _c.Rename(from, to);
    public void Chmod(string path, int mode) => _c.Chmod(path, mode);
    public void Dispose() { try { _c?.Disconnect(); _c?.Dispose(); } catch { } }
}
