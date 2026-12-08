using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal static class LaunchDialogs
{
    internal static string Name(IWin32Window owner, string title, string initial, bool allowEmpty)
    {
        using (var dialog = new LauncherDialog(title))
        {
            var layout = Theme.Table(1, 3);
            layout.Padding = new Padding(18, 12, 18, 11);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.FieldHeight));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(Theme.Label("Название", Theme.Muted), 0, 0);
            TextBox input = Theme.TextBox("Название");
            input.MaxLength = 48;
            input.Text = initial ?? "";
            layout.Controls.Add(Theme.TextField(input), 0, 1);
            Button confirm = AddButtons(dialog, layout, 2, "Сохранить");
            input.TextChanged += (sender, args) => confirm.Enabled = allowEmpty || input.Text.Trim().Length != 0;
            confirm.Enabled = allowEmpty || input.Text.Trim().Length != 0;
            dialog.SetContent(layout, new Size(516, 158));
            dialog.Shown += (sender, args) => { input.Focus(); input.SelectAll(); };
            return dialog.ShowDialog(owner) == DialogResult.OK ? input.Text.Trim() : null;
        }
    }

    internal static bool ReviewChanges(IWin32Window owner, string before, string after, IList<ArgumentFinding> issues,
        string profile = null)
    {
        using (var dialog = new LauncherDialog(profile == null ? "Сравнение параметров BAT" : "Сравнение параметров профиля", true))
        {
            bool hasIssues = issues.Count != 0;
            var layout = Theme.Table(1, hasIssues ? 5 : 3);
            layout.Padding = new Padding(18, 14, 18, 12);
            int row = 0;
            if (hasIssues)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                layout.Controls.Add(Theme.Label("Сохранить параметры с замечаниями?", Theme.Warning, 11, FontStyle.Bold), 0, row++);
                var report = Theme.DescriptionBox();
                report.AccessibleName = "Результаты проверки аргументов";
                WriteArgumentFindings(report, issues);
                layout.Controls.Add(new ScrollTextHost(report) { Margin = new Padding(0, 0, 0, 8) }, 0, row++);
            }
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, hasIssues ? 28 : 60));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, hasIssues ? 22 : 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            var lines = Theme.DescriptionBox();
            lines.Font = Theme.Mono;
            if (profile != null) Append(lines, "Профиль «" + profile + "»\n\n", Theme.Accent);
            Append(lines, "Изменения аргументов\n", Theme.Text);
            foreach (var change in Changes(before, after))
                Append(lines, change.Key + "\n", change.Value);
            layout.Controls.Add(new ScrollTextHost(lines), 0, row++);
            var details = Theme.DescriptionBox();
            details.Margin = new Padding(0, 7, 0, 0);
            Append(details, "Текущая строка\n" + before + "\n\n", Theme.Muted);
            Append(details, "Новая строка\n" + after, Theme.Text);
            layout.Controls.Add(new ScrollTextHost(details), 0, row++);
            lines.Select(0, 0);
            details.Select(0, 0);
            string saveLabel = profile == null ? "Сохранить параметры" : "Сохранить профиль";
            AddButtons(dialog, layout, row, hasIssues ? "Всё равно сохранить" : saveLabel);
            if (hasIssues) FocusCancel(dialog);
            dialog.SetContent(layout, new Size(740, hasIssues ? 550 : 421), new Size(500, hasIssues ? 452 : 275));
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    internal static void ShowArgumentChecks(IWin32Window owner, IList<ArgumentFinding> issues)
    {
        ShowMessage(owner, "Проверка аргументов", new Size(700, 420), text => WriteArgumentFindings(text, issues));
    }

    internal static bool ConfirmProfileArguments(IWin32Window owner, IList<ArgumentFinding> issues)
    {
        return issues.Count == 0 || ShowMessage(owner, "Проверка аргументов профиля", new Size(700, 390), text =>
        {
            Append(text, "Сохранить профиль запуска с замечаниями?\n\n", Theme.Warning);
            WriteArgumentFindings(text, issues);
        }, "Всё равно сохранить");
    }

    private static void WriteArgumentFindings(RichTextBox text, IList<ArgumentFinding> issues)
    {
        if (issues.Count == 0) Append(text, "Замечаний к аргументам нет.", Theme.Text);
        foreach (var group in issues.GroupBy(issue => issue.Severity))
        {
            string title = group.Key == ArgumentSeverity.Error ? "Ошибки" : group.Key == ArgumentSeverity.Warning ? "Предупреждения" : "Примечания";
            Color color = group.Key == ArgumentSeverity.Note ? Theme.Muted : Theme.Warning;
            Append(text, title + "\n", color);
            foreach (var issue in group) Append(text, "• " + issue.Message + "\n", Theme.Text);
            Append(text, "\n", Theme.Text);
        }
        text.Select(0, 0);
    }

    internal static bool ReviewCustomization(IWin32Window owner, string path, IEnumerable<string> changes, bool restore = false)
    {
        return ReviewSettings(owner, restore ? "Восстановление настроек WebUI" : "Сравнение настроек WebUI", path, changes,
            restore ? "Восстановить" : "Сохранить");
    }

    internal static bool ReviewCustomizationProfile(IWin32Window owner, string name, IEnumerable<string> changes)
    {
        return ReviewSettings(owner, "Загрузка профиля конфигурации", name, changes, "Загрузить в черновик");
    }

    private static bool ReviewSettings(IWin32Window owner, string title, string heading, IEnumerable<string> changes, string confirm)
    {
        using (var dialog = new LauncherDialog(title, true))
        {
            var layout = Theme.Table(1, 2);
            layout.Padding = new Padding(18, 14, 18, 12);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
            var details = Theme.DescriptionBox();
            details.AccessibleName = "Список изменений";
            if (!string.IsNullOrEmpty(heading)) Append(details, heading + "\n\n", Theme.Muted);
            foreach (string change in changes) Append(details, change + "\n\n", Theme.Text);
            details.Select(0, 0);
            layout.Controls.Add(new ScrollTextHost(details), 0, 0);
            AddButtons(dialog, layout, 1, confirm);
            dialog.SetContent(layout, new Size(740, 410), new Size(500, 220));
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    internal static int[] ChooseImageValues(IWin32Window owner, string target, string[] items, string[] skipped)
    {
        using (var dialog = new LauncherDialog("Импорт параметров из изображения", true))
        {
            var layout = Theme.Table(1, skipped.Length == 0 ? 3 : 4);
            layout.Padding = new Padding(18, 12, 18, 11);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label title = Theme.Label("Параметры для " + target, Theme.Text, 11, FontStyle.Bold);
            title.Anchor = AnchorStyles.Left;
            layout.Controls.Add(title, 0, 0);
            var list = new CheckedListBox { AccessibleName = "Импортируемые параметры", Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Surface, ForeColor = Theme.Text,
                HorizontalScrollbar = true, IntegralHeight = false, CheckOnClick = true };
            foreach (string item in items) list.Items.Add(item, true);
            layout.Controls.Add(list, 0, 1);
            if (skipped.Length != 0)
            {
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));
                var notes = Theme.DescriptionBox();
                notes.AccessibleName = "Пропущенные значения";
                notes.Margin = new Padding(0, 6, 0, 4);
                Append(notes, string.Join("\n", skipped), Theme.Warning);
                layout.Controls.Add(new ScrollTextHost(notes), 0, 2);
            }
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
            Button confirm = AddButtons(dialog, layout, layout.RowCount - 1, "Перенести выбранное");
            list.ItemCheck += (sender, args) => confirm.Enabled =
                list.CheckedIndices.Count + (args.NewValue == CheckState.Checked ? 1 : -1) > 0;
            dialog.SetContent(layout, new Size(710, 466), new Size(500, 300));
            return dialog.ShowDialog(owner) == DialogResult.OK ? list.CheckedIndices.Cast<int>().ToArray() : Array.Empty<int>();
        }
    }

    internal static LaunchSession ChooseCustomizationSession(IWin32Window owner, LaunchSession[] sessions, out bool deferred)
    {
        deferred = false;
        using (var dialog = new LauncherDialog("Применить настройки к сеансу"))
        {
            var layout = Theme.Table(1, 4);
            layout.Padding = new Padding(18, 12, 18, 10);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            layout.Controls.Add(Theme.Label("Сеанс Stable Diffusion", Theme.Muted), 0, 0);
            var choice = GenerationDialogStyle.Choice("Сеанс Stable Diffusion");
            choice.Items.AddRange(sessions.Select(session => (object)session.Caption).ToArray());
            layout.Controls.Add(choice, 0, 1);
            var after = new CheckBox { Text = "Дождаться завершения генерации", AutoSize = true, FlatStyle = FlatStyle.Flat,
                Anchor = AnchorStyles.Left, ForeColor = Theme.Text };
            var status = Theme.Label("", Theme.Muted, 9);
            status.AutoSize = false;
            status.Dock = DockStyle.Fill;
            status.TextAlign = ContentAlignment.MiddleLeft;
            var options = Theme.Table(1, 2);
            options.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            options.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            options.Controls.Add(after, 0, 0);
            options.Controls.Add(status, 0, 1);
            layout.Controls.Add(options, 0, 2);
            Button confirm = AddButtons(dialog, layout, 3, "Перезапустить");
            Action update = () =>
            {
                status.Text = after.Checked ? "WebUI перезапустится после подтверждённого простоя." :
                    !after.Enabled ? "Без --api состояние генерации недоступно. Немедленный перезапуск может её прервать." :
                    "Немедленный перезапуск может прервать текущую генерацию.";
            };
            choice.SelectedIndexChanged += (sender, args) =>
            {
                after.Enabled = choice.SelectedIndex >= 0 && sessions[choice.SelectedIndex].UsesGenerationApi;
                after.Checked = after.Enabled;
                update();
            };
            after.CheckedChanged += (sender, args) => update();
            choice.SelectedIndex = 0;
            dialog.SetContent(layout, new Size(655, 208));
            if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
            deferred = after.Checked;
            return sessions[choice.SelectedIndex];
        }
    }

    internal static void ShowText(IWin32Window owner, string title, string content)
    {
        ShowMessage(owner, title, new Size(700, 420), text => Theme.SetPlainText(text, content));
    }

    internal static void ShowNotice(IWin32Window owner, string title, string content, bool warning = false)
    {
        ShowMessage(owner, title, new Size(580, 188), text => Append(text, content, warning ? Theme.Warning : Theme.Text));
    }

    internal static bool Confirm(IWin32Window owner, string title, string content, string label)
    {
        return ShowMessage(owner, title, new Size(560, 154), text => Append(text, content, Theme.Text), label);
    }

    private static bool ShowMessage(IWin32Window owner, string title, Size size, Action<RichTextBox> write, string confirm = null)
    {
        using (var dialog = new LauncherDialog(title, true))
        {
            var layout = Theme.Table(1, 2);
            layout.Padding = new Padding(18, 14, 18, 12);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            var text = Theme.DescriptionBox();
            text.AccessibleName = title;
            layout.Controls.Add(new ScrollTextHost(text), 0, 0);
            if (confirm != null)
            {
                AddButtons(dialog, layout, 1, confirm);
                FocusCancel(dialog);
            }
            else
            {
                var close = Theme.ActionButton("Закрыть", () => dialog.Close(), 121, true);
                layout.Controls.Add(close, 0, 1);
                dialog.AcceptButton = dialog.CancelButton = close;
            }
            dialog.SetContent(layout, size, new Size(460, 147));
            dialog.Shown += (sender, args) => { write(text); text.Select(0, 0); };
            return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    private static void FocusCancel(Form dialog)
    {
        dialog.Shown += (sender, args) => ((Control)dialog.CancelButton).Focus();
    }

    internal static void ShowLaunchComparison(IWin32Window owner, LaunchComparison comparison)
    {
        LaunchComparison.Run previous = comparison.Previous;
        LaunchComparison.Run failed = comparison.Failed;
        var lines = new List<string>
        {
            "Неудачный запуск · " + DateOf(failed), comparison.Error, ""
        };
        if (previous == null)
        {
            lines.Add("Для этой установки пока нет сохранённого успешного запуска.");
            lines.Add("");
            lines.Add("Профиль    " + ProfileOf(failed));
            lines.Add("Порт    " + PortOf(failed));
            lines.Add("Версия WebUI    " + (failed.Version ?? "Нет данных"));
            lines.Add("Аргументы    " + (failed.Arguments ?? "Нет данных"));
        }
        else
        {
            lines.Add("Последний успешный запуск · " + DateOf(previous));
            lines.Add("");
            AddComparisonField(lines, "Профиль", ProfileOf(previous), ProfileOf(failed));
            AddComparisonField(lines, "Порт", PortOf(previous), PortOf(failed));
            AddComparisonField(lines, "Версия WebUI", previous.Version, failed.Version);
            lines.Add("");
            lines.Add("Аргументы запуска");
            if (previous.Arguments != null && previous.Arguments == failed.Arguments) lines.Add("Совпадают.");
            else
            {
                if (previous.Arguments != null && failed.Arguments != null)
                    lines.AddRange(Changes(previous.Arguments, failed.Arguments).Select(change => change.Key));
                lines.Add("Успешный запуск\n" + (previous.Arguments ?? "Нет данных"));
                lines.Add("Неудачный запуск\n" + (failed.Arguments ?? "Нет данных"));
            }
        }
        ShowText(owner, "Сравнение запусков", string.Join("\n", lines));
    }

    private static void AddComparisonField(List<string> lines, string label, string before, string after)
    {
        if (before != null && before == after) lines.Add(label + "    " + before);
        else lines.Add(label + "\n   " + (before ?? "Нет данных") + " → " + (after ?? "Нет данных"));
    }

    private static string DateOf(LaunchComparison.Run run)
    {
        return run.StartedAt == default(DateTime) ? "Время недоступно" : run.StartedAt.ToLocalTime().ToString("g");
    }

    private static string ProfileOf(LaunchComparison.Run run) { return run.Profile ?? "Из BAT-файла"; }
    private static string PortOf(LaunchComparison.Run run) { return run.Port > 0 ? run.Port.ToString() : "Не назначен"; }

    private static void Append(RichTextBox text, string value, Color color)
    {
        text.SelectionStart = text.TextLength;
        text.SelectionColor = color;
        text.AppendText(value);
    }

    private static List<KeyValuePair<string, Color>> Changes(string before, string after)
    {
        var entries = new List<KeyValuePair<string, Color>>();
        try
        {
            var oldValues = GroupByOption(before);
            var newValues = GroupByOption(after);
            foreach (string key in oldValues.Keys.Concat(newValues.Keys).Distinct())
            {
                oldValues.TryGetValue(key, out string previous);
                newValues.TryGetValue(key, out string current);
                if (previous == current) continue;
                if (previous != null) entries.Add(new KeyValuePair<string, Color>("−  " + previous, Theme.Warning));
                if (current != null) entries.Add(new KeyValuePair<string, Color>("+  " + current, Theme.Accent));
            }
        }
        catch (FormatException) { }
        if (entries.Count == 0)
            entries.Add(new KeyValuePair<string, Color>("Сравните полные строки ниже, включая порядок аргументов и кавычки.", Theme.Muted));
        return entries;
    }

    private static Dictionary<string, string> GroupByOption(string arguments)
    {
        var grouped = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        string key = "";
        bool positional = false;
        foreach (ArgumentToken token in ArgumentText.Parse(arguments))
        {
            if (!positional && token.Value.StartsWith("--", StringComparison.Ordinal))
            {
                int equals = token.Value.IndexOf('=');
                key = equals < 0 ? token.Value : token.Value.Substring(0, equals);
                positional = key == "--";
            }
            if (!grouped.TryGetValue(key, out List<string> parts))
                grouped.Add(key, parts = new List<string>());
            parts.Add(token.Source);
        }
        return grouped.ToDictionary(item => item.Key, item => string.Join(" ", item.Value));
    }

    private static Button AddButtons(Form dialog, TableLayoutPanel layout, int row, string label)
    {
        var buttons = Theme.Table(3, 1);
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var cancel = Theme.ActionButton("Отмена", () => dialog.DialogResult = DialogResult.Cancel, 114);
        var confirm = Theme.ActionButton(label, () => dialog.DialogResult = DialogResult.OK, 186, true);
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(confirm, 2, 0);
        layout.Controls.Add(buttons, 0, row);
        dialog.AcceptButton = confirm;
        dialog.CancelButton = cancel;
        return confirm;
    }
}
