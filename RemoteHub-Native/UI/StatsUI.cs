using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>The one-time notice about anonymous statistics; nothing is sent before it is closed.</summary>
public static class StatsUI
{
    /// <summary>Shows the notice the first time, then starts the daily signal (if allowed).</summary>
    public static void OnStartup(Form owner)
    {
        var s = Store.Settings;
        if (!s.TelemetryNoticeShown)
        {
            s.Telemetry = ShowNotice(owner, s.Telemetry);
            s.TelemetryNoticeShown = true;
            try { Store.SaveSettings(); } catch { }
        }
        Telemetry.Start();
    }

    /// <summary>Returns whether sending stays on.</summary>
    public static bool ShowNotice(IWin32Window owner, bool current)
    {
        var ok = new TaskDialogButton(L.T("Хорошо"));
        var off = new TaskDialogButton(L.T("Не отправлять"));
        var page = new TaskDialogPage
        {
            Caption = "RemoteHub",
            Heading = L.T("Анонимная статистика"),
            Text = L.T("Чтобы знать, сколько людей пользуется RemoteHub и какие версии поддерживать, программа раз в сутки сообщает на fr-services.pro:") + "\n" +
                   L.T("• случайный номер установки — его создала сама программа, он не связан с вами и с компьютером;") + "\n" +
                   L.T("• версию программы, язык интерфейса и версию Windows;") + "\n" +
                   L.T("• тип установки: MSI или портативная.") + "\n\n" +
                   L.T("IP-адрес не сохраняется. Имена, адреса серверов, логины, пароли и содержимое сессий не отправляются никогда.") + "\n" +
                   L.T("Отключить можно здесь или в любой момент в меню «Помощь»."),
            Icon = TaskDialogIcon.Information,
            Buttons = { ok, off },
            DefaultButton = current ? ok : off,
            Footnote = new TaskDialogFootnote($"<a href=\"{Telemetry.PolicyUrl}\">{L.T("Политика обработки данных")}</a>"),
            EnableLinks = true,
            Expander = new TaskDialogExpander(L.T("Что именно отправляется:") + "\n" + Telemetry.Payload(indented: true))
            {
                CollapsedButtonText = L.T("Показать запрос"), ExpandedButtonText = L.T("Скрыть запрос"),
            },
            AllowCancel = true,
        };
        page.LinkClicked += (_, e) => UpdateUI.OpenUrl(e.LinkHref);
        var r = TaskDialog.ShowDialog(owner, page, TaskDialogStartupLocation.CenterOwner);
        return r != off;
    }
}
