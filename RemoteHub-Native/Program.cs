using System.Text;
using RemoteHub.Core;
using RemoteHub.UI;

namespace RemoteHub;

internal static class Program
{
    public static MainForm MainWin { get; private set; }

    [STAThread]
    static void Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ShowError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ShowError(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => e.SetObserved();

        Store.Load();
        L.Init(Store.Settings.Language);
        Diag.Info("app", $"RemoteHub {Updater.Current} build {Updater.BuildNumber} started, language {L.Lang}");
        Store.Root.Name = L.T("Все сессии");   // set while loading, before the language was known
        if (!Store.Settings.HostTagsDone)
        {
            // sessions bound to a profile before host tags existed: tag their profiles once
            try
            {
                bool any = false;
                foreach (var s in Store.Root.AllSessions()) any |= ProfileEngine.AddHostTag(s, save: false);
                if (any) Store.SaveProfiles();
            }
            catch { }
            Store.Settings.HostTagsDone = true;
            try { Store.SaveSettings(); } catch { }
        }
        Sessions.FileBrowserView.CleanStaleTemp();
        Theme.Set(Store.Settings.Theme);
        MainWin = new MainForm();
        Application.Run(MainWin);
    }

    static void ShowError(Exception ex)
    {
        if (ex == null) return;
        try
        {
            File.AppendAllText(Path.Combine(Store.Dir, "error.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {Diag.Scrub(ex.ToString())}\n\n");
        }
        catch { }
        try { ReportUI.ShowError(MainWin != null && !MainWin.IsDisposed ? MainWin : null, ex); }
        catch { MessageBox.Show(ex.Message, L.T("RemoteHub — ошибка"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
