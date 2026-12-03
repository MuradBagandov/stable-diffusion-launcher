using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class ResourceOverview : TableLayoutPanel
{
    private sealed class RowKey
    {
        internal readonly LaunchSession Session;
        internal readonly int? Pid;

        internal RowKey(LaunchSession session, int? pid)
        {
            Session = session;
            Pid = pid;
        }
    }

    private sealed class ResourceRow
    {
        internal RowKey Key;
        internal object[] Values;
        internal string NameTip, ProgressTip, CloseTip;
    }

    private readonly DataGridView grid;
    private readonly DataGridViewColumn progressColumn, closeColumn;
    private readonly ResourceHistory history;
    private readonly Label summary, hint;
    private readonly HashSet<LaunchSession> expanded = new HashSet<LaunchSession>();
    private IList<SessionReading> readings = new SessionReading[0];
    private LaunchSession currentSession;
    private bool rendering;
    internal event Action<LaunchSession> OpenSession;
    internal event Action<LaunchSession> SessionSelected;
    internal event Action<LaunchSession> CloseSession;
    internal event Action LayoutChanged;

    internal ResourceOverview(LauncherPreferences preferences)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = new Padding(12, 9, 12, 6);
        BackColor = Theme.Surface;
        ColumnCount = 1;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = Theme.Table(3, 1);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Label title = Theme.Label("Ресурсы сеансов", Theme.Text, 12, FontStyle.Bold);
        title.Anchor = AnchorStyles.Left;
        summary = Theme.Label("Активные сеансы 0 / " + MainForm.SessionLimit + "  ·  Процессы 0", Theme.Accent, 10, FontStyle.Bold);
        summary.Anchor = AnchorStyles.Right;
        header.Controls.Add(title, 0, 0);
        header.Controls.Add(summary, 1, 0);
        Button columns = Theme.ActionButton("Столбцы…", () => { }, 108);
        columns.Height = 34;
        header.Controls.Add(columns, 2, 0);
        Controls.Add(header, 0, 0);

        grid = new DarkGridView
        {
            AccessibleName = "Загрузка ресурсов по сеансам и процессам", Dock = DockStyle.Fill, Margin = Padding.Empty,
            ReadOnly = true, RowHeadersVisible = false, MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, BorderStyle = BorderStyle.None,
            BackgroundColor = Theme.Background, GridColor = Theme.Border, EnableHeadersVisualStyles = false,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            AllowUserToOrderColumns = false, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
        };
        grid.RowTemplate.Height = 28;
        grid.ColumnHeadersHeight = 29;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Stripe;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Stripe;
        grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
        grid.DefaultCellStyle.BackColor = Theme.Background;
        grid.DefaultCellStyle.ForeColor = Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor = Theme.Highlight;
        grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.DefaultCellStyle.Padding = new Padding(5, 0, 4, 0);

        AddColumn("", 30, "Развернуть список процессов сеанса");
        AddColumn("Сеанс / процесс", 210, "Двойной щелчок открывает журнал").AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
        AddColumn("PID", 61, "Идентификатор процесса Windows");
        AddColumn("Процессы", 96, "Число процессов в сеансе");
        AddColumn("ЦП", 65, "Доля общей мощности процессора");
        AddColumn("ОЗУ", 78, "Рабочий набор процессов");
        AddColumn("GPU", 65, "Загрузка наиболее занятого движка GPU");
        AddColumn("VRAM", 78, "Выделенная видеопамять");
        progressColumn = AddColumn("Генерация", 118, "Прогресс и оставшееся время по данным API WebUI");
        closeColumn = AddColumn("", 38, "Остановить сеанс и закрыть его вкладку");
        closeColumn.Name = "CloseSession";
        closeColumn.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        closeColumn.DefaultCellStyle.ForeColor = Theme.Warning;
        grid.Columns[0].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        ConfigureColumns(columns, preferences);
        grid.CellClick += (sender, args) =>
        {
            if (args.RowIndex < 0) return;
            DataGridViewRow row = grid.Rows[args.RowIndex];
            var key = row.Tag as RowKey;
            if (args.ColumnIndex == 0) Expand(key);
            else if (args.ColumnIndex == closeColumn.Index && Equals(row.Cells[closeColumn.Index].Value, "×"))
                CloseSession?.Invoke(key.Session);
        };
        grid.CellDoubleClick += (sender, args) =>
        {
            if (args.ColumnIndex <= 0 || args.ColumnIndex == closeColumn.Index || args.RowIndex < 0) return;
            var key = grid.Rows[args.RowIndex].Tag as RowKey;
            if (key != null) OpenSession?.Invoke(key.Session);
        };
        grid.KeyDown += (sender, args) =>
        {
            if (args.KeyCode != Keys.Space && args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            var key = grid.CurrentRow?.Tag as RowKey;
            if (key == null) return;
            if (grid.CurrentCell?.ColumnIndex == closeColumn.Index)
            {
                if (Equals(grid.CurrentCell.Value, "×")) CloseSession?.Invoke(key.Session);
            }
            else if (args.KeyCode == Keys.Space) Expand(key);
            else OpenSession?.Invoke(key.Session);
        };
        hint = Theme.Label("Запустите Stable Diffusion, чтобы увидеть расход ресурсов.", Theme.Muted, 9);
        hint.Dock = DockStyle.Fill;
        hint.AutoSize = false;
        hint.AutoEllipsis = true;
        hint.TextAlign = ContentAlignment.MiddleLeft;
        history = new ResourceHistory(preferences);
        Controls.Add(BuildResourceSplit(preferences), 0, 1);
        grid.CurrentCellChanged += (sender, args) =>
        {
            if (rendering) return;
            currentSession = (grid.CurrentRow?.Tag as RowKey)?.Session;
            history.SelectSession(currentSession);
            if (currentSession != null) SessionSelected?.Invoke(currentSession);
        };
        VisibleChanged += (sender, args) => { if (Visible) Render(); };
    }

    private SplitContainer BuildResourceSplit(LauncherPreferences preferences)
    {
        var split = new SplitContainer
        {
            Orientation = Orientation.Horizontal, Dock = DockStyle.Fill, Margin = Padding.Empty,
            Size = new Size(800, 390), Panel1MinSize = 91, Panel2MinSize = 108, SplitterWidth = 12,
            BackColor = Theme.Surface, AccessibleName = "Высота таблицы и графика ресурсов"
        };
        var readingsPanel = Theme.Table(1, 2);
        readingsPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        readingsPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        readingsPanel.Controls.Add(grid, 0, 0);
        readingsPanel.Controls.Add(hint, 0, 1);
        split.Panel1.Controls.Add(readingsPanel);

        var chart = Theme.Table(1, 2);
        chart.BackColor = Theme.Background;
        chart.Padding = new Padding(9, 0, 9, 0);
        chart.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        chart.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var toolbar = Theme.Table(5, 1);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 5; i++) toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var title = Theme.Label("График ресурсов", Theme.Text, 10, FontStyle.Bold);
        title.Anchor = AnchorStyles.Left;
        toolbar.Controls.Add(title, 0, 0);
        AddChartToggle(toolbar, "ОЗУ", Theme.Accent, preferences.GraphRam, value => preferences.GraphRam = value, 1);
        AddChartToggle(toolbar, "VRAM", ResourceHistory.VideoColor, preferences.GraphVram, value => preferences.GraphVram = value, 2);
        AddChartToggle(toolbar, "ЦП", ResourceHistory.CpuColor, preferences.GraphCpu, value => preferences.GraphCpu = value, 3);
        AddChartToggle(toolbar, "GPU", ResourceHistory.GpuColor, preferences.GraphGpu, value => preferences.GraphGpu = value, 4);
        chart.Controls.Add(toolbar, 0, 0);
        chart.Controls.Add(history, 0, 1);
        split.Panel2.Controls.Add(chart);

        bool positioning = false;
        int lastAvailable = -1;
        EventHandler fit = (sender, args) =>
        {
            int available = split.ClientSize.Height - split.SplitterWidth;
            if (available == lastAvailable || available < split.Panel1MinSize + split.Panel2MinSize) return;
            lastAvailable = available;
            int height = (int)Math.Round(available * preferences.ResourceSplitFraction);
            positioning = true;
            try { split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(height, available - split.Panel2MinSize)); }
            finally { positioning = false; }
        };
        split.SizeChanged += fit;
        split.SplitterMoved += (sender, args) =>
        {
            int available = split.ClientSize.Height - split.SplitterWidth;
            if (positioning || available != lastAvailable) return;
            preferences.ResourceSplitFraction = (double)split.SplitterDistance / available;
            LayoutChanged?.Invoke();
        };
        split.Paint += Theme.DrawSplitter;
        fit(split, EventArgs.Empty);
        return split;
    }

    private void AddChartToggle(TableLayoutPanel toolbar, string caption, Color color, bool initial, Action<bool> save, int column)
    {
        var toggle = new CheckBox
        {
            Text = caption, Checked = initial, AutoSize = true, Anchor = AnchorStyles.Right,
            FlatStyle = FlatStyle.Flat, ForeColor = color, Margin = new Padding(15, 0, 0, 0),
            AccessibleName = "Показывать на графике " + caption
        };
        toggle.CheckedChanged += (sender, args) =>
        {
            save(toggle.Checked);
            history.Invalidate();
            LayoutChanged?.Invoke();
        };
        toolbar.Controls.Add(toggle, column, 0);
    }

    private DataGridViewTextBoxColumn AddColumn(string label, int width, string tip)
    {
        var column = new DataGridViewTextBoxColumn
        {
            HeaderText = label, Name = label, Width = width, MinimumWidth = width < 50 ? width : 60,
            ToolTipText = tip, SortMode = DataGridViewColumnSortMode.NotSortable, Resizable = DataGridViewTriState.False
        };
        grid.Columns.Add(column);
        return column;
    }

    private void ConfigureColumns(Button button, LauncherPreferences preferences)
    {
        var menu = Theme.Menu();
        foreach (DataGridViewColumn column in grid.Columns.Cast<DataGridViewColumn>().Skip(2).Take(grid.Columns.Count - 3))
        {
            column.Resizable = DataGridViewTriState.True;
            if (preferences.ResourceWidths.TryGetValue(column.Name, out int width)) column.Width = Math.Max(column.MinimumWidth, width);
            column.Visible = !preferences.HiddenResourceColumns.Contains(column.Name);
            var item = new ToolStripMenuItem(column.HeaderText) { CheckOnClick = true, Checked = column.Visible };
            item.CheckedChanged += (sender, args) =>
            {
                column.Visible = item.Checked;
                if (item.Checked) preferences.HiddenResourceColumns.Remove(column.Name);
                else preferences.HiddenResourceColumns.Add(column.Name);
                LayoutChanged?.Invoke();
            };
            menu.Items.Add(item);
        }
        grid.ColumnWidthChanged += (sender, args) =>
        {
            if (args.Column.Resizable != DataGridViewTriState.True) return;
            preferences.ResourceWidths[args.Column.Name] = args.Column.Width;
            LayoutChanged?.Invoke();
        };
        button.ContextMenuStrip = menu;
        button.Click += (sender, args) => menu.Show(button, new Point(0, button.Height));
        button.Disposed += (sender, args) => menu.Dispose();
    }

    internal void UpdateReadings(IList<SessionReading> value)
    {
        readings = value;
        history.Record(value);
        expanded.RemoveWhere(session => !session.IsActive);
        if (Visible) Render();
    }

    internal SessionReading LatestReading(LaunchSession session) { return readings.FirstOrDefault(item => item.Session == session); }

    internal double? PeakMemory(LaunchSession session, bool video) { return history.PeakMemory(session, video); }

    internal void SelectSession(LaunchSession session)
    {
        if (currentSession == session) return;
        currentSession = session;
        rendering = true;
        try
        {
            var row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(item =>
                item.Tag is RowKey key && key.Session == session && !key.Pid.HasValue);
            grid.CurrentCell = row?.Cells[1];
            if (row == null) grid.ClearSelection();
        }
        finally { rendering = false; }
        history.SelectSession(session);
    }

    private void Expand(RowKey key)
    {
        if (key == null || key.Pid.HasValue) return;
        if (!expanded.Add(key.Session)) expanded.Remove(key.Session);
        Render();
    }

    private void Render()
    {
        List<ResourceRow> rows = BuildRows();
        bool sameRows = grid.Rows.Count == rows.Count;
        for (int i = 0; sameRows && i < rows.Count; i++)
            sameRows = SameKey(rows[i].Key, grid.Rows[i].Tag as RowKey);
        if (!sameRows) ReplaceRows(rows);
        else
            for (int i = 0; i < rows.Count; i++) UpdateRow(grid.Rows[i], rows[i]);

        history.SelectSession(currentSession);
        int known = readings.Sum(item => item.Count.GetValueOrDefault());
        bool incomplete = readings.Any(item => !item.Count.HasValue || item.Partial && !item.Session.JobId.HasValue);
        string countText = incomplete ? known > 0 ? known + "+" : "—" : known.ToString(CultureInfo.CurrentCulture);
        summary.Text = "Активные сеансы " + readings.Count + " / " + MainForm.SessionLimit + "  ·  Процессы " + countText;
        hint.Text = readings.Count == 0 ? "Запустите Stable Diffusion, чтобы увидеть расход ресурсов." :
            "Выберите строку сеанса, чтобы открыть его или посмотреть график. Крестик завершает сеанс.";
    }

    private List<ResourceRow> BuildRows()
    {
        var rows = new List<ResourceRow>();
        foreach (SessionReading item in readings)
        {
            LaunchSession session = item.Session;
            bool showProcesses = expanded.Contains(session);
            string toggle = item.Processes.Count == 0 ? "" : showProcesses ? "−" : "+";
            string count = item.Count.HasValue ? item.Count.Value.ToString(CultureInfo.CurrentCulture) : "—";
            if (item.Partial && !session.JobId.HasValue && item.Count.HasValue) count += "+";
            var progress = session.Phase == LaunchPhase.Ready ? session.Generation : null;
            bool canClose = !session.CloseRequested && (session.CanStop || session.Phase == LaunchPhase.Stopping);
            rows.Add(new ResourceRow
            {
                Key = new RowKey(session, null),
                Values = new object[] { toggle, session.Caption, "", count, Percent(item.Cpu), Bytes(item.Ram),
                    Percent(item.Gpu), Bytes(item.Vram), progress?.Summary ?? "—", canClose ? "×" : "" },
                NameTip = item.Partial ? "Доступны показатели части процессов сеанса." : session.Caption,
                ProgressTip = progress?.Text ?? (session.UsesGenerationApi ? session.Status : "Для показа прогресса включите --api"),
                CloseTip = canClose ? "Остановить сеанс и закрыть его вкладку" : ""
            });
            if (!showProcesses) continue;
            foreach (ProcessReading process in item.Processes)
            {
                rows.Add(new ResourceRow
                {
                    Key = new RowKey(session, process.Pid),
                    Values = new object[] { "", "    " + process.Name, process.Pid, "", Percent(process.Cpu), Bytes(process.Ram),
                        Percent(process.Gpu), Bytes(process.Vram), "", "" },
                    NameTip = process.Name, ProgressTip = "", CloseTip = ""
                });
            }
        }
        return rows;
    }

    private void UpdateRow(DataGridViewRow row, ResourceRow data)
    {
        for (int index = 0; index < data.Values.Length; index++)
            if (!Equals(row.Cells[index].Value, data.Values[index])) row.Cells[index].Value = data.Values[index];
        SetTip(row.Cells[1], data.NameTip);
        SetTip(row.Cells[progressColumn.Index], data.ProgressTip);
        SetTip(row.Cells[closeColumn.Index], data.CloseTip);
    }

    private void ReplaceRows(List<ResourceRow> rows)
    {
        RowKey selected = grid.CurrentRow?.Tag as RowKey;
        int selectedColumn = grid.CurrentCell?.ColumnIndex ?? 1;
        int scroll = grid.FirstDisplayedScrollingRowIndex;
        RowKey firstVisible = scroll >= 0 ? grid.Rows[scroll].Tag as RowKey : null;
        rendering = true;
        grid.SuspendLayout();
        try
        {
            grid.Rows.Clear();
            DataGridViewRow reselect = null, parent = null;
            int restoredScroll = -1;
            foreach (ResourceRow data in rows)
            {
                DataGridViewRow row = grid.Rows[grid.Rows.Add(data.Values)];
                row.Tag = data.Key;
                if (!data.Key.Pid.HasValue)
                {
                    row.DefaultCellStyle.BackColor = Theme.Surface;
                    if (data.Key.Session == currentSession) parent = row;
                }
                SetTip(row.Cells[1], data.NameTip);
                SetTip(row.Cells[progressColumn.Index], data.ProgressTip);
                SetTip(row.Cells[closeColumn.Index], data.CloseTip);
                if (data.Key.Session == currentSession && SameKey(data.Key, selected)) reselect = row;
                if (SameKey(data.Key, firstVisible)) restoredScroll = row.Index;
            }
            grid.CurrentCell = reselect?.Cells[selectedColumn] ?? parent?.Cells[1];
            if (grid.CurrentCell == null) grid.ClearSelection();
            int first = restoredScroll >= 0 ? restoredScroll : Math.Min(scroll, grid.Rows.Count - 1);
            if (first >= 0) grid.FirstDisplayedScrollingRowIndex = first;
        }
        finally
        {
            grid.ResumeLayout();
            rendering = false;
        }
    }

    private static bool SameKey(RowKey left, RowKey right)
    {
        return right != null && left.Session == right.Session && left.Pid == right.Pid;
    }

    private static void SetTip(DataGridViewCell cell, string text)
    {
        if (cell.ToolTipText != text) cell.ToolTipText = text;
    }

    private static string Percent(double? value)
    {
        return value.HasValue ? value.Value.ToString("0.#", CultureInfo.CurrentCulture) + " %" : "—";
    }

    private static string Bytes(double? value)
    {
        if (!value.HasValue) return "—";
        double mib = value.Value / (1024d * 1024);
        return mib >= 1024 ? (mib / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " ГБ" :
            mib.ToString(mib < 10 ? "0.#" : "0", CultureInfo.CurrentCulture) + " МБ";
    }
}
