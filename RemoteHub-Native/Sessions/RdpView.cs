using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub.Sessions;

/// <summary>Event sink for the Microsoft RDP client control (IMsTscAxEvents). DISPIDs taken from mstscax.dll typelib.</summary>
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
    [DispId(14)] void OnRequestContainerMinimize();
    [DispId(15)] void OnConfirmClose([MarshalAs(UnmanagedType.VariantBool)] out bool pfAllowClose);
    [DispId(16)] void OnReceivedTSPublicKey([MarshalAs(UnmanagedType.BStr)] string publicKey, [MarshalAs(UnmanagedType.VariantBool)] out bool continueLogon);
    [DispId(22)] void OnLogonError(int lError);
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
    public void OnLeaveFullScreenMode() { }
    public void OnFatalError(int errorCode) => _v.RaiseFatal(errorCode);
    public void OnWarning(int warningCode) { }
    public void OnRemoteDesktopSizeChange(int width, int height) { }
    public void OnRequestContainerMinimize() { }
    public void OnConfirmClose(out bool pfAllowClose) { pfAllowClose = true; }
    public void OnReceivedTSPublicKey(string publicKey, out bool continueLogon) { continueLogon = _v.CheckTsKey(publicKey); }
    public void OnLogonError(int lError) => _v.RaiseLogonError(lError);
}

/// <summary>
/// IMsRdpClientNonScriptable5 (vtable layout verified against mstscax.dll typelib).
/// Only the setters we use are typed; the rest are placeholders keeping slot order.
/// </summary>
[ComImport, Guid("4f6996d5-d7b1-412c-b0ff-063718566907"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMsRdpClientNonScriptable5
{
    void set_ClearTextPassword([MarshalAs(UnmanagedType.BStr)] string v); // vtable 3
    void _slot4(); // vtable 4
    void _slot5(); // vtable 5
    void _slot6(); // vtable 6
    void _slot7(); // vtable 7
    void _slot8(); // vtable 8
    void _slot9(); // vtable 9
    void _slot10(); // vtable 10
    void _slot11(); // vtable 11
    void _slot12(); // vtable 12
    void _slot13(); // vtable 13
    void _slot14(); // vtable 14
    void _slot15(); // vtable 15
    void _slot16(); // vtable 16
    void _slot17(); // vtable 17
    void _slot18(); // vtable 18
    void set_PromptForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 19
    void _slot20(); // vtable 20
    void set_NegotiateSecurityLayer([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 21
    void _slot22(); // vtable 22
    void set_EnableCredSspSupport([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 23
    void _slot24(); // vtable 24
    void _slot25(); // vtable 25
    void _slot26(); // vtable 26
    void _slot27(); // vtable 27
    void _slot28(); // vtable 28
    void _slot29(); // vtable 29
    void _slot30(); // vtable 30
    void set_WarnAboutSendingCredentials([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 31
    void _slot32(); // vtable 32
    void _slot33(); // vtable 33
    void _slot34(); // vtable 34
    void _slot35(); // vtable 35
    void _slot36(); // vtable 36
    void _slot37(); // vtable 37
    void _slot38(); // vtable 38
    void _slot39(); // vtable 39
    void _slot40(); // vtable 40
    void _slot41(); // vtable 41
    void _slot42(); // vtable 42
    void _slot43(); // vtable 43
    void _slot44(); // vtable 44
    void set_AllowCredentialSaving([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 45
    void _slot46(); // vtable 46
    void set_PromptForCredsOnClient([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 47
    void _slot48(); // vtable 48
    void _slot49(); // vtable 49
    void _slot50(); // vtable 50
    void _slot51(); // vtable 51
    void _slot52(); // vtable 52
    void _slot53(); // vtable 53
    void _slot54(); // vtable 54
    void _slot55(); // vtable 55
    void _slot56(); // vtable 56
    void _slot57(); // vtable 57
    void _slot58(); // vtable 58
    void _slot59(); // vtable 59
    void _slot60(); // vtable 60
    void _slot61(); // vtable 61
    void _slot62(); // vtable 62
    void set_AllowPromptingForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool v); // vtable 63
    void _slot64(); // vtable 64
}

/// <summary>IMsRdpExtendedSettings — named properties such as DesktopScaleFactor / DeviceScaleFactor.</summary>
[ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMsRdpExtendedSettings
{
    void put_Property([MarshalAs(UnmanagedType.BStr)] string name, [In] ref object value);
    void get_Property([MarshalAs(UnmanagedType.BStr)] string name, out object value);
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

/// <summary>
/// RDP server authentication, like the SSH host key: a certificate Windows trusts (domain / CA) is accepted; a
/// self-signed one is shown on first use and remembered in KnownHosts ("rdp:host:port" = fingerprint | expiry);
/// a different one later is a warning with "Cancel" as the default.
/// </summary>
public static class RdpTrust
{
    public static string Fingerprint(X509Certificate2 c) => "SHA256:" + Convert.ToHexString(SHA256.HashData(c.RawData));

    /// <summary>False = the user refused. <paramref name="key"/> is the public key the control must see at logon.</summary>
    public static bool Verify(SessionInfo s, RdpProbe.CertResult r, ref string acceptedOnce, out byte[] key, out bool verified)
    {
        key = null; verified = false;
        if (r == null) return true;   // not reachable now: the RDP client reports the connection error itself
        int port = s.Port > 0 ? s.Port : 3389;
        var id = $"rdp:{s.Host}:{port}";
        var known = Store.Settings.KnownHosts.TryGetValue(id, out var k) ? k : null;
        var knownFp = known?.Split('|')[0];
        DateTime.TryParse(known?.Split('|').ElementAtOrDefault(1), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var knownExpiry);

        string fp, msg; var icon = MessageBoxIcon.Question;
        if (r.NoTls)
        {
            fp = "NO-TLS";
            if (knownFp == fp || acceptedOnce == fp) return true;
            msg = L.F("RDP {0}:{1}: сервер не поддерживает TLS (старый режим «RDP Security»).\n\n", s.Host, port) +
                  L.T("Проверить, что это действительно нужный сервер, невозможно, а соединение защищено слабо.\n\nВсё равно подключаться к этому серверу?");
        }
        else
        {
            key = r.Cert.GetPublicKey();
            // a certificate Windows trusts (issued by the domain or a CA, name matches)
            if (r.Errors == SslPolicyErrors.None) { verified = true; return true; }
            fp = Fingerprint(r.Cert);
            if (knownFp == fp || acceptedOnce == fp) { verified = true; return true; }
            var why = r.Errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) && !r.Errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)
                ? L.T("имя в сертификате не совпадает с адресом")
                : L.T("сертификат выдан сервером самому себе (обычно для серверов вне домена)");
            var about = L.F("Кому выдан: {0}\nДействует до: {1:dd.MM.yyyy}\nОтпечаток: {2}", r.Cert.GetNameInfo(X509NameType.SimpleName, false), r.Cert.NotAfter, fp);
            if (knownFp == null)
                msg = L.F("Подключение к RDP {0}:{1} впервые: {2}.\n\n{3}\n\nДоверять этому серверу и запомнить сертификат?", s.Host, port, why, about);
            else
            {
                // Windows renews its self-signed RDP certificate itself (about every 6 months)
                bool renewed = knownExpiry != default && knownExpiry < DateTime.Now.AddDays(1);
                if (!renewed) icon = MessageBoxIcon.Warning;
                msg = renewed
                    ? L.F("Сертификат RDP-сервера {0}:{1} сменился. Срок старого истёк {2:dd.MM.yyyy} — скорее всего, Windows выпустил новый.\n\n{3}\n\nПринять новый сертификат?", s.Host, port, knownExpiry, about)
                    : L.F("ВНИМАНИЕ! Сертификат RDP-сервера {0}:{1} изменился, хотя старый ещё действует", s.Host, port) +
                      (knownExpiry != default ? L.F(" (до {0:dd.MM.yyyy})", knownExpiry) : "") + L.F(".\n\nБыл:   {0}\nСтал:  {1}\n{2}\n\n", knownFp, fp, about) +
                      L.T("Возможен перехват соединения и пароля. Если сервер переустанавливали или меняли сертификат — это нормально.\nВсё равно подключиться и заменить сертификат?");
            }
        }

        var ans = Dialogs.InvokeAsk(msg, icon);
        if (ans == DialogResult.Cancel) return false;
        if (ans == DialogResult.Yes)
        {
            Store.Settings.KnownHosts[id] = r.NoTls ? fp : $"{fp}|{r.Cert.NotAfter.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}";
            Store.SaveSettings();
        }
        else acceptedOnce = fp;
        verified = !r.NoTls;
        return true;
    }

    /// <summary>
    /// The key the RDP control hands over (a BSTR carrying binary DER, or hex text). Null when it is neither, or too
    /// short to mean anything — then nothing is decided from it.
    /// </summary>
    public static byte[] DecodeTsKey(string s)
    {
        var t = s.Trim();
        if (t.Length >= 128 && t.Length % 2 == 0 && t.All(Uri.IsHexDigit))
        {
            try { var h = Convert.FromHexString(t); if (h[0] == 0x30) return h; } catch { }
        }
        var b = Encoding.Unicode.GetBytes(s);
        return b.Length >= 64 && b[0] == 0x30 ? b : null;
    }

    /// <summary>
    /// Same key: one contains the other (the control may pass only the RSA key or the whole key info, and an odd
    /// byte count loses the last byte in the BSTR).
    /// </summary>
    public static bool SameKey(byte[] got, byte[] expected)
    {
        static bool Contains(byte[] big, byte[] small) => small.Length > 0 && big.AsSpan().IndexOf(small) >= 0;
        if (Contains(expected, got) || Contains(got, expected)) return true;
        if (got.Length > 1 && Contains(expected, got[..^1])) return true;
        return false;
    }
}

public class RdpView : SessionView
{
    RdpAxHost _ax;
    readonly Panel _overlay;
    readonly Label _msg;
    readonly Button _btn;
    readonly System.Windows.Forms.Timer _resizeTimer, _pollTimer;
    bool _loggedIn;
    int _logonError;
    WinMonitor _mon;
    string _authError;
    Size _lastSize;

    public RdpView(SessionInfo info) : base(info)
    {
        BackColor = Color.FromArgb(30, 30, 30);
        _overlay = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(30, 30, 30) };
        _msg = new Label { AutoSize = false, ForeColor = Color.Gainsboro, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 11f), Dock = DockStyle.Top, Height = 120 };
        _btn = new Button { Text = L.T("Подключить"), Size = new Size(140, 32), FlatStyle = FlatStyle.Flat, ForeColor = Color.White, BackColor = Color.FromArgb(43, 87, 154) };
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
        ShowOverlay(L.T("Не подключено"));
    }

    void ShowOverlay(string text, bool button = true)
    {
        _msg.Text = text;
        _btn.Visible = button;
        _btn.Text = State == ConnState.Idle ? L.T("Подключить") : L.T("Переподключить");
        _overlay.Visible = true;
        _overlay.BringToFront();
    }

    bool _checking;
    /// <summary>Public key of the certificate checked before connecting; the control's key must be the same.</summary>
    byte[] _expectedKey;
    /// <summary>Certificate the user accepted "only now" in this tab (a re-login after a wrong password doesn't ask again).</summary>
    string _acceptedOnce;
    bool _verified;
    JumpTunnel _tunnel;

    public override async void Connect()
    {
        if (State is ConnState.Connecting or ConnState.Connected || _checking) return;
        var s = Info;
        if (string.IsNullOrEmpty(s.Host)) { ShowOverlay(L.T("Не указан хост")); return; }

        // Who is the server? Checked before any password leaves this PC (like the SSH host key).
        _checking = true;
        RdpProbe.CertResult cert;
        try
        {
            _tunnel?.Dispose(); _tunnel = null;
            if (!string.IsNullOrEmpty(s.JumpSessionId))
            {
                if (!Vault.PrepareJumps(s)) { ShowOverlay(L.T("Подключение отменено")); return; }
                ShowOverlay(L.T("Подключение через промежуточный сервер…"), false);
                try { _tunnel = await Task.Run(() => JumpTunnel.Open(s)); }
                catch (Exception ex) { ShowOverlay(ex.Message); return; }
            }
            ShowOverlay(L.F("Проверка сертификата {0}…", s.Host), false);
            int port = s.Port > 0 ? s.Port : 3389;
            string ph = _tunnel?.Host ?? s.Host; int pp = _tunnel?.Port ?? port;
            cert = await Task.Run(() => RdpProbe.Certificate(ph, pp));
        }
        finally { _checking = false; }
        if (IsDisposed) return;
        if (!RdpTrust.Verify(s, cert, ref _acceptedOnce, out _expectedKey, out _verified))
        {
            SetState(State == ConnState.Idle ? ConnState.Idle : ConnState.Disconnected);
            ShowOverlay(L.T("Подключение отменено: сертификат сервера не принят"));
            return;
        }

        if (_authError == null && !Vault.Prepare(s)) { ShowOverlay(L.T("Подключение отменено")); return; }
        // Ask in our own window (like Xshell) instead of the Windows security prompt
        if (_authError != null || string.IsNullOrEmpty(s.Username) || string.IsNullOrEmpty(s.EffectivePassword()))
        {
            var authErr = _authError; _authError = null;
            if (!AuthDialog.AskAndApply(s, AuthFields.User | AuthFields.Domain | AuthFields.Password, authErr))
            {
                SetState(State == ConnState.Idle ? ConnState.Idle : ConnState.Disconnected);
                ShowOverlay(L.T("Подключение отменено"));
                return;
            }
        }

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
        if (_ax == null) { ShowOverlay(L.T("Не удалось создать RDP-клиент (mstscax.dll): ") + err); return; }

        try
        {
            dynamic rdp = _ax.Ocx;
            rdp.Server = _tunnel?.Host ?? s.Host;
            if (!string.IsNullOrEmpty(s.Username)) rdp.UserName = s.Username;
            if (!string.IsNullOrEmpty(s.Domain)) rdp.Domain = s.Domain;

            var (w, h) = TargetSize();
            rdp.DesktopWidth = w; rdp.DesktopHeight = h;
            rdp.ColorDepth = s.RdpColorDepth;
            _lastSize = new Size(w, h);

            // display scale of the remote session (like mstsc's "scale" / Xshell's Screen Scale)
            var (desk, dev) = ScaleFactors();
            try
            {
                var ext = (IMsRdpExtendedSettings)_ax.GetOcx();
                object v1 = (uint)desk, v2 = (uint)dev;
                ext.put_Property("DesktopScaleFactor", ref v1);
                ext.put_Property("DeviceScaleFactor", ref v2);
            }
            catch { }

            dynamic adv = rdp.AdvancedSettings2;
            adv.RDPPort = _tunnel?.Port ?? s.Port;
            // fixed-size / full-screen desktops stretch only when asked; "fit" changes resolution instead
            adv.SmartSizing = s.RdpResize == "scale";
            adv.RedirectDrives = s.RdpDrives;
            adv.RedirectPrinters = s.RdpPrinters;
            adv.EnableAutoReconnect = true;
            adv.MaxReconnectAttempts = 20;
            var pwd = s.EffectivePassword();
            try
            {
                // Feed credentials directly and forbid the control's own credential UI
                var ns = (IMsRdpClientNonScriptable5)_ax.GetOcx();
                if (!string.IsNullOrEmpty(pwd)) ns.set_ClearTextPassword(pwd);
                ns.set_PromptForCredentials(false);
                ns.set_PromptForCredsOnClient(false);
                ns.set_AllowPromptingForCredentials(false);
                ns.set_AllowCredentialSaving(false);
                ns.set_WarnAboutSendingCredentials(false);
                ns.set_NegotiateSecurityLayer(true);
                ns.set_EnableCredSspSupport(s.RdpNla);
            }
            catch
            {
                if (!string.IsNullOrEmpty(pwd)) adv.ClearTextPassword = pwd;
            }
            Try(() => rdp.AdvancedSettings7.EnableCredSspSupport = s.RdpNla);
            Try(() => rdp.AdvancedSettings7.ConnectToAdministerServer = s.RdpAdmin);
            Try(() => rdp.AdvancedSettings6.RedirectClipboard = s.RdpClipboard);
            // 2 = warn when the server can't be authenticated. Once our own check accepted the certificate
            // (and CheckTsKey makes sure the control talks to that same server) the control's prompt is redundant.
            Try(() => rdp.AdvancedSettings7.AuthenticationLevel = _verified ? 0 : 2);
            Try(() => rdp.AdvancedSettings9.BandwidthDetection = true);
            Try(() => rdp.AdvancedSettings9.NetworkConnectionType = 6);
            Try(() => rdp.AdvancedSettings7.ContainerHandledFullScreen = 0);
            Try(() => rdp.SecuredSettings2.AudioRedirectionMode = s.RdpSound);
            Try(() => rdp.SecuredSettings2.KeyboardHookMode = s.RdpKeyboardHook);
            Try(() => rdp.AdvancedSettings8.AudioCaptureRedirectionMode = s.RdpMicrophone);
            Try(() => rdp.ConnectingText = L.T("Подключение к ") + s.Host + "…");
            if (s.RdpResolution == "fullscreen") Try(() => rdp.FullScreen = true);

            Status.Ip = TerminalView.ResolveIp(s.Host);
            Status.Size = $"{w}x{h} · {desk}%";
            SetState(ConnState.Connecting);
            if (_tunnel == null) _mon ??= new WinMonitor(s, Status, NotifyStatus) { Active = Visible };
            _loggedIn = false;
            _overlay.Visible = false;
            rdp.Connect();
            _pollTimer.Start();
            NotifyStatus();
        }
        catch (Exception ex)
        {
            Diag.Error("session", Who, ex);
            SetState(ConnState.Disconnected);
            ShowOverlay(L.T("Ошибка RDP: ") + ex.Message);
        }
    }

    static void Try(Action a) { try { a(); } catch { } }

    /// <summary>
    /// The control reports the server's public key during NLA. It must belong to the certificate checked before
    /// connecting; otherwise someone else may have answered the real connection, so the user is asked (default: stop)
    /// before the password is sent. A key in a format we don't recognise is only logged.
    /// </summary>
    internal bool CheckTsKey(string publicKey)
    {
        var expected = _expectedKey;
        if (expected == null || string.IsNullOrEmpty(publicKey)) return true;
        var got = RdpTrust.DecodeTsKey(publicKey);
        if (got == null) { Log(L.F("{0}: ключ сервера в неизвестном формате ({1} симв.), не сверялся", Who, publicKey.Length)); return true; }
        if (RdpTrust.SameKey(got, expected)) return true;
        Log(L.F("{0}: ключ сервера при входе не совпал с проверенным сертификатом", Who));
        // a farm (RD Connection Broker) can legitimately redirect to another server — the user decides, "no" by default
        if (Dialogs.Confirm(L.T("Проверка сервера RDP"),
                L.F("При входе на {0} ответил сервер с другим ключом, чем у проверенного сертификата.\n\n", Info.Host) +
                L.T("Так бывает, если ферма RDS перенаправила вас на другой сервер. Иначе это может быть перехват соединения и пароля.\n\n") +
                L.T("Продолжить вход?"), L.T("Продолжить"), L.T("Прервать"), defaultNo: true))
        {
            Log(L.F("{0}: вход продолжен по решению пользователя", Who));
            return true;
        }
        _pollTimer.Stop();
        BeginInvoke(() =>
        {
            SetState(ConnState.Disconnected);
            ShowOverlay(L.T("ВНИМАНИЕ! При входе ответил не тот сервер, чей сертификат был проверен.\nВход прерван, пароль не отправлен. Возможен перехват соединения."));
        });
        return false;
    }

    int _resizeRetries;

    static void Log(string text)
    {
        Diag.Info("rdp", text);
        try { File.AppendAllText(Path.Combine(Store.Dir, "rdp.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Diag.Scrub(text)}\n"); } catch { }
    }

    bool FollowsTab => Info.RdpResolution == "fit" && Info.RdpResize is "dynamic" or "reconnect";

    /// <summary>Remote desktop size for the current settings (even width, within the RDP limits).</summary>
    (int w, int h) TargetSize()
    {
        var s = Info;
        int w, h;
        if (s.RdpResolution == "fullscreen")
        {
            var sc = Screen.FromControl(this).Bounds; w = sc.Width; h = sc.Height;
        }
        else if (s.RdpResolution != "fit" && s.RdpResolution?.Split('x') is { Length: 2 } p
                 && int.TryParse(p[0], out var pw) && int.TryParse(p[1], out var ph))
        {
            w = pw; h = ph;
        }
        else
        {
            // the tab area; before layout settles ClientSize can still be tiny — use the parent's
            var sz = ClientSize;
            if ((sz.Width < 200 || sz.Height < 200) && Parent != null) sz = Parent.ClientSize;
            w = sz.Width; h = sz.Height;
        }
        w = Math.Clamp(w, 200, 8192) & ~1;
        h = Math.Clamp(h, 200, 8192);
        return (w, h);
    }

    /// <summary>DesktopScaleFactor (100–500) and the matching DeviceScaleFactor (100 / 140 / 180).</summary>
    (int desk, int dev) ScaleFactors()
    {
        int desk = Info.RdpScale;
        if (desk <= 0)
        {
            // same as this PC: the monitor DPI of the tab
            desk = (int)Math.Round(DeviceDpi * 100.0 / 96 / 25) * 25;
        }
        desk = Math.Clamp(desk, 100, 500);
        int dev = desk < 125 ? 100 : desk < 175 ? 140 : 180;
        return (desk, dev);
    }

    /// <summary>Physical size in millimetres for UpdateSessionDisplaySettings (ignored by servers outside 10–10000).</summary>
    (uint wmm, uint hmm) PhysicalMm(int w, int h)
    {
        double dpi = Math.Max(96, DeviceDpi);
        return ((uint)Math.Round(w * 25.4 / dpi), (uint)Math.Round(h * 25.4 / dpi));
    }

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
        if (FollowsTab) _resizeTimer.Start();
    });

    internal void RaiseLeftFullScreen() => UI(() => { });

    internal void RaiseFatal(int code) => UI(() => { Diag.Error("session", $"{Who}: RDP fatal error {code}"); SetState(ConnState.Disconnected); ShowOverlay(L.F("Критическая ошибка RDP-клиента: {0}", code)); });

    // Disconnect reasons that mean "credentials rejected" (NLA/CredSSP logon failures)
    static readonly HashSet<int> AuthFailures = new() { 2055, 2567, 2823, 3335, 3591, 3847, 4615, 7943, 9479 };

    internal void RaiseLogonError(int code) => UI(() => _logonError = code);

    internal void RaiseDisconnected(int reason) => UI(() =>
    {
        Log(L.F("{0}: отключено, код {1}, последний размер {2}x{3}", Who, reason, _lastSize.Width, _lastSize.Height));
        if (AuthFailures.Contains(reason) || (_logonError != 0 && !_loggedIn && reason != 1))
        {
            string why = reason switch
            {
                2055 => L.T("Неверное имя пользователя или пароль."),
                2567 => L.T("Такой учётной записи не существует."),
                2823 => L.T("Срок действия пароля истёк."),
                3335 => L.T("Учётная запись заблокирована."),
                3591 => L.T("Срок действия учётной записи истёк."),
                3847 => L.T("Пароль необходимо сменить при следующем входе."),
                _ => L.F("Сервер отклонил вход (код {0}).", reason)
            };
            _logonError = 0;
            _pollTimer.Stop();
            Info.RuntimePassword = null;
            _authError = why;
            Diag.Warn("session", $"{Who}: logon rejected, code {reason}: {why}");
            SetState(ConnState.Disconnected);
            ShowOverlay(why);
            BeginInvoke(Connect);
            return;
        }
        _pollTimer.Stop();
        string text = L.F("Отключено (код {0})", reason);
        try
        {
            string d = _ax?.Ocx.GetErrorDescription((uint)reason, (uint)_ax.Ocx.ExtendedDisconnectReason);
            if (!string.IsNullOrWhiteSpace(d)) text = d;
        }
        catch { }
        Diag.Warn("session", $"{Who}: disconnected, code {reason}: {text}");
        SetState(ConnState.Disconnected);
        ShowOverlay(text);
    });

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (FollowsTab && State == ConnState.Connected && _loggedIn)
        {
            _resizeTimer.Stop();
            // smart reconnect waits a little longer, so dragging a splitter doesn't reconnect several times
            _resizeTimer.Interval = Info.RdpResize == "reconnect" ? 1500 : 600;
            _resizeTimer.Start();
        }
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (Info.RdpScale == 0 && FollowsTab && State == ConnState.Connected) { _lastSize = Size.Empty; _resizeTimer.Start(); }
    }

    void ApplyDynamicResize()
    {
        if (_ax == null || State != ConnState.Connected || ClientSize.Width < 200 || ClientSize.Height < 200) return;
        var (w, h) = TargetSize();
        var sz = new Size(w, h);
        if (sz == _lastSize) return;
        var (desk, dev) = ScaleFactors();
        if (Info.RdpResize == "dynamic")
        {
            // Live resize never reconnects: a refusal is usually temporary (previous change still in
            // progress, display channel not ready yet), so retry a few times, then stretch the picture.
            try
            {
                var (wmm, hmm) = PhysicalMm(w, h);
                _ax.Ocx.UpdateSessionDisplaySettings((uint)w, (uint)h, wmm, hmm, 0u, (uint)desk, (uint)dev);
                _resizeRetries = 0;
                try { _ax.Ocx.AdvancedSettings2.SmartSizing = false; } catch { }
            }
            catch (Exception ex)
            {
                Log(L.F("UpdateSessionDisplaySettings {0}x{1} {2}%/{3} попытка {4}: {5}", w, h, desk, dev, _resizeRetries + 1, ex.GetBaseException().Message));
                if (_resizeRetries++ < 5) { _resizeTimer.Interval = 1000; _resizeTimer.Start(); return; }
                _resizeRetries = 0;
                try { _ax.Ocx.AdvancedSettings2.SmartSizing = true; } catch { }
                return;
            }
        }
        else
        {
            // smart reconnect: ControlReconnectStatus 0 = started, 1 = blocked (e.g. no credentials in memory)
            int r = -1;
            try { r = (int)_ax.Ocx.Reconnect((uint)w, (uint)h); }
            catch (Exception ex) { Log($"Reconnect {w}x{h}: {ex.GetBaseException().Message}"); }
            if (r != 0)
            {
                try { _ax.Ocx.AdvancedSettings2.SmartSizing = true; } catch { }
                return;
            }
        }
        _lastSize = sz;
        Status.Size = $"{w}x{h} · {desk}%";
        NotifyStatus();
    }

    public override void OnShown() { if (FollowsTab) _resizeTimer.Start(); }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (_mon != null) _mon.Active = Visible;
    }

    public void ToggleFullScreen()
    {
        try { if (State == ConnState.Connected) _ax.Ocx.FullScreen = !(bool)_ax.Ocx.FullScreen; } catch { }
    }

    public override void Disconnect()
    {
        _pollTimer.Stop();
        try { if (_ax != null && (int)_ax.Ocx.Connected != 0) _ax.Ocx.Disconnect(); } catch { }
        _tunnel?.Dispose(); _tunnel = null;
        if (State != ConnState.Idle) { SetState(ConnState.Disconnected); ShowOverlay(L.T("Отключено")); }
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
            _mon?.Dispose(); _mon = null;
            try { if (_ax != null && (int)_ax.Ocx.Connected != 0) _ax.Ocx.Disconnect(); } catch { }
            DestroyAx();
            _tunnel?.Dispose(); _tunnel = null;
        }
        base.Dispose(disposing);
    }
}
