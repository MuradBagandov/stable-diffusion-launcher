using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class CustomizationEditor : LauncherDialog
{
    private static readonly string[] FieldOrder = { "value", "selected", "visible", "minimum", "maximum", "step" };
    private readonly CustomizationEntry entry;
    private readonly Dictionary<string, object> original = new Dictionary<string, object>();
    private readonly Dictionary<string, Func<object>> read = new Dictionary<string, Func<object>>();
    private readonly Label error;
    internal Dictionary<string, object> Changes { get; private set; }

    internal CustomizationEditor(CustomizationEntry entry, WebUiCustomizationFile file) : base(entry.Label)
    {
        this.entry = entry;
        var layout = Theme.Table(2, entry.Fields.Count + 3);
        layout.Padding = new Padding(17, 12, 17, 12);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 145));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int height = 141;
        Label description = Theme.Label(entry.Description, Theme.Muted, 9);
        description.Dock = DockStyle.Fill;
        description.AutoSize = false;
        description.AutoEllipsis = true;
        description.TextAlign = ContentAlignment.MiddleLeft;
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        layout.Controls.Add(description, 0, 0);
        layout.SetColumnSpan(description, 2);
        var hints = new ToolTip();
        Disposed += (sender, args) => hints.Dispose();
        hints.SetToolTip(description, entry.Description + Environment.NewLine + entry.Key);

        int row = 1;
        foreach (string field in FieldOrder.Where(entry.Fields.Contains))
        {
            object value = entry.Value(file, field);
            original.Add(field, value);
            string label = FieldLabel(field);
            Label caption = Theme.Label(label, Theme.Muted);
            caption.Anchor = AnchorStyles.Left;
            Control input = BuildInput(field, label, value, out int rowHeight);
            input.Margin = new Padding(0, 2, 0, 4);
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, rowHeight));
            layout.Controls.Add(caption, 0, row);
            layout.Controls.Add(input, 1, row++);
            height += rowHeight;
        }

        error = Theme.Label("", Theme.Warning, 9);
        error.AutoSize = false;
        error.Dock = DockStyle.Fill;
        error.TextAlign = ContentAlignment.MiddleLeft;
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        layout.Controls.Add(error, 0, row);
        layout.SetColumnSpan(error, 2);

        var footer = Theme.Table(3, 1);
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Button cancel = Theme.ActionButton("Отмена", () => DialogResult = DialogResult.Cancel, 118);
        Button apply = Theme.ActionButton("Применить", Apply, 140, true);
        footer.Controls.Add(cancel, 1, 0);
        footer.Controls.Add(apply, 2, 0);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(footer, 0, row + 1);
        layout.SetColumnSpan(footer, 2);
        CancelButton = cancel;
        AcceptButton = apply;
        SetContent(layout, new Size(635, height));
    }

    internal static string FieldLabel(string field)
    {
        switch (field)
        {
            case "selected": return "Выбранная вкладка";
            case "visible": return "Видимость";
            case "minimum": return "Минимум";
            case "maximum": return "Максимум";
            case "step": return "Шаг";
            default: return "Значение";
        }
    }

    private Control BuildInput(string field, string label, object value, out int height)
    {
        height = 43;
        if (entry.IsTheme)
        {
            height = 80;
            return ThemeInput(field, value as string ?? "Default");
        }
        if (value is bool enabled)
        {
            var box = new CheckBox { Text = field == "visible" ? "Показывать" : "Включено", AccessibleName = label,
                AutoSize = true, Anchor = AnchorStyles.Left, Checked = enabled, FlatStyle = FlatStyle.Flat, ForeColor = Theme.Text };
            read.Add(field, () => box.Checked);
            return box;
        }

        var input = Theme.TextBox(label);
        input.MaxLength = 1024 * 1024;
        bool number = WebUiCustomizationFile.IsNumber(value);
        bool json = !number && value != null && !(value is string);
        string initial = json || number ? WebUiCustomizationFile.Json(value) : (string)value ?? "";
        if (entry.Choices != null)
        {
            input.Text = value is IEnumerable items && !(value is string)
                ? string.Join(Environment.NewLine, items.Cast<object>()) : Convert.ToString(value, CultureInfo.CurrentCulture);
            input.Multiline = true;
            input.AcceptsReturn = true;
            input.ScrollBars = ScrollBars.Vertical;
            height = 212;
            string initialList = input.Text;
            read.Add(field, () => input.Text == initialList ? value :
                input.Lines.Select(line => line.Trim()).Where(line => line.Length > 0).Distinct(StringComparer.Ordinal).ToArray());
            return ListInput(input);
        }

        input.Text = initial;
        bool multiline = field == "value" && (entry.Key.EndsWith("prompt", StringComparison.OrdinalIgnoreCase) || initial.Contains("\n") || json);
        if (multiline)
        {
            input.Multiline = true;
            input.AcceptsReturn = true;
            input.ScrollBars = ScrollBars.Vertical;
            height = 145;
        }
        read.Add(field, () =>
        {
            if (input.Text == initial) return value;
            if (number) return WebUiCustomization.ReadNumber(input.Text, label);
            if (json) return WebUiCustomizationFile.ParseValue(input.Text);
            return entry.IsAppearance ? input.Text.Trim() : input.Text;
        });
        return Theme.TextField(input);
    }

    private Control ThemeInput(string field, string initial)
    {
        var layout = Theme.Table(1, 2);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.FieldHeight));
        var themes = new DarkComboBox { AccessibleName = "Gradio theme", MaxDropDownItems = 12,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        themes.Items.AddRange(entry.Choices);
        int customIndex = themes.Items.Add("Другая тема…");
        var custom = Theme.TextBox("Имя другой темы Gradio");
        int index = themes.Items.IndexOf(initial);
        themes.SelectedIndex = index < 0 ? customIndex : index;
        if (index < 0) custom.Text = initial;
        Control customField = Theme.TextField(custom);
        customField.Visible = index < 0;
        themes.SelectedIndexChanged += (sender, args) => customField.Visible = themes.SelectedIndex == customIndex;
        layout.Controls.Add(themes, 0, 0);
        layout.Controls.Add(customField, 0, 1);
        read.Add(field, () => themes.SelectedIndex == customIndex ? custom.Text.Trim() : themes.SelectedItem);
        return layout;
    }

    private Control ListInput(TextBox input)
    {
        var layout = Theme.Table(2, 2);
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Control text = Theme.TextField(input);
        layout.Controls.Add(text, 0, 0);
        layout.SetColumnSpan(text, 2);
        var choices = new DarkComboBox { AccessibleName = "Доступные элементы", Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = Padding.Empty };
        choices.Items.AddRange(entry.Choices);
        if (choices.Items.Count != 0) choices.SelectedIndex = 0;
        layout.Controls.Add(choices, 0, 1);
        layout.Controls.Add(Theme.ActionButton("Добавить", () =>
        {
            if (!(choices.SelectedItem is string name) || input.Lines.Any(line => line.Trim() == name)) return;
            if (input.TextLength == 0) input.Text = name;
            else input.AppendText((input.Text.EndsWith("\n", StringComparison.Ordinal) ? "" : Environment.NewLine) + name);
        }, 104), 1, 1);
        return layout;
    }

    private void Apply()
    {
        try
        {
            var edited = read.ToDictionary(item => item.Key, item => item.Value());
            Changes = edited.Where(item => !WebUiCustomizationFile.Same(original[item.Key], item.Value))
                .ToDictionary(item => item.Key, item => item.Value);
            entry.Validate(Changes);
            DialogResult = DialogResult.OK;
        }
        catch (Exception exception) when (exception is FormatException || exception is ArgumentException || exception is InvalidOperationException)
        {
            error.Text = exception.Message;
        }
    }

}
