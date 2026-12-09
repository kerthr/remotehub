using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RemoteHub.Core;

/// <summary>
/// Anonymous usage statistics: at most once a day the program tells fr-services.pro that it is in use.
///
/// Sent (and nothing else): a random install id made here (32 hex, not derived from the machine or the user),
/// the program version, the interface language (ru/en), the Windows version (e.g. 10.0.26200) and msi/portable.
/// The server keeps only a keyed hash of the id and does not store IP addresses — see
/// https://fr-services.pro/remotehub/privacy and site/ in the repository.
///
/// Nothing is sent before the user has seen the notice (<see cref="UI.StatsUI"/>), and nothing at all
/// when Settings.Telemetry is off. Test builds (TESTHOOKS) never send.
/// </summary>
public static class Telemetry
{
    public const string Endpoint = "https://fr-services.pro/remotehub/api/ping";
    public const string PolicyUrl = "https://fr-services.pro/remotehub/privacy";

    static System.Threading.Timer _timer;
    static SynchronizationContext _ui;
    static int _busy;

    /// <summary>The random install id, made on first use. Deleting it from settings.json gives a new one.</summary>
    public static string InstallId
    {
        get
        {
            var s = Store.Settings;
            if (string.IsNullOrEmpty(s.InstallId) || !Regex.IsMatch(s.InstallId, "^[0-9a-f]{32}$"))
            {
                s.InstallId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                try { Store.SaveSettings(); } catch { }
            }
            return s.InstallId;
        }
    }

    /// <summary>Exactly what goes to the server (also shown to the user in the notice's details).</summary>
    public static string Payload(bool indented = false)
    {
        var v = Updater.Current;
        var os = Environment.OSVersion.Version;
        return JsonSerializer.Serialize(new
        {
            id = InstallId,
            v = $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}",
            lang = L.Lang == "en" ? "en" : "ru",
            os = $"{os.Major}.{os.Minor}.{os.Build}",
            kind = Store.Portable ? "portable" : "msi",
        }, new JsonSerializerOptions { WriteIndented = indented });
    }

    /// <summary>Starts the daily check. Call on the UI thread after the notice was handled.</summary>
    public static void Start()
    {
        _ui ??= SynchronizationContext.Current;
        _timer ??= new System.Threading.Timer(_ => _ = SendIfDue(), null, TimeSpan.FromSeconds(15), TimeSpan.FromHours(3));
    }

    static async Task SendIfDue()
    {
        var s = Store.Settings;
        if (!s.Telemetry || !s.TelemetryNoticeShown) return;
        if (s.TelemetryLast is { } last && (DateTime.UtcNow - last).TotalHours < 20) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
#if TESTHOOKS
            Diag.Info("stats", "test build: not sent");
            return;
#else
            using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("RemoteHub", Updater.Current.ToString()));
            using var r = await h.PostAsync(Endpoint, new StringContent(Payload(), Encoding.UTF8, "application/json"));
            // 429: the server already counted this address this hour — nothing to retry
            if (r.IsSuccessStatusCode || (int)r.StatusCode == 429)
            {
                void Save() { s.TelemetryLast = DateTime.UtcNow; try { Store.SaveSettings(); } catch { } }
                if (_ui != null) _ui.Post(_ => Save(), null); else Save();
                Diag.Info("stats", "sent");
            }
            else Diag.Warn("stats", $"server answered {(int)r.StatusCode}");
#endif
        }
        catch (Exception ex) { Diag.Warn("stats", "not sent: " + ex.GetType().Name); }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }
}
