using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class GenerationDialogStyle
{
    internal static ComboBox Choice(string label)
    {
        return new DarkComboBox { AccessibleName = label,
            Anchor = AnchorStyles.Left | AnchorStyles.Right };
    }

    internal static void AddLabel(TableLayoutPanel table, string caption, int column, int row)
    {
        Label label = Theme.Label(caption, Theme.Muted);
        label.Anchor = AnchorStyles.Left;
        table.Controls.Add(label, column, row);
    }
}

internal sealed class GenerationInputs : TableLayoutPanel
{
    private readonly TextBox prompt, negative;
    private readonly NumericUpDown seed, width, height, steps, cfg;
    internal GenerationInputs()
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        ColumnCount = 2;
        RowCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 153));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Percent, 56));
        RowStyles.Add(new RowStyle(SizeType.Percent, 44));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        prompt = TextField("Промпт", 0);
        negative = TextField("Негативный промпт", 1);
        prompt.Text = "Landscape at sunrise, detailed natural light";

        var numbers = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
        seed = Number(numbers, "Seed", 0, uint.MaxValue, 42, 101);
        width = Number(numbers, "Ширина", 64, 4096, 512, 67, 8);
        height = Number(numbers, "Высота", 64, 4096, 512, 67, 8);
        steps = Number(numbers, "Шаги", 1, 150, 20, 58);
        cfg = Number(numbers, "CFG", 1, 30, 7, 63, 0.5m);
        Controls.Add(numbers, 0, 2);
        SetColumnSpan(numbers, 2);
    }

    private TextBox TextField(string name, int row)
    {
        GenerationDialogStyle.AddLabel(this, name, 0, row);
        var input = Theme.TextBox(name);
        input.Multiline = true;
        input.ScrollBars = ScrollBars.Vertical;
        input.MaxLength = 12000;
        Control field = Theme.TextField(input);
        field.Margin = new Padding(0, 3, 0, 3);
        Controls.Add(field, 1, row);
        return input;
    }

    private static NumericUpDown Number(FlowLayoutPanel row, string name, decimal min, decimal max, decimal initial, int size, decimal increment = 1)
    {
        Label label = Theme.Label(name, Theme.Muted, 9);
        label.Margin = new Padding(row.Controls.Count == 0 ? 0 : 12, 13, 2, 0);
        row.Controls.Add(label);
        var input = new NumericUpDown { AccessibleName = name, Minimum = min, Maximum = max, Value = initial,
            Width = size, Increment = increment, DecimalPlaces = increment < 1 ? 1 : 0,
            BackColor = Theme.Surface, ForeColor = Theme.Text, Margin = new Padding(2, 9, 1, 0) };
        row.Controls.Add(input);
        return input;
    }

    internal GenerationRequest Read()
    {
        return new GenerationRequest(prompt.Text, negative.Text, (long)seed.Value, (int)width.Value, (int)height.Value, (int)steps.Value, cfg.Value);
    }
}

internal sealed class ProfileBenchmarkDialog : LauncherDialog
{
    private readonly Func<StartupProfile, StartupProfile, GenerationRequest, CancellationToken, Action<string>, Task<string>> benchmark;
    private readonly ComboBox first, second;
    private readonly GenerationInputs inputs;
    private readonly RichTextBox output;
    private readonly Button run, cancel;
    private CancellationTokenSource active;

    internal ProfileBenchmarkDialog(IList<StartupProfile> profiles,
        Func<StartupProfile, StartupProfile, GenerationRequest, CancellationToken, Action<string>, Task<string>> benchmark)
        : base("Тест производительности профилей", true)
    {
        this.benchmark = benchmark;
        var root = Theme.Table(1, 6);
        root.Padding = new Padding(16, 10, 16, 12);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 2; i++) root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 146));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 45));
        first = AddProfile(root, profiles, "Первый профиль", 0, 0);
        second = AddProfile(root, profiles, "Второй профиль", 1, 1);
        inputs = new GenerationInputs();
        root.Controls.Add(inputs, 0, 2);
        Label hint = Theme.Label("Два последовательных запуска · одна модель, промпт и seed · изображения теста не сохраняются", Theme.Muted, 9);
        hint.Anchor = AnchorStyles.Left;
        root.Controls.Add(hint, 0, 3);
        output = Theme.DescriptionBox();
        output.AccessibleName = "Ход и результаты теста профилей";
        root.Controls.Add(new ScrollTextHost(output), 0, 4);
        var actions = Theme.Table(3, 1);
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        cancel = Theme.ActionButton("Закрыть", () => { if (active == null) Close(); else active.Cancel(); }, 117);
        run = Theme.ActionButton("Запустить тест", Run, 155, true);
        actions.Controls.Add(cancel, 1, 0);
        actions.Controls.Add(run, 2, 0);
        root.Controls.Add(actions, 0, 5);
        CancelButton = cancel;
        SetContent(root, new Size(790, 482), new Size(790, 455));
    }

    private static ComboBox AddProfile(TableLayoutPanel root, IList<StartupProfile> profiles, string text, int row, int index)
    {
        var line = Theme.Table(2, 1);
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 153));
        line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        GenerationDialogStyle.AddLabel(line, text, 0, 0);
        var choice = GenerationDialogStyle.Choice(text);
        foreach (StartupProfile profile in profiles) choice.Items.Add(profile);
        choice.SelectedIndex = index;
        line.Controls.Add(choice, 1, 0);
        root.Controls.Add(line, 0, row);
        return choice;
    }

    private async void Run()
    {
        if (active != null) return;
        try
        {
            if (first.SelectedItem == second.SelectedItem) throw new InvalidOperationException("Выберите два разных профиля.");
            GenerationRequest request = inputs.Read();
            active = new CancellationTokenSource();
            run.Enabled = first.Enabled = second.Enabled = inputs.Enabled = false;
            cancel.Text = "Отменить";
            string result = await benchmark((StartupProfile)first.SelectedItem, (StartupProfile)second.SelectedItem,
                request, active.Token, stage => Theme.SetPlainText(output, stage));
            Theme.SetPlainText(output, result);
        }
        catch (OperationCanceledException) { Theme.SetPlainText(output, "Тест отменён."); }
        catch (Exception exception) { Theme.SetPlainText(output, exception.Message); }
        finally
        {
            active?.Dispose();
            active = null;
            run.Enabled = first.Enabled = second.Enabled = inputs.Enabled = true;
            cancel.Text = "Закрыть";
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (active == null || e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;
        active.Cancel();
    }
}
