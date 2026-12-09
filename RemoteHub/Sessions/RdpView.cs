using System.Runtime.InteropServices;
using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

/// <summary>Event sink for the Microsoft RDP client control (IMsTscAxEvents).</summary>
[ComImport, Guid("336D5562-EFA8-482E-8CB3-C5C0FC7A7DB6"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IMsTscAxEvents
{
    [DispId(1)] void OnConnecting();
    [DispId(2)] void OnConnected();
    [DispId(3)] void OnLoginComplete();
    [DispId(4)] void OnDisconnected(int discReason);
    [DispId(5)] void OnEnterFullScreenMode();
    [DispId(6)] void OnLeaveFullScreenMode();
    [DispId(10)] void OnFatalError(int errorCode);
    [DispId(11)] void OnWarning(int warningCode);
    [DispId(12)] void OnRemoteDesktopSizeChange(int width, int height);
    [DispId(15)] void OnRequestContainerMinimize();
    [DispId(16)] void OnConfirmClose(out bool pfAllowClose);
    [DispId(25)] void OnLogonError(int lError);
}

[ClassInterface(ClassInterfaceType.None)]
public class RdpEventSink : IMsTscAxEvents
{
    readonly RdpView _v;
    public RdpEventSink(RdpView v) { _v = v; }
    public void OnConnecting() { }
    public void OnConnected() => _v.RaiseConnected();
    public void OnLoginComplete() => _v.RaiseLoginComplete();
    public void OnDisconnected(int discReason) => _v.RaiseDisconnected(discReason);
    public void OnEnterFullScreenMode() { }
    public void OnLeaveFullScreenMode() => _v.RaiseLeftFullScreen();
    public void OnFatalError(int errorCode) => _v.RaiseFatal(errorCode);
    public void OnWarning(int warningCode) { }
    public void OnRemoteDesktopSizeChange(int width, int height) { }
    public void OnRequestContainerMinimize() { }
    public void OnConfirmClose(out bool pfAllowClose) { pfAllowClose = true; }
    public void OnLogonError(int lError) { }
}

/// <summary>Hosts mstscax.dll (MsRdpClient9NotSafeForScripting) without generated interop.</summary>
public class RdpAxHost : AxHost
{
    public const string Clsid9 = "8b918b82-7985-4c24-89df-c33ad2bbfbcd";
    public const string Clsid7 = "54d38bf7-b1ef-4479-9674-1bd6ea465258";
    public const string ClsidBase = "7584c670-2274-4efb-b00b-d6aaba6d3850";

    ConnectionPointCookie _cookie;
    public RdpEventSink Sink;

    public RdpAxHost(string clsid) : base(clsid) { }

    protected override void CreateSink()
    {
        try { if (Sink != null) _cookie = new ConnectionPointCookie(GetOcx(), Sink, typeof(IMsTscAxEvents)); }
        catch { _cookie = null; }
    }

    protected override void DetachSink()
    {
        try { _cookie?.Disconnect(); } catch { }
        _cookie = null;
    }

    public dynamic Ocx => GetOcx();
    public bool HasEvents => _cookie != null;
}

public class RdpView : SessionView
{
    RdpAxHost _ax;
    readonly Panel _overlay;
    readonly Label _msg;
    readonly Button _btn;
    readonly System.Windows.Forms.Timer _resizeTimer, _pollTimer;
    bool _loggedIn;
    Size _lastSize;

    public RdpView(SessionInfo info) : base(info)
    {
        BackColor = Color.FromArgb(30, 30, 30);
        _overlay = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 30, 30) };
        _msg = new Label { AutoSize = false, ForeColor = Color.Gainsboro, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 11f), Dock = DockStyle.Top, Height = 120 };
        _btn = new Button { Text = "Подключить", Size = new Size(140, 32), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(43, 87, 154) };
        _btn.FlatAppearance.BorderSize = 0;
        _btn.Click += (_, _) => Connect();
        _overlay.Controls.Add(_btn); _overlay.Controls.Add(_msg);
        _overlay.Resize += (_, _) => { _msg.Top = Math.Max(0, _overlay.Height / 2 - 100); _btn.Location = new Point((_overlay.Width - _btn.Width) / 2, _msg.Bottom + 8); };
        Controls.Add(_overlay);

        _resizeTimer = new System.Windows.Forms.Timer { Interval = 600 };
        _resizeTimer.Tick += (_, _) => { _resizeTimer.Stop(); ApplyDynamicResize(); };
        _pollTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _pollTimer.Tick += (_, _) => Poll();

        Status.Host = info.Host;
        ShowOverlay("Не подключено");
    }

    void ShowOverlay(string text, bool button = true)
    {
        _msg.Text = text;
        _btn.Visible = button;
        _btn.Text = State == ConnState.Idle ? "Подключить" : "Переподключить";
        _overlay.Visible = true;
        _overlay.BringToFront();
    }

    public override void Connect()
    {
        if (State is ConnState.Connecting or ConnState.Connected) return;
        var s = Info;
        if (string.IsNullOrEmpty(s.Host)) { ShowOverlay("Не указан хост"); return; }

        DestroyAx();
        string err = null;
        foreach (var clsid in new[] { RdpAxHost.Clsid9, RdpAxHost.Clsid7, RdpAxHost.ClsidBase })
        {
            try
            {
                _ax = new RdpAxHost(clsid) { Dock = DockStyle.Fill, Visible = true };
                _ax.Sink = new RdpEventSink(this);
                ((System.ComponentModel.ISupportInitialize)_ax).BeginInit();
                Controls.Add(_ax);
                ((System.ComponentModel.ISupportInitialize)_ax).EndInit();
                _ax.CreateControl();
                _ = _ax.Ocx;
                err = null;
                break;
            }
            catch (Exception ex) { err = ex.Message; DestroyAx(); }
        }
        if (_ax == null) { ShowOverlay("Не удалось создать RDP-клиент (mstscax.dll): " + err); return; }

        try
        {
            dynamic rdp = _ax.Ocx;
            rdp.Server = s.Host;
            if (!string.IsNullOrEmpty(s.Username)) rdp.UserName = s.Username;
            if (!string.IsNullOrEmpty(s.Domain)) rdp.Domain = s.Domain;

            int w = Math.Max(640, ClientSize.Width), h = Math.Max(480, ClientSize.Height);
            if (s.RdpResolution != "fit" && s.RdpResolution != "fullscreen")
            {
                var p = s.RdpResolution.Split('x');
                if (p.Length == 2 && int.TryParse(p[0], out var pw) && int.TryParse(p[1], out var ph)) { w = pw; h = ph; }
            }
            else if (s.RdpResolution == "fullscreen")
            {
                var sc = Screen.FromControl(this).Bounds; w = sc.Width; h = sc.Height;
            }
            rdp.DesktopWidth = w & ~1; rdp.DesktopHeight = h;
            rdp.ColorDepth = s.RdpColorDepth;
            _lastSize = new Size(w, h);

            dynamic adv = rdp.AdvancedSettings2;
            adv.RDPPort = s.Port;
            adv.SmartSizing = s.RdpResolution != "fit";
            adv.RedirectDrives = s.RdpDrives;
            adv.RedirectPrinters = s.RdpPrinters;
            adv.EnableAutoReconnect = true;
            adv.MaxReconnectAttempts = 20;
            var pwd = s.EffectivePassword();
            if (!string.IsNullOrEmpty(pwd)) adv.ClearTextPassword = pwd;
            Try(() => rdp.AdvancedSettings7.EnableCredSspSupport = s.RdpNla);
            Try(() => rdp.AdvancedSettings7.ConnectToAdministerServer = s.RdpAdmin);
            Try(() => rdp.AdvancedSettings6.RedirectClipboard = s.RdpClipboard);
            Try(() => rdp.AdvancedSettings7.AuthenticationLevel = 2);
            Try(() => rdp.AdvancedSettings9.BandwidthDetection = true);
            Try(() => rdp.AdvancedSettings9.NetworkConnectionType = 6);
            Try(() => rdp.AdvancedSettings7.ContainerHandledFullScreen = 0);
            Try(() => rdp.SecuredSettings2.AudioRedirectionMode = s.RdpSound);
            Try(() => rdp.SecuredSettings2.KeyboardHookMode = s.RdpKeyboardHook);
            Try(() => rdp.ConnectingText = "Подключение к " + s.Host + "…");
            if (s.RdpResolution == "fullscreen") Try(() => rdp.FullScreen = true);

            Status.Ip = TerminalView.ResolveIp(s.Host);
            Status.Size = $"{w}x{h}";
            SetState(ConnState.Connecting);
            _loggedIn = false;
            _overlay.Visible = false;
            rdp.Connect();
            _pollTimer.Start();
            NotifyStatus();
        }
        catch (Exception ex)
        {
            SetState(ConnState.Disconnected);
            ShowOverlay("Ошибка RDP: " + ex.Message);
        }
    }

    static void Try(Action a) { try { a(); } catch { } }

    void Poll()
    {
        if (_ax == null) { _pollTimer.Stop(); return; }
        try
        {
            int c = (int)_ax.Ocx.Connected; // 0 = disconnected, 1 = connected, 2 = connecting
            if (c == 1 && State != ConnState.Connected) RaiseConnected();
            if (!_ax.HasEvents && c == 0 && State == ConnState.Connected) RaiseDisconnected(0);
        }
        catch { }
    }

    internal void RaiseConnected() => UI(() =>
    {
        SetState(ConnState.Connected);
        Info.LastConnected = DateTime.Now;
        Status.Extra = "";
        NotifyStatus();
    });

    internal void RaiseLoginComplete() => UI(() =>
    {
        _loggedIn = true;
        if (Info.RdpResolution == "fit") _resizeTimer.Start();
    });

    internal void RaiseLeftFullScreen() => UI(() => { });

    internal void RaiseFatal(int code) => UI(() => { SetState(ConnState.Disconnected); ShowOverlay($"Критическая ошибка RDP-клиента: {code}"); });

    internal void RaiseDisconnected(int reason) => UI(() =>
    {
        _pollTimer.Stop();
        string text = $"Отключено (код {reason})";
        try
        {
            string d = _ax?.Ocx.GetErrorDescription((uint)reason, (uint)_ax.Ocx.ExtendedDisconnectReason);
            if (!string.IsNullOrWhiteSpace(d)) text = d;
        }
        catch { }
        SetState(ConnState.Disconnected);
        ShowOverlay(text);
    });

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Info.RdpResolution == "fit" && State == ConnState.Connected && _loggedIn) { _resizeTimer.Stop(); _resizeTimer.Start(); }
    }

    void ApplyDynamicResize()
    {
        if (_ax == null || State != ConnState.Connected || ClientSize.Width < 200 || ClientSize.Height < 200) return;
        var sz = new Size(ClientSize.Width & ~1, ClientSize.Height);
        if (sz == _lastSize) return;
        try
        {
            _ax.Ocx.UpdateSessionDisplaySettings((uint)sz.Width, (uint)sz.Height, (uint)sz.Width, (uint)sz.Height, 0u, 100u, 100u);
            _lastSize = sz;
            Status.Size = $"{sz.Width}x{sz.Height}";
            NotifyStatus();
        }
        catch
        {
            // Older clients: fall back to smart sizing
            try { _ax.Ocx.AdvancedSettings2.SmartSizing = true; } catch { }
        }
    }

    public override void OnShown() { if (Info.RdpResolution == "fit") _resizeTimer.Start(); }

    public void ToggleFullScreen()
    {
        try { if (State == ConnState.Connected) _ax.Ocx.FullScreen = !(bool)_ax.Ocx.FullScreen; } catch { }
    }

    public override void Disconnect()
    {
        _pollTimer.Stop();
        try { if (_ax != null && (int)_ax.Ocx.Connected != 0) _ax.Ocx.Disconnect(); } catch { }
        if (State != ConnState.Idle) { SetState(ConnState.Disconnected); ShowOverlay("Отключено"); }
    }

    void DestroyAx()
    {
        if (_ax == null) return;
        try { Controls.Remove(_ax); _ax.Dispose(); } catch { }
        _ax = null;
    }

    public override void FocusSession() { try { _ax?.Focus(); } catch { } }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pollTimer.Stop(); _resizeTimer.Stop();
            try { if (_ax != null && (int)_ax.Ocx.Connected != 0) _ax.Ocx.Disconnect(); } catch { }
            DestroyAx();
        }
        base.Dispose(disposing);
    }
}
