using System.Diagnostics;
using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Dialogs of the updater: "a new version is out", download progress, errors.</summary>
static class UpdateUI
{
    static bool _busy;

    /// <summary>Background check at startup: at most once a day, silent on errors and when up to date.</summary>
    public static async void CheckOnStartup(Form owner)
    {
        var s = Store.Settings;
        if (!s.CheckUpdates || (s.UpdateCheckedAt is { } at && DateTime.UtcNow - at < TimeSpan.FromHours(20))) return;
        Updater.Release r;
        try { r = await Updater.GetLatestAsync(); }
        catch { return; }
        s.UpdateCheckedAt = DateTime.UtcNow;
        try { Store.SaveSettings(); } catch { }
        if (!Updater.IsNewer(r) || r.Version.ToString() == s.SkippedUpdate || owner.IsDisposed) return;
        Offer(owner, r, fromStartup: true);
    }

    /// <summary>Help → "Check for updates": always answers.</summary>
    public static async void CheckNow(Form owner)
    {
        if (_busy) return;
        Updater.Release r;
        try
        {
            owner.UseWaitCursor = true;
            r = await Updater.GetLatestAsync();
        }
        catch (Exception ex)
        {
            Diag.Error("update", "check", ex);
            Error(owner, L.T("Не удалось проверить обновления"), ex.Message);
            return;
        }
        finally { owner.UseWaitCursor = false; }
        Store.Settings.UpdateCheckedAt = DateTime.UtcNow;
        try { Store.SaveSettings(); } catch { }
        if (!Updater.IsNewer(r))
        {
            TaskDialog.ShowDialog(owner, new TaskDialogPage
            {
                Caption = L.T("Обновления"), Icon = TaskDialogIcon.ShieldSuccessGreenBar,
                Heading = L.T("У вас последняя версия"),
                Text = L.F("Установлена версия {0}.", Updater.Current) + (r != null ? L.F(" Последняя на GitHub: {0}.", r.Version) : ""),
            });
            return;
        }
        Offer(owner, r, fromStartup: false);
    }

    static void Offer(Form owner, Updater.Release r, bool fromStartup)
    {
        if (_busy) return;
        var kind = Updater.Installation();
        var update = new TaskDialogButton(L.T("Обновить сейчас"));
        var later = new TaskDialogButton(L.T("Позже"));
        var skip = new TaskDialogButton(L.T("Пропустить эту версию"));
        var page = new TaskDialogPage
        {
            Caption = L.T("Обновление RemoteHub"),
            Icon = TaskDialogIcon.Information,
            Heading = L.F("Доступна версия {0}", r.Version),
            Text = L.F("Сейчас установлена {0}.", Updater.Current) + (kind == Updater.InstallKind.NotInstalled
                ? L.T("\nЭта копия запущена не из установленной программы (портативная или собранная вручную), поэтому её нужно обновить вручную: откроется страница загрузки.")
                : L.T("\nПрограмма скачает установщик, проверит его контрольную сумму, закроется, обновится и запустится снова. Открытые сессии будут закрыты.") +
                  (kind == Updater.InstallKind.PerMachine ? L.T("\nУстановка для всех пользователей: Windows попросит права администратора.") : "")),
            Expander = new TaskDialogExpander(Trim(r.Notes)) { CollapsedButtonText = L.T("Что нового"), ExpandedButtonText = L.T("Скрыть") },
            Buttons = fromStartup ? new TaskDialogButtonCollection { update, later, skip } : new TaskDialogButtonCollection { update, later },
            DefaultButton = update,
            AllowCancel = true,
            Footnote = new TaskDialogFootnote(L.T("Проверку при запуске можно выключить: Помощь → «Проверять обновления при запуске»")),
        };
        if (kind == Updater.InstallKind.NotInstalled) update.Text = L.T("Открыть страницу загрузки");

        var res = TaskDialog.ShowDialog(owner, page);
        if (res == skip) { Store.Settings.SkippedUpdate = r.Version.ToString(); try { Store.SaveSettings(); } catch { } return; }
        if (res != update) return;
        if (kind == Updater.InstallKind.NotInstalled) { OpenUrl(r.PageUrl ?? Updater.ReleasesUrl); return; }
        Download(owner, r, kind);
    }

    static void Download(Form owner, Updater.Release r, Updater.InstallKind kind)
    {
        _busy = true;
        using var cts = new CancellationTokenSource();
        var cancel = TaskDialogButton.Cancel;
        var bar = new TaskDialogProgressBar { Minimum = 0, Maximum = 1000 };
        var page = new TaskDialogPage
        {
            Caption = L.T("Обновление RemoteHub"),
            Heading = L.F("Загрузка версии {0}", r.Version),
            Text = L.F("{0}, {1:0.0} МБ", r.MsiName, r.MsiSize / 1048576.0),
            ProgressBar = bar,
            Buttons = { cancel },
            AllowCancel = true,
        };
        string msi = null; Exception error = null;
        page.Created += async (_, _) =>
        {
            var progress = new Progress<double>(p => { bar.Value = (int)(p * 1000); page.Text = L.F("{0}: {1:0.0} из {2:0.0} МБ", r.MsiName, p * r.MsiSize / 1048576.0, r.MsiSize / 1048576.0); });
            try { msi = await Updater.DownloadAsync(r, progress, cts.Token); }
            catch (Exception ex) { error = ex; }
            if (page.BoundDialog != null) cancel.PerformClick();
        };
        TaskDialog.ShowDialog(owner, page);
        if (msi == null) cts.Cancel();
        _busy = false;

        if (msi == null)
        {
            if (error != null) Diag.Error("update", "download", error);
            if (error != null && error is not OperationCanceledException) Error(owner, L.T("Не удалось скачать обновление"), error.Message);
            return;
        }
        try
        {
            Diag.Info("update", $"install {r.Version} ({kind})");
            Updater.StartInstall(msi, kind);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return;   // the UAC prompt was declined: keep working in the current version
        }
        catch (Exception ex)
        {
            Diag.Error("update", "install", ex);
            Error(owner, L.T("Не удалось запустить установку"), ex.Message);
            return;
        }
        Application.Exit();
    }

    static string Trim(string notes)
    {
        notes = (notes ?? "").Replace("\r\n", "\n");
        int cut = notes.IndexOf("\n---", StringComparison.Ordinal);
        if (cut > 0) notes = notes[..cut];
        notes = notes.Trim();
        return notes.Length > 1500 ? notes[..1500] + "…" : notes.Length == 0 ? L.T("Описание изменений есть на странице релиза.") : notes;
    }

    static void Error(Form owner, string heading, string text)
    {
        var open = new TaskDialogButton(L.T("Открыть страницу загрузки"));
        var res = TaskDialog.ShowDialog(owner, new TaskDialogPage
        {
            Caption = L.T("Обновление RemoteHub"), Icon = TaskDialogIcon.Warning,
            Heading = heading, Text = text,
            Buttons = { open, TaskDialogButton.Close }, DefaultButton = TaskDialogButton.Close,
        });
        if (res == open) OpenUrl(Updater.ReleasesUrl);
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
