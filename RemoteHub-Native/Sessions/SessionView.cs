using RemoteHub.Core;

namespace RemoteHub.Sessions;

public enum ConnState { Idle, Connecting, Connected, Disconnected }

/// <summary>Information shown in the bottom status strip.</summary>
public class StatusInfo
{
    public string Host = "", Ip = "", Os = "", Cpu = "", Load = "", Mem = "", Disk = "", Uptime = "", Extra = "";
    public string Protocol = "", Size = "", Encoding = "";
}

public abstract class SessionView : UserControl
{
    public SessionInfo Info { get; }
    public ConnState State { get; private set; } = ConnState.Idle;
    public StatusInfo Status { get; } = new();
    string _title;

    public event EventHandler StateChanged, TitleChanged, StatusChanged, ActivatedByUser;
    /// <summary>Raised by terminals for app-level shortcuts typed inside the session.</summary>
    public event Action<SessionView, string> Shortcut;

    protected SessionView(SessionInfo info)
    {
        Info = info;
        _title = info.Name;
        Dock = DockStyle.Fill;
        Status.Protocol = info.Protocol.ToString().ToUpperInvariant();
        Status.Host = info.Protocol == Protocol.Local ? Environment.MachineName : info.Host;
    }

    public string Title
    {
        get => _title;
        set { if (_title == value) return; _title = value; UI(() => TitleChanged?.Invoke(this, EventArgs.Empty)); }
    }

    protected void SetState(ConnState s)
    {
        if (State == s) return;
        Diag.Info("session", $"{Who}: {State} -> {s}");
        State = s;
        UI(() => StateChanged?.Invoke(this, EventArgs.Empty));
    }

    /// <summary>Session label for logs: protocol and a short id (as in sessions.txt of a report), never the host or name.</summary>
    protected string Who => $"{Info.Protocol} session {Info.Id[..Math.Min(6, Info.Id.Length)]}";

    protected void NotifyStatus() => UI(() => StatusChanged?.Invoke(this, EventArgs.Empty));
    protected void NotifyActivated() => UI(() => ActivatedByUser?.Invoke(this, EventArgs.Empty));
    protected void RaiseShortcut(string key) => UI(() => Shortcut?.Invoke(this, key));

    protected void UI(Action a)
    {
        if (IsDisposed) return;
        try
        {
            if (InvokeRequired) BeginInvoke(a);
            else a();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    public abstract void Connect();
    public abstract void Disconnect();
    public virtual void Reconnect() { Disconnect(); Connect(); }
    public virtual void FocusSession() => Focus();

    // Optional capabilities
    public virtual bool IsTerminal => false;
    public virtual void SendText(string text) { }
    public virtual void Copy() { }
    public virtual void Paste() { }
    public virtual void SelectAll() { }
    public virtual void Find() { }
    public virtual void ClearScreen() { }
    public virtual void ChangeFontSize(int delta) { }
    public virtual bool CanOpenSftp => Info.Protocol == Protocol.SSH;
    public virtual bool IsLogging => false;
    public virtual void ToggleLog(string file) { }

    /// <summary>Called when the view becomes visible after being hidden or moved.</summary>
    public virtual void OnShown() { }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { try { Disconnect(); } catch { } }
        base.Dispose(disposing);
    }
}
