using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class InstallationCheckDialog : LauncherDialog
{
    private readonly RichTextBox details;
    private readonly Label summary;
    private CancellationTokenSource active;

    internal InstallationCheckDialog(string batchPath, string arguments, string profile, int[] reservedPorts)
        : base("Проверка установки", true)
    {
        var root = Theme.Table(1, 3);
        root.Padding = new Padding(18, 12, 18, 12);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

        var overview = Theme.Panel(1, 3, Theme.Surface, new Padding(13, 6, 13, 6));
        overview.Margin = new Padding(0, 0, 0, 8);
        overview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        overview.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
        overview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var folder = Heading(System.IO.Path.GetDirectoryName(batchPath), Theme.Text, 11, FontStyle.Bold);
        var hints = new ToolTip();
        hints.SetToolTip(folder, folder.Text);
        overview.Disposed += (sender, args) => hints.Dispose();
        overview.Controls.Add(folder, 0, 0);
        overview.Controls.Add(Heading(profile == null ? "Аргументы из редактора" : "Профиль «" + profile + "»", Theme.Muted, 9), 0, 1);
        summary = Heading("Проверка выполняется…", Theme.Muted, 9);
        overview.Controls.Add(summary, 0, 2);
        root.Controls.Add(overview, 0, 0);

        details = Theme.DescriptionBox();
        details.AccessibleName = "Отчёт о проверке установки";
        details.BackColor = Theme.Background;
        var body = Theme.Panel(1, 1, Theme.Background, new Padding(12, 10, 12, 10));
        body.Controls.Add(new ScrollTextHost(details), 0, 0);
        root.Controls.Add(body, 0, 1);
        Theme.SetPlainText(details, "Читаем файлы настройки и проверяем среду Python.");

        var close = Theme.ActionButton("Закрыть", Close, 122, true);
        root.Controls.Add(close, 0, 2);
        AcceptButton = CancelButton = close;
        SetContent(root, new Size(800, 570), new Size(580, 398));
        Shown += (sender, args) => Check(batchPath, arguments, reservedPorts);
    }

    private static Label Heading(string text, Color color, float size, FontStyle style = FontStyle.Regular)
    {
        Label label = Theme.Label(text, color, size, style);
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        return label;
    }

    private async void Check(string batchPath, string arguments, int[] reservedPorts)
    {
        var cancellation = new CancellationTokenSource();
        active = cancellation;
        try
        {
            InstallationReport result = await Task.Run(() => InstallationCheck.Run(batchPath, arguments, reservedPorts, cancellation.Token),
                cancellation.Token);
            if (!IsDisposed && !cancellation.IsCancellationRequested) Display(result);
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (IsDisposed || cancellation.IsCancellationRequested) return;
            summary.Text = "Проверку завершить не удалось";
            summary.ForeColor = Theme.Warning;
            Theme.SetPlainText(details, exception.Message);
        }
        finally
        {
            active = null;
            cancellation.Dispose();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        active?.Cancel();
        base.OnFormClosed(e);
    }

    private void Display(InstallationReport report)
    {
        int warnings = report.Rows.Count(row => row.Level == InstallationCheckLevel.Warning);
        int errors = report.Rows.Count(row => row.Level == InstallationCheckLevel.Error);
        summary.Text = warnings + errors == 0 ? "Проверка завершена" :
            "Проверка завершена · ошибки " + errors + " · предупреждения " + warnings;
        summary.ForeColor = warnings + errors == 0 ? Theme.Accent : Theme.Warning;

        details.Clear();
        using (var heading = new Font(details.Font.FontFamily, 11, FontStyle.Bold))
            foreach (var group in report.Rows.GroupBy(row => row.Section))
            {
                if (details.TextLength != 0) Append("\n", Theme.Muted, details.Font);
                Append(group.Key + "\n", Theme.Accent, heading);
                foreach (InstallationCheckRow row in group)
                {
                    Append(row.Label + "   ", Theme.Muted, details.Font);
                    string prefix = row.Level == InstallationCheckLevel.Error ? "Ошибка · " :
                        row.Level == InstallationCheckLevel.Warning ? "Внимание · " : "";
                    Color color = prefix.Length != 0 ? Theme.Warning : row.Level == InstallationCheckLevel.Ready ? Theme.Accent : Theme.Text;
                    Append(prefix + row.Value.Replace("\n", "\n    ") + "\n", color, details.Font);
                }
            }
        details.Select(0, 0);
        details.ScrollToCaret();
    }

    private void Append(string text, Color color, Font font)
    {
        details.SelectionStart = details.TextLength;
        details.SelectionColor = color;
        details.SelectionFont = font;
        details.AppendText(text);
    }
}
