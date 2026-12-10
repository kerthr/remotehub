using RemoteHub.Core;

namespace RemoteHub.UI;

/// <summary>Error window with a "Save report" button and the report window (preview, anonymizing, saving, sending).</summary>
static class ReportUI
{
    const string Mail = "it@fr-services.pro";
    const string Issues = "https://github.com/kerthr/remotehub/issues/new";

    /// <summary>An unexpected error: message, details and buttons to save or copy the report.</summary>
    public static void ShowError(IWin32Window owner, Exception ex)
    {
        if (ex == null) return;
        Diag.Error("app", L.T("Необработанная ошибка"), ex);
        var details = ex.ToString();
        var save = new TaskDialogButton(L.T("Сохранить отчёт…"));
        var copy = new TaskDialogButton(L.T("Скопировать")) { AllowCloseDialog = false };
        var close = new TaskDialogButton(L.T("Закрыть"));   // the standard one is in the Windows language
        var page = new TaskDialogPage
        {
            Caption = L.T("RemoteHub — ошибка"),
            Heading = L.T("Произошла ошибка"),
            Text = ex.Message + "\n\n" + L.T("Программа продолжит работу. Чтобы помочь исправить ошибку, сохраните отчёт и отправьте его разработчикам."),
            Icon = TaskDialogIcon.Error,
            Buttons = { save, copy, close },
            DefaultButton = close,
            Expander = new TaskDialogExpander(details) { CollapsedButtonText = L.T("Подробности"), ExpandedButtonText = L.T("Скрыть подробности") },
        };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText($"RemoteHub {Updater.Display}\n{details}"); } catch { }
        };
        if (TaskDialog.ShowDialog(owner, page) == save) Show(owner, details);
    }

    /// <summary>The report window. <paramref name="errorText"/> is the error the report is about (may be null).</summary>
    public static void Show(IWin32Window owner, string errorText = null)
    {
        using var f = new Form
        {
            Text = L.T("Отчёт об ошибке"), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false,
            MinimizeBox = false, Size = new Size(900, 620), MinimumSize = new Size(640, 420), Font = SystemFonts.MessageBoxFont,
        };
        var intro = new Label
        {
            Dock = DockStyle.Top, Height = 58, Padding = new Padding(10, 10, 10, 0),
            Text = L.T("Отчёт помогает найти причину ошибки. Он сохраняется в zip-файл на этом ПК и никуда не отправляется сам. Ниже видно всё, что в него попадёт. Паролей, ключей, адресов серверов и содержимого терминалов в отчёте нет."),
        };
        var anon = new CheckBox
        {
            Dock = DockStyle.Top, Height = 30, Padding = new Padding(12, 0, 0, 0), Checked = true,
            Text = L.T("Скрыть логины, e-mail, имена сессий и имя пользователя Windows (рекомендуется)"),
        };
        var files = new ListBox { Dock = DockStyle.Left, Width = 190, IntegralHeight = false };
        var view = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font("Consolas", 9.5f),
        };
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 4) };
        body.Controls.Add(view); body.Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 6 }); body.Controls.Add(files);
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
        var cancel = new Button { Text = L.T("Отмена"), DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 28) };
        var saveBtn = new Button { Text = L.T("Сохранить…"), AutoSize = true, MinimumSize = new Size(110, 28) };
        bar.Controls.Add(cancel); bar.Controls.Add(saveBtn);
        f.Controls.Add(body); f.Controls.Add(bar); f.Controls.Add(anon); f.Controls.Add(intro);
        f.CancelButton = cancel; f.AcceptButton = saveBtn;

        List<Report.Entry> entries = null;
        void Fill()
        {
            var keep = files.SelectedIndex;
            entries = Report.Collect(errorText, anon.Checked);
            files.Items.Clear();
            foreach (var e in entries) files.Items.Add($"{e.Name}  ({Kb(e.Text.Length)})");
            files.SelectedIndex = Math.Clamp(keep, 0, files.Items.Count - 1);
        }
        files.SelectedIndexChanged += (_, _) =>
        {
            if (entries == null || files.SelectedIndex < 0) return;
            view.Text = entries[files.SelectedIndex].Text.Replace("\r\n", "\n").Replace("\n", "\r\n");
            view.Select(0, 0);
        };
        anon.CheckedChanged += (_, _) => Fill();
        saveBtn.Click += (_, _) =>
        {
            using var d = new SaveFileDialog
            {
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                FileName = $"RemoteHub-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
                Filter = L.T("Zip-архив|*.zip"),
            };
            if (d.ShowDialog(f) != DialogResult.OK) return;
            try { Report.SaveZip(d.FileName, entries); }
            catch (Exception ex) { MessageBox.Show(f, ex.Message, L.T("Не удалось сохранить отчёт"), MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
            Diag.Info("report", "saved");
            var err = entries.FirstOrDefault(e => e.Name == "error.txt")?.Text;
            f.Hide();
            Saved(owner, d.FileName, err);
            f.DialogResult = DialogResult.OK;
        };
        Theme.Apply(f);
        Fill();
        f.Shown += (_, _) => files.Focus();
        f.ShowDialog(owner);
    }

    static string Kb(int chars) => chars < 1024 ? L.F("{0} байт", chars) : L.F("{0} КБ", (chars + 1023) / 1024);

    /// <summary>After saving: where the file is and how to send it.</summary>
    static void Saved(IWin32Window owner, string path, string errorText)
    {
        var show = new TaskDialogCommandLinkButton(L.T("Показать файл в папке")) { AllowCloseDialog = false };
        var mail = new TaskDialogCommandLinkButton(L.F("Написать на {0}", Mail), L.T("Откроется новое письмо. Приложите к нему файл отчёта.")) { AllowCloseDialog = false };
        var issue = new TaskDialogCommandLinkButton(L.T("Создать issue на GitHub"), L.T("Откроется форма с версией и текстом ошибки. Перетащите в неё файл отчёта.")) { AllowCloseDialog = false };
        var page = new TaskDialogPage
        {
            Caption = L.T("Отчёт об ошибке"),
            Heading = L.T("Отчёт сохранён"),
            Text = path + "\n\n" + L.T("Программа ничего не отправляет сама. Отправьте файл удобным способом:"),
            Icon = TaskDialogIcon.ShieldSuccessGreenBar,
            Buttons = { show, mail, issue, new TaskDialogButton(L.T("Закрыть")) },
        };
        var file = Path.GetFileName(path);
        var first = (errorText ?? "").Split('\n')[0].Trim();
        if (first.Length > 200) first = first[..200] + "…";
        show.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
        };
        mail.Click += (_, _) =>
        {
            var subject = $"RemoteHub {Updater.Current}: " + (first.Length > 0 ? first : L.T("отчёт об ошибке"));
            var text = L.F("Версия: {0}\nЧто делал(а), когда возникла ошибка:\n\n\nФайл отчёта: {1} (приложите к письму)", Updater.Display, file);
            UpdateUI.OpenUrl($"mailto:{Mail}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(text)}");
        };
        issue.Click += (_, _) =>
        {
            var title = first.Length > 0 ? first : L.T("Ошибка");
            var text = L.F("**Версия:** {0}\n**Windows:** {1}\n\n**Что делал(а):**\n\n\n**Ошибка:**\n```\n{2}\n```\n\nФайл отчёта `{3}` — перетащите его сюда.",
                Updater.Display, Environment.OSVersion.Version, first, file);
            UpdateUI.OpenUrl($"{Issues}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(text)}");
        };
        TaskDialog.ShowDialog(owner, page);
    }
}
