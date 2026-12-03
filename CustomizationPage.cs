using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed class CustomizationPage : Panel
{
    private readonly Func<string> batchPath;
    private readonly Func<IEnumerable<string>, LaunchSession[]> findSessions;
    private readonly Action<LaunchSession, bool> restart;
    private readonly Dictionary<string, WebUiCustomizationFile> drafts =
        new Dictionary<string, WebUiCustomizationFile>(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> unapplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private readonly DarkGridView grid;
    private readonly Label location, status;
    private readonly TextBox search;
    private readonly ComboBox categoryFilter;
    private readonly Button edit, save, reload, import, apply;
    private readonly CheckBox changedOnly;
    private string defaultsPath, appearancePath;
    private WebUiCustomizationFile file;
    private WebUiCustomizationFile defaults, appearance;
    private int section;
    private bool filling, refreshQueued;
    private LaunchSession choicesSession;
    private DateTime choicesAt;
    private CustomizationChoices choices = new CustomizationChoices();
    private string filesError;

    private sealed class ProfileChange
    {
        internal CustomizationEntry Entry;
        internal string Field;
        internal object Before, After;
        internal string Key { get { return Entry.FieldKey(Field); } }
    }

    internal CustomizationPage(Func<string> batchPath, Func<IEnumerable<string>, LaunchSession[]> findSessions, Action<LaunchSession, bool> restart)
    {
        this.batchPath = batchPath;
        this.findSessions = findSessions;
        this.restart = restart;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        DoubleBuffered = true;
        AccessibleName = "Кастомизация WebUI";

        var layout = Theme.Table(1, 5);
        layout.Padding = new Padding(22, 14, 22, 13);
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        Controls.Add(layout);

        var header = Theme.Table(1, 2);
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Label title = Theme.Label("Кастомизация WebUI", size: 15, style: FontStyle.Bold);
        title.Anchor = AnchorStyles.Left;
        header.Controls.Add(title, 0, 0);
        location = Theme.Label("", Theme.Muted, 9);
        location.AutoSize = false;
        location.AutoEllipsis = true;
        location.Dock = DockStyle.Fill;
        location.TextAlign = ContentAlignment.MiddleLeft;
        header.Controls.Add(location, 0, 1);
        var hint = new ToolTip();
        Disposed += (sender, args) => hint.Dispose();
        location.TextChanged += (sender, args) => hint.SetToolTip(location, location.Text);
        layout.Controls.Add(header, 0, 0);

        changedOnly = new CheckBox { AccessibleName = "Только изменённые во всех разделах",
            Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat, AutoSize = false, Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Size = new Size(35, 30), Margin = new Padding(6, 0, 0, 0), TextAlign = ContentAlignment.MiddleCenter,
            Cursor = Cursors.Hand, ForeColor = Theme.Text, BackColor = Theme.Surface };
        changedOnly.FlatAppearance.BorderColor = Theme.Border;
        changedOnly.FlatAppearance.CheckedBackColor = Theme.Highlight;
        changedOnly.FlatAppearance.MouseOverBackColor = Theme.Highlight;
        hint.SetToolTip(changedOnly, "Только изменённые во всех разделах");
        changedOnly.Paint += (sender, args) => Theme.DrawFilterIcon(changedOnly, args.Graphics, changedOnly.Checked);
        changedOnly.CheckedChanged += (sender, args) => FillGrid();
        layout.Controls.Add(BuildSections(), 0, 1);
        var finder = Theme.Table(6, 1);
        finder.Margin = new Padding(0, 3, 0, 6);
        finder.Padding = new Padding(0, 2, 0, 0);
        finder.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Label searchLabel = Theme.Label("Поиск", Theme.Muted);
        searchLabel.Width = searchLabel.PreferredWidth;
        searchLabel.AutoSize = false;
        searchLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        searchLabel.TextAlign = ContentAlignment.MiddleLeft;
        searchLabel.Margin = new Padding(0, 0, 9, 0);
        finder.Controls.Add(searchLabel, 0, 0);
        search = Theme.TextBox("Поиск по названию или ключу WebUI");
        search.TextChanged += (sender, args) => FillGrid();
        Control searchField = Theme.TextField(search);
        searchField.Dock = DockStyle.None;
        searchField.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        finder.Controls.Add(searchField, 1, 0);
        categoryFilter = new DarkComboBox { AccessibleName = "Категория настроек WebUI", DropDownWidth = 340,
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0) };
        categoryFilter.SelectedIndexChanged += (sender, args) => { if (!filling && !categoryFilter.DroppedDown) FillGrid(); };
        categoryFilter.DropDownClosed += (sender, args) => FillGrid();
        finder.Controls.Add(categoryFilter, 2, 0);
        finder.Controls.Add(changedOnly, 3, 0);
        import = Theme.IconButton("Из изображения…", ImportImage, hint, DrawImageIcon);
        finder.Controls.Add(import, 4, 0);
        reload = Theme.IconButton("Перечитать файл", Reload, hint, DrawReloadIcon);
        finder.Controls.Add(reload, 5, 0);
        Action alignToolbar = () =>
        {
            int height = categoryFilter.Height;
            searchLabel.Height = searchField.Height = height;
            changedOnly.Size = import.Size = reload.Size = new Size(height, height);
        };
        categoryFilter.SizeChanged += (sender, args) => alignToolbar();
        alignToolbar();
        layout.Controls.Add(finder, 0, 2);

        grid = BuildGrid();
        grid.SelectionChanged += (sender, args) => { if (!filling) UpdateActions(); };
        grid.CellDoubleClick += (sender, args) =>
        {
            if (args.RowIndex < 0 || args.ColumnIndex < 0) return;
            if (args.ColumnIndex == 1 && BeginValueEdit()) return;
            Edit();
        };
        grid.CellClick += (sender, args) =>
        {
            if (args.RowIndex >= 0 && args.ColumnIndex == 1 && grid.Rows[args.RowIndex].Cells[1] is DataGridViewComboBoxCell &&
                BeginValueEdit() && grid.EditingControl is ComboBox choicesBox) choicesBox.DroppedDown = true;
        };
        grid.CellBeginEdit += (sender, args) =>
        {
            args.Cancel = args.ColumnIndex != 1 || !CanEditValue(Selection);
            if (!args.Cancel) save.Enabled = true;
        };
        grid.CellValidating += ValidateCell;
        grid.CellEndEdit += (sender, args) => QueueRefresh();
        grid.EditingControlShowing += (sender, args) =>
        {
            args.Control.BackColor = Theme.Surface;
            args.Control.ForeColor = Theme.Text;
            if (args.Control is ComboBox box)
            {
                box.FlatStyle = FlatStyle.Flat;
                NativeControlTheme.Apply(box);
                box.DrawMode = DrawMode.OwnerDrawFixed;
                box.DrawItem -= DrawChoice;
                box.DrawItem += DrawChoice;
                box.SelectionChangeCommitted -= CommitChoice;
                box.SelectionChangeCommitted += CommitChoice;
            }
        };
        grid.CellPainting += (sender, args) =>
        {
            if (args.RowIndex < 0 || args.ColumnIndex != 1 || !(grid.Rows[args.RowIndex].Cells[1] is DataGridViewComboBoxCell)) return;
            args.Paint(args.ClipBounds, args.PaintParts);
            int x = args.CellBounds.Right - 12, y = args.CellBounds.Top + args.CellBounds.Height / 2;
            using (var ink = new Pen(Theme.Muted))
                args.Graphics.DrawLines(ink, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
            args.Handled = true;
        };
        grid.KeyDown += (sender, args) =>
        {
            if (args.Control && args.KeyCode == Keys.Z) UndoValue(Selection);
            else if (args.KeyCode == Keys.Enter || args.KeyCode == Keys.F2)
            {
                if (!BeginValueEdit()) Edit();
            }
            else return;
            args.SuppressKeyPress = true;
        };
        layout.Controls.Add(grid, 0, 3);

        var footer = Theme.Table(5, 1);
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status = Theme.Label("", Theme.Muted, 9);
        status.AutoSize = false;
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        footer.Controls.Add(status, 0, 0);
        var actions = Theme.ActionButton("Действия…", () => { }, 111);
        Theme.AttachMenu(actions, PopulateActions);
        footer.Controls.Add(actions, 1, 0);
        var rowMenu = Theme.Menu();
        rowMenu.Opening += (sender, args) =>
        {
            foreach (ToolStripItem old in rowMenu.Items.Cast<ToolStripItem>().ToArray()) old.Dispose();
            PopulateActions(rowMenu);
            args.Cancel = rowMenu.Items.Count == 0;
        };
        grid.ContextMenuStrip = rowMenu;
        grid.Disposed += (sender, args) => rowMenu.Dispose();
        grid.CellMouseDown += (sender, args) =>
        {
            if (args.Button == MouseButtons.Right && args.RowIndex >= 0 && args.ColumnIndex >= 0)
                grid.CurrentCell = grid.Rows[args.RowIndex].Cells[args.ColumnIndex];
        };
        edit = Theme.ActionButton("Изменить…", Edit, 114);
        footer.Controls.Add(edit, 2, 0);
        save = Theme.ActionButton("Сохранить изменения", Save, 182, true);
        footer.Controls.Add(save, 3, 0);
        apply = Theme.ActionButton("Применить к сеансу…", ApplyToSession, 171);
        Theme.UseMutedDisabledText(apply);
        footer.Controls.Add(apply, 4, 0);
        layout.Controls.Add(footer, 0, 4);
        UpdateActions();
    }

    private static void DrawImageIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawRectangle(pen, -8, -7, 16, 14);
        graphics.DrawEllipse(pen, 2, -4, 3, 3);
        graphics.DrawLines(pen, new[] { new Point(-8, 5), new Point(-3, -1), new Point(1, 4), new Point(4, 1), new Point(8, 5) });
    }

    private static void DrawReloadIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawArc(pen, -7, -7, 14, 14, 47, 313);
        graphics.DrawLines(pen, new[] { new Point(4, -3), new Point(7, 0), new Point(10, -3) });
    }

    private Control BuildSections()
    {
        var sections = Theme.Table(5, 1);
        sections.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        string[] names = WebUiCustomization.SectionNames;
        for (int i = 0; i < names.Length; i++)
        {
            int index = i;
            sections.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var item = new RadioButton
            {
                Text = names[i], AutoSize = true, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat,
                Padding = new Padding(14, 0, 14, 0), Margin = new Padding(0, 0, 6, 5), Dock = DockStyle.Fill,
                Cursor = Cursors.Hand, ForeColor = Theme.Text, BackColor = Theme.Surface, Checked = i == 0
            };
            item.FlatAppearance.BorderColor = Theme.Border;
            item.FlatAppearance.CheckedBackColor = Theme.Highlight;
            item.FlatAppearance.MouseOverBackColor = Theme.Highlight;
            item.CheckedChanged += (sender, args) =>
            {
                item.ForeColor = item.Checked ? Theme.Accent : Theme.Text;
                if (!item.Checked || grid == null) return;
                section = index;
                LoadSelection();
            };
            if (item.Checked) item.ForeColor = Theme.Accent;
            sections.Controls.Add(item, i, 0);
        }
        sections.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var profiles = Theme.ActionButton("Профили конфигурации…", () => { }, 216);
        profiles.Margin = new Padding(8, 0, 0, 5);
        profiles.Height = 36;
        Theme.AttachMenu(profiles, PopulateProfiles);
        sections.Controls.Add(profiles, 4, 0);
        return sections;
    }

    private static DarkGridView BuildGrid()
    {
        var view = new DarkGridView
        {
            AccessibleName = "Параметры интерфейса WebUI", EditMode = DataGridViewEditMode.EditProgrammatically, Dock = DockStyle.Fill,
            Margin = Padding.Empty, BackgroundColor = Theme.Surface, GridColor = Theme.Border,
            BorderStyle = BorderStyle.None, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
        };
        view.RowTemplate.Height = 32;
        view.ColumnHeadersHeight = 32;
        view.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        view.ColumnHeadersDefaultCellStyle.BackColor = Theme.Stripe;
        view.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        view.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Stripe;
        view.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.Text;
        view.DefaultCellStyle.BackColor = Theme.Surface;
        view.DefaultCellStyle.ForeColor = Theme.Text;
        view.DefaultCellStyle.SelectionBackColor = Theme.Highlight;
        view.DefaultCellStyle.SelectionForeColor = Theme.Text;
        view.DefaultCellStyle.Padding = new Padding(5, 0, 4, 0);
        view.AlternatingRowsDefaultCellStyle.BackColor = Theme.Stripe;
        AddColumn(view, "Name", "Элемент", 41);
        AddColumn(view, "Value", "По умолчанию", 29);
        AddColumn(view, "Visibility", "Видимость", 13);
        AddColumn(view, "Range", "Диапазон и шаг", 17);
        return view;
    }

    private static void AddColumn(DataGridView view, string name, string label, int weight)
    {
        view.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = label, FillWeight = weight,
            ReadOnly = name != "Value", SortMode = DataGridViewColumnSortMode.NotSortable });
    }

    private static void DrawChoice(object sender, DrawItemEventArgs args)
    {
        var box = (ComboBox)sender;
        var color = (args.State & DrawItemState.Selected) != 0 ? Theme.Highlight : Theme.Surface;
        using (var background = new SolidBrush(color)) args.Graphics.FillRectangle(background, args.Bounds);
        if (args.Index < 0 || args.Index >= box.Items.Count) return;
        TextRenderer.DrawText(args.Graphics, box.GetItemText(box.Items[args.Index]), box.Font, Rectangle.Inflate(args.Bounds, -4, 0), Theme.Text,
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    private WebUiSession SelectedInstallation()
    {
        BatchFile batch = BatchFile.Read(batchPath());
        if (batch.EditRestriction != null) throw new FormatException(batch.EditRestriction);
        return new WebUiSession(batch.Path, batch.Arguments);
    }

    internal void FocusSearch() { search.Focus(); }

    internal void LoadSelection()
    {
        if (!FinishEditing()) grid.CancelEdit();
        location.Text = "";
        defaultsPath = appearancePath = filesError = null;
        defaults = appearance = file = null;
        try
        {
            WebUiSession installation = SelectedInstallation();
            defaultsPath = installation.CustomizationPath(false);
            appearancePath = installation.CustomizationPath(true);
            if (string.Equals(defaultsPath, appearancePath, StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Укажите разные файлы для --ui-config-file и --ui-settings-file.");
            defaults = OpenDocument(defaultsPath);
            appearance = OpenDocument(appearancePath);
            file = section == 3 ? appearance : defaults;
            location.Text = section == 3 ? appearancePath : defaultsPath;
        }
        catch (Exception exception) { filesError = exception.Message; }
        ShowDraftStatus();
        FillGrid();
        RefreshChoices();
    }

    private WebUiCustomizationFile OpenDocument(string path)
    {
        try
        {
            if (!drafts.TryGetValue(path, out WebUiCustomizationFile document) || !document.HasChanges)
                drafts[path] = document = WebUiCustomizationFile.Read(path);
            if (document.LoadError != null) filesError = Path.GetFileName(path) + ". " + document.LoadError;
            return document;
        }
        catch (Exception exception)
        {
            filesError = Path.GetFileName(path) + ". " + exception.Message;
            return null;
        }
    }

    private bool Editable(WebUiCustomizationFile document)
    {
        return document != null && document.LoadError == null && (document.Exists || document == appearance && defaults?.Exists == true);
    }

    private IEnumerable<WebUiCustomizationFile> Pending()
    {
        if (Editable(defaults) && defaults.HasChanges) yield return defaults;
        if (Editable(appearance) && appearance.HasChanges) yield return appearance;
    }

    private void ShowDraftStatus()
    {
        if (filesError != null) SetStatus(filesError, true);
        else if (Pending().Any()) SetStatus("Несохранённых изменений — " + Pending().Sum(document => document.ChangeCount) + ".");
        else if (!Editable(file)) SetStatus("Запустите WebUI для этой установки и перечитайте файл.");
        else SetStatus("Значения применяются после Reload UI или перезапуска WebUI.");
    }

    private void Reload()
    {
        if (!FinishEditing()) return;
        WebUiCustomizationFile target = changedOnly.Checked ? Selection?.File ?? file : file;
        if (target?.HasChanges == true)
        {
            if (!LaunchDialogs.Confirm(FindForm(), "Кастомизация WebUI",
                "Перечитать файл и сбросить несохранённые изменения?", "Перечитать")) return;
            drafts.Remove(target.Path);
        }
        LoadSelection();
    }

    private CustomizationEntry Selection { get { return grid.CurrentRow?.Tag as CustomizationEntry; } }

    private IEnumerable<CustomizationEntry> Entries(int tab)
    {
        if (tab == 3) return Editable(appearance) ? WebUiCustomization.Appearance(appearance) : Enumerable.Empty<CustomizationEntry>();
        return Editable(defaults) ? WebUiCustomization.Fields(defaults, tab) : Enumerable.Empty<CustomizationEntry>();
    }

    private bool FinishEditing()
    {
        return !grid.IsCurrentCellInEditMode ||
            StageValue(Selection, grid.EditingControl is IDataGridViewEditingControl editor ? editor.EditingControlFormattedValue :
                grid.CurrentCell.EditedFormattedValue) && grid.EndEdit();
    }

    private bool CanEditValue(CustomizationEntry entry)
    {
        return entry != null && (entry.IsTheme || entry.NumericValue || !entry.IsAppearance && entry.Fields.Contains("value") &&
            CustomizationChoices.Kind(entry.Name) != CustomizationChoiceKind.None);
    }

    private bool BeginValueEdit()
    {
        if (!CanEditValue(Selection)) return false;
        if (grid.IsCurrentCellInEditMode) return true;
        if (grid.CurrentCell.ColumnIndex != 1) grid.CurrentCell = grid.CurrentRow.Cells[1];
        return grid.BeginEdit(true);
    }

    private void CommitChoice(object sender, EventArgs args)
    {
        if (!IsDisposed && IsHandleCreated)
            BeginInvoke((Action)(() => { if (!IsDisposed && grid.EditingControl == sender) FinishEditing(); }));
    }

    private void ValidateCell(object sender, DataGridViewCellValidatingEventArgs args)
    {
        if (filling || args.RowIndex < 0 || args.ColumnIndex != 1 || !grid.IsCurrentCellInEditMode) return;
        var entry = grid.Rows[args.RowIndex].Tag as CustomizationEntry;
        args.Cancel = !StageValue(entry, args.FormattedValue);
    }

    private bool StageValue(CustomizationEntry entry, object formatted)
    {
        if (!CanEditValue(entry)) return true;
        object before = entry.Value(entry.File, "value");
        string text = Convert.ToString(formatted, CultureInfo.CurrentCulture).Trim();
        if (text == InlineText(before)) return true;
        try
        {
            if (string.IsNullOrEmpty(text)) throw new FormatException("Введите значение.");
            object value = entry.NumericValue ? (object)WebUiCustomization.ReadNumber(text, entry.Label) : text;
            entry.Validate(new Dictionary<string, object> { { "value", value } });
            entry.File.Set(entry.FieldKey("value"), value);
            ShowDraftStatus();
            return true;
        }
        catch (FormatException exception)
        {
            SetStatus(exception.Message, true);
            return false;
        }
    }

    private void QueueRefresh()
    {
        if (refreshQueued || !IsHandleCreated || IsDisposed) return;
        refreshQueued = true;
        BeginInvoke((Action)(() =>
        {
            refreshQueued = false;
            if (!IsDisposed && !grid.IsCurrentCellInEditMode) FillGrid();
        }));
    }

    private void FillGrid()
    {
        if (grid == null || grid.IsCurrentCellInEditMode) return;
        CustomizationEntry selected = Selection;
        int selectedColumn = grid.CurrentCell?.ColumnIndex ?? 0;
        string filter = search.Text.Trim();
        filling = true;
        grid.SuspendLayout();
        try
        {
            grid.Rows.Clear();
            bool changes = changedOnly.Checked;
            grid.Columns[1].HeaderText = section == 3 || changes ? "Значение" : "По умолчанию";
            grid.Columns[2].Visible = grid.Columns[3].Visible = section != 3 || changes;
            var entries = (changes ? AllEntries().Where(item => item.ChangedFields.Any()) : Entries(section)).ToArray();
            string category = UpdateCategories(changes ? AllEntries() : entries);
            var groups = entries.Where(item => (category == null || item.Category == category) &&
                (item.Label.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0 ||
                 item.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 item.Category.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0))
                .GroupBy(item => changes ? WebUiCustomization.SectionNames[item.Section] + " · " + item.Category : item.Category);
            DataGridViewRow first = null;
            DataGridViewRow restore = null;
            foreach (var group in groups)
            {
                DataGridViewRow heading = grid.Rows[grid.Rows.Add(group.Key)];
                heading.Height = 27;
                heading.ReadOnly = true;
                heading.DefaultCellStyle.BackColor = heading.DefaultCellStyle.SelectionBackColor = Theme.Stripe;
                heading.DefaultCellStyle.ForeColor = heading.DefaultCellStyle.SelectionForeColor = Theme.Accent;
                foreach (CustomizationEntry entry in group)
                {
                    DataGridViewRow row = AddRow(entry);
                    if (first == null) first = row;
                    if (entry.Key == selected?.Key && entry.Section == selected.Section) restore = row;
                }
            }
            DataGridViewRow current = restore ?? first;
            if (current != null) grid.CurrentCell = current.Cells[grid.Columns[selectedColumn].Visible ? selectedColumn : 0];
        }
        finally
        {
            grid.ResumeLayout();
            filling = false;
            UpdateActions();
        }
    }

    private IEnumerable<CustomizationEntry> AllEntries()
    {
        return Enumerable.Range(0, WebUiCustomization.SectionNames.Length).SelectMany(Entries);
    }

    private string UpdateCategories(IEnumerable<CustomizationEntry> entries)
    {
        string selected = categoryFilter.SelectedIndex > 0 ? (string)categoryFilter.SelectedItem : null;
        var items = new[] { "Все категории" }.Concat(entries.Select(item => item.Category).Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.CurrentCultureIgnoreCase)).ToArray();
        if (!categoryFilter.Items.Cast<string>().SequenceEqual(items))
        {
            categoryFilter.BeginUpdate();
            try
            {
                categoryFilter.Items.Clear();
                categoryFilter.Items.AddRange(items);
                categoryFilter.SelectedIndex = Math.Max(0, Array.IndexOf(items, selected, 1));
            }
            finally { categoryFilter.EndUpdate(); }
        }
        return categoryFilter.SelectedIndex > 0 ? (string)categoryFilter.SelectedItem : null;
    }

    private DataGridViewRow AddRow(CustomizationEntry entry)
    {
        object value = entry.Value(entry.File, entry.ValueField);
        object visibility = entry.IsAppearance ? null : entry.Value(entry.File, "visible");
        string range = entry.IsAppearance ? "" : Range(entry);
        string formatted = CanEditValue(entry) ? InlineText(value) : Display(value);
        DataGridViewRow row = grid.Rows[grid.Rows.Add(entry.Label, formatted,
            visibility is bool visible ? visible ? "Виден" : "Скрыт" : "—", range)];
        row.Tag = entry;
        string[] labels = entry.IsTheme ? entry.Choices : choices.For(entry);
        if (labels.Length != 0)
        {
            var cell = new DataGridViewComboBoxCell { DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing,
                FlatStyle = FlatStyle.Flat };
            cell.Style.Padding = new Padding(5, 0, 23, 0);
            cell.Items.AddRange(labels);
            if (!cell.Items.Contains(formatted)) cell.Items.Add(formatted);
            row.Cells[1] = cell;
            cell.Value = formatted;
        }
        row.Cells[1].ReadOnly = !CanEditValue(entry);
        row.Cells[0].ToolTipText = entry.Description + Environment.NewLine + entry.Key;
        row.Cells[1].ToolTipText = entry.Description + Environment.NewLine +
            (row.Cells[1] is DataGridViewComboBoxCell ? "Щёлкните, чтобы выбрать значение." :
            CanEditValue(entry) ? "Двойной щелчок или F2 для правки." : Display(value));
        if (visibility is bool) row.Cells[2].ToolTipText = "Показывать элемент «" + entry.Label + "» в WebUI.";
        if (range != "" && range != "—") row.Cells[3].ToolTipText = "Допустимые минимум, максимум и шаг для «" + entry.Label + "».";
        if (entry.ChangedFields.Any()) row.Cells[0].Style.ForeColor = Theme.Accent;
        return row;
    }

    private static string InlineText(object value) { return Convert.ToString(value, CultureInfo.CurrentCulture) ?? ""; }

    private string Range(CustomizationEntry entry)
    {
        object min = entry.Value(entry.File, "minimum"), max = entry.Value(entry.File, "maximum"), step = entry.Value(entry.File, "step");
        if (min == null && max == null && step == null) return "—";
        return Display(min) + "–" + Display(max) + (step == null ? "" : "  /  " + Display(step));
    }

    private static string Display(object value)
    {
        if (value == null) return "—";
        if (value is bool enabled) return enabled ? "Да" : "Нет";
        if (value is IEnumerable items && !(value is string))
        {
            string list = string.Join(", ", items.Cast<object>());
            return list.Length == 0 ? "—" : list;
        }
        return Convert.ToString(value, CultureInfo.CurrentCulture).Replace("\r", "").Replace("\n", " · ");
    }

    private void UpdateActions()
    {
        edit.Enabled = Selection != null;
        import.Enabled = section < 2 && Editable(defaults);
        int count = Pending().Sum(document => document.ChangeCount);
        changedOnly.AccessibleDescription = "Несохранённых изменений — " + count + ".";
        save.Enabled = count > 0;
        apply.Enabled = count == 0 && findSessions(ApplyPaths()).Length != 0;
        string currentPath = (changedOnly.Checked ? Selection?.File.Path : null) ?? (section == 3 ? appearancePath : defaultsPath) ?? "";
        if (location.Text != currentPath) location.Text = currentPath;
    }

    private void Edit()
    {
        CustomizationEntry entry = Selection;
        if (entry == null || !FinishEditing()) return;
        try
        {
            using (var dialog = new CustomizationEditor(entry, entry.File))
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK || dialog.Changes.Count == 0) return;
                foreach (var change in dialog.Changes) entry.File.Set(entry.FieldKey(change.Key), change.Value);
                ShowDraftStatus();
                FillGrid();
            }
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    internal void Save()
    {
        if (!FinishEditing()) return;
        var documents = Pending().ToArray();
        if (documents.Length == 0) return;
        int saved = 0;
        try
        {
            foreach (var entry in AllEntries().Where(item => item.ChangedFields.Any()))
                entry.Validate(entry.ChangedFields.ToDictionary(field => field, field => entry.Value(entry.File, field)));
            if (!LaunchDialogs.ReviewCustomization(FindForm(), null, documents.SelectMany(document => new[] { document.Path }.Concat(document.Changes())))) return;
            foreach (var document in documents)
            {
                VerifyPath(document);
                document.VerifyUnchanged();
            }
            foreach (var document in documents)
            {
                document.Save();
                unapplied.Add(document.Path);
                saved++;
            }
            SetStatus("Сохранено. Выполните Reload UI или примените настройки к сеансу.");
            FillGrid();
        }
        catch (Exception exception)
        {
            SetStatus((saved > 0 ? "Сохранено файлов — " + saved + ". " : "") + exception.Message, true);
            FillGrid();
        }
    }

    private void VerifyPath(WebUiCustomizationFile document)
    {
        if (!string.Equals(document.Path, SelectedInstallation().CustomizationPath(document == appearance), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Путь к файлу изменился в BAT. Откройте настройки заново.");
    }

    private void PopulateActions(ContextMenuStrip menu)
    {
        CustomizationEntry entry = Selection;
        if (entry != null)
        {
            foreach (string field in entry.ChangedFields)
                menu.Items.Add("Отменить правку · " + CustomizationEditor.FieldLabel(field), null, (sender, args) => Undo(entry, field));
        }
        WebUiCustomizationFile target = entry?.File ?? file;
        string title = changedOnly.Checked && target != null ? "Восстановить «" + Path.GetFileName(target.Path) + "» из копии…" :
            "Восстановить файл из копии…";
        menu.Items.Add(title, null, (sender, args) => RestoreBackup(target)).Enabled = target != null && File.Exists(target.BackupPath);
    }

    private void PopulateProfiles(ContextMenuStrip menu)
    {
        try
        {
            var profiles = CustomizationProfiles.Read().OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            bool editable = Editable(defaults) || Editable(appearance);
            menu.Items.Add("Сохранить текущие как профиль…", null, (sender, args) => SaveProfile(null)).Enabled = editable;
            if (profiles.Length != 0) menu.Items.Add(new ToolStripSeparator());
            foreach (var profile in profiles)
            {
                var item = new ToolStripMenuItem(profile.Name.Replace("&", "&&"));
                item.DropDownItems.Add("Загрузить в черновик…", null, (sender, args) => LoadProfile(profile)).Enabled = editable;
                item.DropDownItems.Add("Обновить текущими значениями…", null, (sender, args) => SaveProfile(profile.Name)).Enabled = editable;
                item.DropDownItems.Add("Переименовать…", null, (sender, args) => RenameProfile(profile.Name));
                item.DropDownItems.Add("Удалить…", null, (sender, args) => DeleteProfile(profile.Name));
                menu.Items.Add(item);
            }
        }
        catch (Exception exception)
        {
            SetStatus(exception.Message, true);
            menu.Items.Add("Профили недоступны").Enabled = false;
        }
    }

    private void SaveProfile(string existing)
    {
        if (!FinishEditing()) return;
        try
        {
            string name = existing;
            if (name == null)
                name = LaunchDialogs.Name(FindForm(), "Новый профиль конфигурации", null, false);
            else if (!LaunchDialogs.Confirm(FindForm(), "Профили конфигурации",
                "Заменить значения профиля «" + name + "» текущими настройками?", "Заменить")) return;
            if (name == null) return;
            var profile = new CustomizationProfile { Name = name };
            foreach (var entry in AllEntries())
                foreach (string field in entry.Fields) profile.ValuesFor(entry)[entry.FieldKey(field)] = entry.Value(entry.File, field);
            if (profile.Defaults.Count + profile.Appearance.Count == 0)
                throw new InvalidOperationException("Для сохранения профиля нужно загрузить настройки WebUI.");
            CustomizationProfiles.Save(profile, existing != null);
            SetStatus("Профиль «" + name + "» сохранён.");
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    private void RenameProfile(string current)
    {
        try
        {
            string name = LaunchDialogs.Name(FindForm(), "Переименовать профиль конфигурации", current, false);
            if (name == null || name == current) return;
            CustomizationProfiles.Rename(current, name);
            SetStatus("Профиль переименован в «" + name + "».");
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    private void DeleteProfile(string name)
    {
        if (!LaunchDialogs.Confirm(FindForm(), "Профили конфигурации", "Удалить профиль «" + name + "»?", "Удалить")) return;
        try
        {
            CustomizationProfiles.Delete(name);
            SetStatus("Профиль «" + name + "» удалён.");
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    private void LoadProfile(CustomizationProfile profile)
    {
        if (!FinishEditing()) return;
        try
        {
            int skipped = profile.Defaults.Count + profile.Appearance.Count;
            var changes = new List<ProfileChange>();
            foreach (var entry in AllEntries())
            {
                var candidate = new List<ProfileChange>();
                var values = profile.ValuesFor(entry);
                int unchanged = 0;
                foreach (string field in entry.Fields)
                {
                    if (!values.TryGetValue(entry.FieldKey(field), out object proposed)) continue;
                    object current = entry.Value(entry.File, field);
                    if (entry.Name == "Seed" && field == "value" && current is string && WebUiCustomizationFile.IsNumber(proposed))
                        proposed = WebUiCustomizationFile.Json(proposed);
                    else if (entry.Name == "Seed" && field == "value" && proposed is string text && WebUiCustomizationFile.IsNumber(current) &&
                        decimal.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out decimal seed)) proposed = seed;
                    if (!IsCompatible(current, proposed)) continue;
                    if (WebUiCustomizationFile.Same(current, proposed)) { unchanged++; continue; }
                    string[] options = choices.For(entry);
                    if (field == "value" && options.Length > 0)
                    {
                        string match = options.FirstOrDefault(option => string.Equals(option, proposed as string, StringComparison.OrdinalIgnoreCase));
                        if (match == null) continue;
                        proposed = match;
                    }
                    candidate.Add(new ProfileChange { Entry = entry, Field = field, Before = current, After = proposed });
                }
                skipped -= unchanged;
                if (candidate.Count == 0) continue;
                try { entry.Validate(candidate.ToDictionary(change => change.Field, change => change.After)); }
                catch (FormatException) { continue; }
                changes.AddRange(candidate);
                skipped -= candidate.Count;
            }
            string skippedText = skipped == 0 ? "" : " Пропущено несовместимых полей — " + skipped + ".";
            if (changes.Count == 0)
            {
                SetStatus("Нет новых значений для загрузки." + skippedText, skipped != 0);
                return;
            }
            var preview = changes.GroupBy(change => change.Entry.File.Path).SelectMany(group => new[] { group.Key }.Concat(group.Select(change =>
                change.Key + "\n    " + WebUiCustomizationFile.Json(change.Before) + "  →  " + WebUiCustomizationFile.Json(change.After))));
            if (!LaunchDialogs.ReviewCustomizationProfile(FindForm(), "Профиль «" + profile.Name + "»." + skippedText, preview)) return;
            foreach (var change in changes) change.Entry.File.Set(change.Key, change.After);
            SetStatus("Профиль загружен в черновик. Для записи нажмите «Сохранить изменения»." + skippedText);
            FillGrid();
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    private static bool IsCompatible(object current, object value)
    {
        if (current == null) return true;
        if (value == null) return false;
        if (WebUiCustomizationFile.IsNumber(current)) return WebUiCustomizationFile.IsNumber(value);
        if (current is IList) return value is IList;
        return current.GetType() == value.GetType();
    }

    private void UndoValue(CustomizationEntry entry)
    {
        if (entry == null) return;
        string field = grid.CurrentCell?.ColumnIndex == 2 ? "visible" : entry.ValueField;
        Undo(entry, entry.ChangedFields.Contains(field) ? field : entry.ChangedFields.FirstOrDefault());
    }

    private void Undo(CustomizationEntry entry, string field)
    {
        if (field == null || !FinishEditing()) return;
        entry.File.Undo(entry.FieldKey(field));
        ShowDraftStatus();
        FillGrid();
    }

    private void RestoreBackup(WebUiCustomizationFile target)
    {
        if (target == null || !FinishEditing()) return;
        try
        {
            var backup = WebUiCustomizationFile.Read(target.BackupPath);
            if (!backup.Exists) throw new IOException("Резервная копия файла не найдена.");
            if (backup.LoadError != null) throw new InvalidDataException("Не удалось прочитать резервную копию. " + backup.LoadError);
            string[] changes = target.CompareBackup(backup).ToArray();
            if (changes.Length == 0)
            {
                SetStatus("Резервная копия совпадает с сохранёнными настройками.");
                return;
            }
            string heading = target.Path + (target.HasChanges ? "\nЧерновик этого файла будет сброшен." : "");
            if (!LaunchDialogs.ReviewCustomization(FindForm(), heading, changes, true)) return;
            VerifyPath(target);
            target.Restore(backup);
            unapplied.Add(target.Path);
            LoadSelection();
            SetStatus("Файл восстановлен. Выполните Reload UI или примените настройки к сеансу.");
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    private void ImportImage()
    {
        if (!FinishEditing()) return;
        using (var dialog = new OpenFileDialog { Filter = "Изображения PNG, JPG и JPEG|*.png;*.jpg;*.jpeg", CheckFileExists = true,
            Title = "Выбрать изображение с параметрами генерации" })
            if (dialog.ShowDialog(FindForm()) == DialogResult.OK) LoadImage(dialog.FileName);
    }

    private void LoadImage(string path)
    {
        if (section >= 2 || !Editable(defaults)) return;
        try
        {
            var metadata = ImageCustomization.Read(path);
            var available = Entries(section).ToArray();
            ResolveSampler(metadata, available);
            var accepted = new List<KeyValuePair<CustomizationEntry, object>>();
            var skipped = new List<string>();
            foreach (CustomizationEntry entry in available)
            {
                string text = ImageCustomization.ValueFor(entry, metadata);
                if (text == null) continue;
                try
                {
                    string[] options = choices.For(entry);
                    string exact = options.FirstOrDefault(option => string.Equals(option, text, StringComparison.OrdinalIgnoreCase));
                    if (options.Length > 0 && exact == null) throw new FormatException("Значение отсутствует в списке WebUI.");
                    object proposed = ImageCustomization.ConvertFor(entry, exact ?? text);
                    entry.Validate(new Dictionary<string, object> { { "value", proposed } });
                    if (!WebUiCustomizationFile.Same(entry.Value(defaults, "value"), proposed))
                        accepted.Add(new KeyValuePair<CustomizationEntry, object>(entry, proposed));
                }
                catch (FormatException exception) { skipped.Add(entry.Label + ". " + exception.Message); }
            }
            if (accepted.Count == 0)
            {
                SetStatus(skipped.Count == 0 ? "В изображении нет новых значений для этого раздела." : string.Join(" ", skipped), skipped.Count > 0);
                return;
            }
            string[] previews = accepted.Select(item => item.Key.Label + "   ·   " + Display(item.Key.Value(defaults, "value")) +
                "  →  " + Display(item.Value)).ToArray();
            foreach (int index in LaunchDialogs.ChooseImageValues(FindForm(), WebUiCustomization.SectionNames[section], previews, skipped.ToArray()))
            {
                var change = accepted[index];
                defaults.Set(change.Key.FieldKey("value"), change.Value);
            }
            ShowDraftStatus();
            FillGrid();
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    private void ResolveSampler(IDictionary<string, string> metadata, CustomizationEntry[] available)
    {
        if (!metadata.TryGetValue("Sampler", out string combined) || metadata.ContainsKey("Schedule type") || metadata.ContainsKey("Scheduler")) return;
        CustomizationEntry sampler = available.FirstOrDefault(entry => CustomizationChoices.Kind(entry.Name) == CustomizationChoiceKind.Sampler);
        CustomizationEntry scheduler = available.FirstOrDefault(entry => CustomizationChoices.Kind(entry.Name) == CustomizationChoiceKind.Scheduler);
        if (sampler == null || scheduler == null) return;
        string[] names = choices.For(sampler);
        if (names.Contains(combined, StringComparer.OrdinalIgnoreCase)) return;
        foreach (string schedule in choices.For(scheduler).OrderByDescending(name => name.Length))
        {
            if (!combined.EndsWith(" " + schedule, StringComparison.OrdinalIgnoreCase)) continue;
            string name = combined.Substring(0, combined.Length - schedule.Length - 1);
            if (!names.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            metadata["Sampler"] = name;
            metadata["Schedule type"] = schedule;
            break;
        }
    }

    private string[] ApplyPaths()
    {
        string[] pendingPaths = new[] { defaults?.Path, appearance?.Path }.Where(path => path != null && unapplied.Contains(path)).ToArray();
        return pendingPaths.Length > 0 ? pendingPaths : file == null ? Array.Empty<string>() : new[] { file.Path };
    }

    private void ApplyToSession()
    {
        if (!FinishEditing() || Pending().Any()) return;
        try
        {
            string[] paths = ApplyPaths();
            LaunchSession[] active = findSessions(paths);
            if (active.Length == 0) { UpdateActions(); return; }
            LaunchSession selected = LaunchDialogs.ChooseCustomizationSession(FindForm(), active, out bool deferred);
            if (selected == null) return;
            if (!findSessions(paths).Contains(selected)) throw new InvalidOperationException("Выбранный сеанс уже завершён или использует другой файл.");
            restart(selected, deferred);
            SetStatus(deferred ? "Перезапуск запланирован после завершения генерации." : "Перезапускается выбранный сеанс.");
        }
        catch (Exception exception) { SetStatus(exception.Message, true); }
    }

    internal async void RefreshChoices()
    {
        if (IsDisposed || !Visible) return;
        UpdateActions();
        LaunchSession session = defaultsPath == null ? null : findSessions(new[] { defaultsPath }).FirstOrDefault();
        if (session == choicesSession && (session == null || DateTime.UtcNow < choicesAt || choices.Available)) return;
        choicesAt = DateTime.UtcNow.AddSeconds(25);
        choicesSession = session;
        choices = new CustomizationChoices();
        FillGrid();
        if (session == null) return;
        CustomizationChoices result;
        try { result = await session.ReadCustomizationChoices(); }
        catch (Exception) { return; }
        if (IsDisposed || choicesSession != session) return;
        choices = result;
        if (Visible && result.Available) FillGrid();
    }

    private void SetStatus(string text, bool error = false)
    {
        status.Text = text;
        status.ForeColor = error ? Theme.Warning : Theme.Muted;
    }
}
