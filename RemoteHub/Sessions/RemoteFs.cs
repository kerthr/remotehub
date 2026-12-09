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
    readonly SessionInfo _s; SftpClient _c;
    public SftpFs(SessionInfo s) { _s = s; }
    public string Describe => "SFTP";

    public void Connect()
    {
        _c = new SftpClient(SshAuth.Build(_s));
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
    public void Dispose() { try { _c?.Disconnect(); _c?.Dispose(); } catch { } }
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
        _c.ValidateCertificate += (_, e) => e.Accept = true;
        try { _c.Encoding = System.Text.Encoding.GetEncoding(_s.Encoding); } catch { }
        _c.Connect();
        Home = _c.GetWorkingDirectory();
    }

    public bool IsConnected => _c?.IsConnected == true;
    public string Home { get; private set; } = "/";

    public List<FsItem> List(string path) =>
        _c.GetListing(path).Select(f => new FsItem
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
