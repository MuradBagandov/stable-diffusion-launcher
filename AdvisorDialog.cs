using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class AdvisorDialog : LauncherDialog
{
    private readonly ComboBox gpu, goal, model, sessions, errors;
    private readonly Label summary, hint;
    private readonly RichTextBox report;
    private readonly Button apply;
    private PerformanceAdvisor advisor;
    private readonly Dictionary<AdvisorSession, Task> sessionDetails = new Dictionary<AdvisorSession, Task>();
    private double memoryGiB;
    private string proposedDraft, proposedFlag;
    internal string Draft { get; private set; }
    internal string Flag { get; private set; }

    internal AdvisorDialog(string arguments, BatchFile batch, string batchPath, AdvisorSession[] available, AdvisorSession preferred)
        : base("Советчик по настройкам", true)
    {
        var layout = Theme.Table(1, 5);
        layout.Padding = new Padding(18, 12, 18, 12);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 67));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
        summary = Theme.Label("Определяю оборудование и читаю черновик BAT…", Theme.Muted);
        summary.AutoSize = false;
        summary.Dock = DockStyle.Fill;
        summary.TextAlign = ContentAlignment.MiddleLeft;
        layout.Controls.Add(summary, 0, 0);

        var scope = Theme.Table(2, 2);
        scope.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        scope.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        scope.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        scope.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        sessions = Choice(scope, 0, "Источник данных", "Только черновик BAT");
        sessions.Items.AddRange(available);
        errors = Choice(scope, 1, "Ошибка в журнале", "Нет выбранного сеанса");
        errors.DropDownWidth = 570;
        errors.SelectionChangeCommitted += (sender, args) => goal.SelectedIndex = (int)AdvisorGoal.Error;
        layout.Controls.Add(scope, 0, 1);

        var filters = Theme.Table(3, 2);
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 47));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 27));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 26));
        filters.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        filters.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        gpu = Choice(filters, 0, "Видеокарта для совета", "Автоопределение…");
        gpu.DropDownWidth = 490;
        goal = Choice(filters, 1, "Цель", "Больше скорости", "Экономия VRAM", "Лучше качество", "Полезные параметры", "Разбор ошибки");
        model = Choice(filters, 2, "Семейство модели", "Не знаю / другое", "SD 1.5", "SDXL");
        layout.Controls.Add(filters, 0, 2);

        report = Theme.DescriptionBox();
        report.AccessibleName = "Советы по аргументам и настройкам";
        layout.Controls.Add(new ScrollTextHost(report), 0, 3);
        var footer = Theme.Table(3, 1);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hint = Theme.Label("", Theme.Muted, 9);
        hint.AutoSize = false;
        hint.Dock = DockStyle.Fill;
        hint.TextAlign = ContentAlignment.MiddleLeft;
        footer.Controls.Add(hint, 0, 0);
        var close = Theme.ActionButton("Закрыть", Close, 117);
        apply = Theme.ActionButton("Добавить в черновик", () =>
        {
            if (proposedDraft == null) return;
            Draft = proposedDraft;
            Flag = proposedFlag;
            DialogResult = DialogResult.OK;
        }, 274, true);
        apply.Enabled = false;
        apply.AccessibleDescription = "Внести аргумент в черновик BAT для проверки перед сохранением.";
        Theme.UseMutedDisabledText(apply);
        footer.Controls.Add(close, 1, 0);
        footer.Controls.Add(apply, 2, 0);
        layout.Controls.Add(footer, 0, 4);
        CancelButton = close;
        sessions.SelectedItem = (object)preferred ?? sessions.Items[0];
        sessions.SelectionChangeCommitted += async (sender, args) => await ChangeSession();
        SetContent(layout, new Size(850, 590), new Size(680, 420));
        Shown += async (sender, args) => await LoadAdvice(arguments, batch, batchPath);
    }

    private ComboBox Choice(TableLayoutPanel layout, int column, string title, params string[] choices)
    {
        var label = Theme.Label(title, Theme.Muted, 9);
        label.Anchor = AnchorStyles.Left;
        layout.Controls.Add(label, column, 0);
        var input = new DarkComboBox { AccessibleName = title, Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, column + 1 < layout.ColumnCount ? 10 : 0, 0) };
        input.Items.AddRange(choices);
        input.SelectedIndex = 0;
        input.SelectedIndexChanged += (sender, args) => RefreshAdvice();
        layout.Controls.Add(input, column, 1);
        return input;
    }

    private async Task LoadAdvice(string arguments, BatchFile batch, string batchPath)
    {
        try
        {
            var data = await Task.Run(() =>
            {
                string system = AdvisorHardware.Summary(out double memory);
                return new { System = system, Memory = memory, Gpus = AdvisorHardware.VideoAdapters(), Advice = new PerformanceAdvisor(arguments, batch) };
            });
            if (IsDisposed) return;
            memoryGiB = data.Memory;
            summary.Text = data.System + "\nЧерновик BAT · " + Path.GetDirectoryName(batchPath);
            gpu.BeginUpdate();
            try
            {
                gpu.Items.Clear();
                gpu.Items.Add(data.Gpus.Count == 0 ? "Видеокарта не определена" : "GPU для WebUI не выбран");
                foreach (AdvisorGpu adapter in data.Gpus) gpu.Items.Add(adapter);
                gpu.SelectedIndex = data.Gpus.Count == 1 ? 1 : 0;
            }
            finally { gpu.EndUpdate(); }
            advisor = data.Advice;
            await ChangeSession();
        }
        catch (Exception exception)
        {
            if (!IsDisposed) Theme.SetPlainText(report, "Не удалось получить сведения. " + exception.Message);
        }
    }

    private async Task ChangeSession()
    {
        if (advisor == null) return;
        var session = sessions.SelectedItem as AdvisorSession;
        model.SelectedIndex = 0;
        errors.BeginUpdate();
        try
        {
            errors.Items.Clear();
            if (session?.Errors.Length > 0) errors.Items.AddRange(session.Errors.Select(line => PerformanceAdvisor.ShortError(line, 130)).ToArray());
            else errors.Items.Add(session == null ? "Нет выбранного сеанса" : "Ошибки не найдены");
            errors.Enabled = session?.Errors.Length > 0;
            errors.SelectedIndex = 0;
            if (errors.Enabled) goal.SelectedIndex = (int)AdvisorGoal.Error;
            else if (goal.SelectedIndex == (int)AdvisorGoal.Error) goal.SelectedIndex = (int)AdvisorGoal.Speed;
        }
        finally { errors.EndUpdate(); }
        SelectSessionGpu(session);
        RefreshAdvice();
        if (session == null) return;

        try
        {
            if (!sessionDetails.TryGetValue(session, out Task load)) sessionDetails.Add(session, load = session.LoadDetails());
            await load;
            if (!IsDisposed && sessions.SelectedItem == session)
            {
                if (gpu.SelectedIndex == 0) SelectSessionGpu(session);
                RefreshAdvice();
            }
        }
        catch (Exception exception)
        {
            if (!IsDisposed && sessions.SelectedItem == session) hint.Text = "Часть данных сеанса недоступна. " + exception.Message;
        }
    }

    private void SelectSessionGpu(AdvisorSession session)
    {
        var adapter = session?.FindGpu(gpu.Items.OfType<AdvisorGpu>());
        gpu.SelectedItem = (object)adapter ?? (gpu.Items.Count == 2 ? gpu.Items[1] : gpu.Items[0]);
    }

    private void RefreshAdvice()
    {
        if (advisor == null) return;
        var session = sessions.SelectedItem as AdvisorSession;
        string error = errors.SelectedIndex >= 0 && errors.SelectedIndex < session?.Errors.Length ? session.Errors[errors.SelectedIndex] : null;
        string text = advisor.Recommend(gpu.SelectedItem as AdvisorGpu, memoryGiB, (AdvisorGoal)goal.SelectedIndex,
            (AdvisorModel)model.SelectedIndex, session, error, out proposedFlag, out string actionHint);
        proposedDraft = proposedFlag != null ? advisor.DraftWithFlag(proposedFlag) : null;
        Theme.SetPlainText(report, text);
        apply.Enabled = proposedDraft != null;
        apply.Text = proposedDraft == null ? "Добавить в черновик" : "В черновик · " + proposedFlag;
        hint.Text = actionHint;
    }
}
