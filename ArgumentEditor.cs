using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class ArgumentEditor : LauncherDialog
{
    private readonly ArgumentOption option;
    private readonly TextBox input;
    private readonly ComboBox choices;
    private readonly Label validation;
    internal IList<string> Values { get; private set; }

    internal ArgumentEditor(string raw) : this(null, new List<string> { raw }) { }

    internal ArgumentEditor(ArgumentOption option, IList<string> initial)
        : base(option == null ? "Редактор аргументов" : "Значение параметра", true)
    {
        this.option = option;
        bool raw = option == null;
        bool repeated = option != null && option.IsRepeated;
        var layout = Theme.Table(1, 6);
        layout.Padding = new Padding(20, 16, 20, 16);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, raw ? 57 : 132));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, raw ? 0 : 24));
        layout.RowStyles.Add(repeated ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, Theme.FieldHeight));
        layout.RowStyles.Add(repeated ? new RowStyle(SizeType.Absolute, 34) : new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));

        layout.Controls.Add(Theme.Label(raw ? "COMMANDLINE_ARGS" : option.Name, size: 12, style: FontStyle.Bold), 0, 0);
        if (raw)
        {
            var hint = Theme.Label("Введите аргументы в одну строку. Путь с пробелами или обратными косыми чертами заключайте в одинарные кавычки.", Theme.Muted);
            hint.AutoSize = false;
            hint.Dock = DockStyle.Fill;
            layout.Controls.Add(hint, 0, 1);
        }
        else
        {
            RichTextBox description = Theme.DescriptionBox();
            description.Margin = new Padding(0, 0, 0, 12);
            Theme.Describe(description, option);
            layout.Controls.Add(new ScrollTextHost(description), 0, 1);
            layout.Controls.Add(Theme.Label("Значение", Theme.Muted), 0, 2);
        }

        if (!raw && option.Kind == 'c')
        {
            choices = new DarkComboBox
            {
                Margin = Padding.Empty,
                AccessibleName = "Значение параметра", Anchor = AnchorStyles.Left | AnchorStyles.Right
            };
            choices.Items.AddRange(option.Choices);
            string existing = initial.FirstOrDefault();
            if (existing != null && !choices.Items.Contains(existing)) choices.Items.Add(existing);
            choices.SelectedItem = existing ?? option.Default;
            layout.Controls.Add(choices, 0, 3);
        }
        else
        {
            input = Theme.TextBox(raw ? "Строка аргументов" : "Значение параметра", true);
            input.WordWrap = false;
            input.Multiline = repeated;
            input.ScrollBars = repeated ? ScrollBars.Both : ScrollBars.None;
            if (initial.Count == 0) input.Text = option?.Default ?? "";
            else if (repeated) input.Text = string.Join(Environment.NewLine, initial);
            else if (option != null && option.Kind == 'm') input.Text = string.Join(" ", initial.Select(ArgumentText.Quote));
            else input.Text = initial[0];
            Control field = !raw && "dDpP".IndexOf(option.Kind) >= 0
                ? Theme.PickerField(input, Browse, option.Kind == 'd' || option.Kind == 'D' ? "Выбрать папку" : "Выбрать файл")
                : Theme.TextField(input);
            layout.Controls.Add(field, 0, 3);
        }
        validation = Theme.Label("", Theme.Warning, 9);
        validation.Dock = DockStyle.Fill;
        validation.AutoSize = false;
        validation.Margin = new Padding(0, 4, 0, 0);
        layout.Controls.Add(validation, 0, 4);
        if (raw)
        {
            input.TextChanged += (sender, args) => ShowArgumentIssues();
            ShowArgumentIssues();
        }

        var buttons = Theme.Table(3, 1);
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var ok = Theme.ActionButton("Применить", Apply, 132, true);
        var cancel = Theme.ActionButton("Отмена", () => { DialogResult = DialogResult.Cancel; }, 132);
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(ok, 2, 0);
        layout.Controls.Add(buttons, 0, 5);
        AcceptButton = ok;
        CancelButton = cancel;
        SetContent(layout, new Size(raw ? 720 : 660, raw ? 292 : repeated ? 420 : 330),
            new Size(520, raw ? 255 : repeated ? 350 : 310));
        Shown += (sender, args) =>
        {
            if (input != null)
            {
                input.Focus();
                if (raw || repeated) input.SelectionStart = input.TextLength;
                else input.SelectAll();
            }
            else choices.Focus();
        };
    }

    private void Browse()
    {
        string selected;
        if (option.Kind == 'd' || option.Kind == 'D')
        {
            using (var dialog = new FolderBrowserDialog { Description = "Выберите папку", ShowNewFolderButton = false })
            {
                if (System.IO.Directory.Exists(input.Text)) dialog.SelectedPath = input.Text;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                selected = dialog.SelectedPath;
            }
        }
        else
        {
            using (var dialog = new OpenFileDialog { Filter = "Все файлы|*.*", CheckFileExists = true })
            {
                if (System.IO.File.Exists(input.Text)) dialog.FileName = input.Text;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                selected = dialog.FileName;
            }
        }
        input.Text = option.IsRepeated && input.TextLength > 0
            ? input.Text.TrimEnd('\r', '\n') + Environment.NewLine + selected
            : selected;
    }

    private void Apply()
    {
        try
        {
            Values = ReadValues();
            DialogResult = DialogResult.OK;
        }
        catch (FormatException exception) { validation.Text = exception.Message; }
        catch (ArgumentException) { validation.Text = "Введите корректный JSON-объект."; }
        catch (InvalidOperationException) { validation.Text = "Введите корректный JSON-объект."; }
    }

    private IList<string> ReadValues()
    {
        if (option == null) return new[] { ArgumentText.NormalizeLineEntry(input.Text) };
        if (option.Kind == 'c') return new[] { (string)choices.SelectedItem };

        string text = input.Text;
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("Введите значение параметра.");
        if (option.IsRepeated) return input.Lines.Where(line => !string.IsNullOrWhiteSpace(line)).ToList();
        if (option.Kind == 'm')
        {
            var values = ArgumentText.Parse(text).Select(token => token.Value).ToList();
            if (values.Count == 0 || values.Any(value => value.Length == 0 || value.StartsWith("-")))
                throw new FormatException("Укажите названия модулей через пробел.");
            return values;
        }
        if (option.Kind == 'n')
        {
            int number;
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                throw new FormatException("Введите целое число.");
            if (option.Name == "--port" && (number < 1 || number > 65535))
                throw new FormatException("Введите порт от 1 до 65535.");
            return new[] { number.ToString(CultureInfo.InvariantCulture) };
        }
        if (option.Kind == 'j' && !(new JavaScriptSerializer().DeserializeObject(text) is IDictionary<string, object>))
            throw new FormatException("Введите корректный JSON-объект.");
        return new[] { text };
    }

    private void ShowArgumentIssues()
    {
        List<ArgumentFinding> issues = ArgumentChecks.Check(input.Text, null);
        validation.ForeColor = issues.Any(issue => issue.Severity != ArgumentSeverity.Note) ? Theme.Warning : Theme.Muted;
        validation.Text = string.Join("\n", issues.Take(2).Select(issue => issue.Message));
        if (issues.Count > 2) validation.Text += "\nЕщё замечаний  " + (issues.Count - 2);
    }
}
