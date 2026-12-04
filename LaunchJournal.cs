using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal sealed class SessionTabs : TabControl
{
    internal event Action<TabPage> CloseTab;
    private TabPage pressed;
    private TabPage hovered;

    internal SessionTabs()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    private Rectangle CloseBounds(int index)
    {
        Rectangle tab = GetTabRect(index);
        int size = Math.Max(18, tab.Height * 2 / 3);
        return new Rectangle(tab.Right - size - 7, tab.Top + (tab.Height - size) / 2, size, size);
    }

    private TabPage CloseAt(Point point)
    {
        for (int i = 0; i < TabCount; i++)
            if (!((LaunchSession)TabPages[i].Tag).CloseRequested && CloseBounds(i).Contains(point))
                return TabPages[i];
        return null;
    }

    protected override void WndProc(ref Message message)
    {
        const int Down = 0x0201, Up = 0x0202;
        long coordinates = message.LParam.ToInt64();
        var point = new Point((short)coordinates, (short)(coordinates >> 16));
        if (message.Msg == Down)
        {
            pressed = CloseAt(point);
            if (pressed != null)
            {
                Capture = true;
                Invalidate();
                return;
            }
        }
        else if (message.Msg == Up && pressed != null)
        {
            TabPage tab = pressed;
            pressed = null;
            Capture = false;
            if (CloseAt(point) == tab) CloseTab?.Invoke(tab);
            Invalidate();
            return;
        }

        base.WndProc(ref message);
    }

    protected override void OnMouseCaptureChanged(EventArgs args)
    {
        if (!Capture) pressed = null;
        base.OnMouseCaptureChanged(args);
    }

    protected override void OnMouseMove(MouseEventArgs args)
    {
        TabPage tab = CloseAt(args.Location);
        if (tab != hovered)
        {
            hovered = tab;
            Cursor = tab == null ? Cursors.Default : Cursors.Hand;
            Invalidate();
        }
        base.OnMouseMove(args);
    }

    protected override void OnMouseLeave(EventArgs args)
    {
        hovered = null;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(args);
    }

    protected override void OnPaintBackground(PaintEventArgs args)
    {
        using (var fill = new SolidBrush(Theme.Surface))
            args.Graphics.FillRectangle(fill, args.ClipRectangle);
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        Graphics graphics = args.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 0; i < TabCount; i++)
        {
            Rectangle bounds = GetTabRect(i);
            if (!bounds.IntersectsWith(args.ClipRectangle)) continue;
            TabPage tab = TabPages[i];
            var session = (LaunchSession)tab.Tag;
            bool selected = i == SelectedIndex;
            Rectangle background = Rectangle.Inflate(bounds, -2, -2);
            int corner = 7;
            using (var shape = new GraphicsPath())
            {
                shape.AddArc(background.Left, background.Top, corner, corner, 180, 90);
                shape.AddArc(background.Right - corner, background.Top, corner, corner, 270, 90);
                shape.AddLine(background.Right, background.Bottom, background.Left, background.Bottom);
                shape.CloseFigure();
                using (var fill = new SolidBrush(selected ? Theme.Highlight : Theme.Surface))
                    graphics.FillPath(fill, shape);
            }
            if (selected)
            {
                using (var accent = new Pen(Theme.Accent, 2))
                    graphics.DrawLine(accent, background.Left + 1, background.Bottom - 1, background.Right - 1, background.Bottom - 1);
            }

            Rectangle close = CloseBounds(i);
            var text = new Rectangle(bounds.Left + 11, bounds.Top, Math.Max(0, close.Left - bounds.Left - 15), bounds.Height);
            TextRenderer.DrawText(graphics, tab.Text, Font, text, selected ? Theme.Text : Theme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (tab == hovered || tab == pressed)
            {
                using (var fill = new SolidBrush(tab == pressed ? Theme.Highlight : Theme.Stripe))
                    graphics.FillEllipse(fill, close);
            }

            int x = close.Left + close.Width / 2;
            int y = close.Top + close.Height / 2;
            using (var stroke = new Pen(session.CloseRequested ? Theme.Muted : Theme.Text, 1.4f))
            {
                stroke.StartCap = stroke.EndCap = LineCap.Round;
                if (session.CloseRequested) graphics.DrawLine(stroke, x - 4, y, x + 4, y);
                else
                {
                    graphics.DrawLine(stroke, x - 4, y - 4, x + 4, y + 4);
                    graphics.DrawLine(stroke, x + 4, y - 4, x - 4, y + 4);
                }
            }
        }
    }
}

internal sealed class LaunchJournal : TableLayoutPanel
{
    private const int DisplayLimit = 384 * 1024;
    private readonly RichTextBox output;
    private readonly Label launchState;
    private readonly Button restart, stop, copy, open;
    private readonly Button errorButton;
    private readonly LinkLabel diagnostic;
    private readonly LinkedList<LogLine> retained = new LinkedList<LogLine>();
    private int retainedLength, filter;
    private bool pauseScroll;
    private JournalSearch searchDialog;
    private string lastQuery = "";
    private int lastError = -1, diagnosticLine = -1;

    private struct ErrorSpan
    {
        internal int Start, Length;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr GetSetScrollPosition(IntPtr window, int message, IntPtr param, ref Point point);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr window, IntPtr rectangle, IntPtr region, uint flags);

    internal LaunchJournal(Action stopLaunch, Action restartLaunch, Action<Action> tryAction, Action openLog,
        Action<string> openResults, Action<ContextMenuStrip> sessionMenu)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = new Padding(0, 0, 0, 2);
        BackColor = Theme.Surface;
        ColumnCount = 1;
        RowCount = 4;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

        launchState = Theme.Label("", Theme.Muted, 11, FontStyle.Bold);
        launchState.AutoSize = false;
        launchState.AutoEllipsis = true;
        launchState.Dock = DockStyle.Fill;
        launchState.TextAlign = ContentAlignment.MiddleLeft;
        launchState.Margin = new Padding(12, 0, 8, 0);

        var tools = Theme.Table(5, 1);
        tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 5; i++) tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.Controls.Add(launchState, 0, 0);
        var filters = Theme.ActionButton("", () => { }, Theme.FieldHeight);
        filters.AccessibleName = "Фильтр журнала";
        var filterHint = new ToolTip();
        filterHint.SetToolTip(filters, filters.AccessibleName);
        filters.Disposed += (sender, args) => filterHint.Dispose();
        filters.Paint += (sender, args) => Theme.DrawFilterIcon(filters, args.Graphics, filter != 0);
        ConfigureFilterMenu(filters);
        tools.Controls.Add(filters, 1, 0);
        errorButton = Theme.ActionButton("К последней ошибке", () => SelectLine(lastError), 169);
        tools.Controls.Add(errorButton, 2, 0);
        Button results = Theme.ActionButton("Изображения…", () => { }, 136);
        results.AccessibleName = "Открыть папку с изображениями";
        var resultMenu = Theme.Menu();
        resultMenu.Items.Add("Из текста · txt2img", null, (sender, args) => openResults("txt2img"));
        resultMenu.Items.Add("Из изображения · img2img", null, (sender, args) => openResults("img2img"));
        resultMenu.Items.Add("Обработка · extras", null, (sender, args) => openResults("extras"));
        results.Click += (sender, args) => resultMenu.Show(results, new Point(0, results.Height));
        results.Disposed += (sender, args) => resultMenu.Dispose();
        tools.Controls.Add(results, 3, 0);
        var session = Theme.ActionButton("Сеанс…", () => { }, 111);
        Theme.AttachMenu(session, sessionMenu);
        tools.Controls.Add(session, 4, 0);
        Controls.Add(tools, 0, 0);

        diagnostic = new LinkLabel
        {
            Dock = DockStyle.Fill, Margin = new Padding(12, 0, 0, 2), AutoEllipsis = true,
            LinkColor = Theme.Warning, ActiveLinkColor = Theme.Text, VisitedLinkColor = Theme.Warning,
            TextAlign = ContentAlignment.MiddleLeft, AccessibleName = "Подсказка об ошибке, переход к строке журнала"
        };
        diagnostic.LinkClicked += (sender, args) => SelectLine(diagnosticLine);
        Controls.Add(diagnostic, 0, 1);

        output = new DarkRichTextBox
        {
            AccessibleName = "Вывод запуска Stable Diffusion", ReadOnly = true, Dock = DockStyle.Fill,
            BackColor = Theme.Background, ForeColor = Theme.Text, Font = Theme.Mono, DetectUrls = false,
            BorderStyle = BorderStyle.None, Margin = Padding.Empty, ScrollBars = RichTextBoxScrollBars.Vertical, HideSelection = false
        };
        var frame = Theme.Panel(1, 1, Theme.Background, new Padding(12, 10, 12, 10));
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.Controls.Add(new ScrollTextHost(output), 0, 0);
        Controls.Add(frame, 0, 2);

        var actions = Theme.Table(5, 1);
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        stop = Theme.ActionButton("Остановить", stopLaunch, 126);
        restart = Theme.ActionButton("Перезапустить", restartLaunch, 165, true);
        open = Theme.ActionButton("Открыть папку", openLog, 150);
        open.AccessibleName = "Открыть папку журнала";
        copy = Theme.ActionButton("Скопировать журнал", () => tryAction(() => Clipboard.SetText(output.Text)), 176);
        copy.Enabled = false;
        actions.Controls.Add(open, 1, 0);
        actions.Controls.Add(copy, 2, 0);
        actions.Controls.Add(stop, 3, 0);
        actions.Controls.Add(restart, 4, 0);
        Controls.Add(actions, 0, 3);
    }

    internal void OpenSearch(Form owner)
    {
        if (searchDialog == null)
        {
            searchDialog = new JournalSearch(owner, lastQuery, query => FindQuery(query, false));
            searchDialog.FormClosed += (sender, args) => searchDialog = null;
            searchDialog.Show(owner);
        }
        searchDialog.Activate();
        searchDialog.FocusQuery();
    }

    internal void CloseSearch()
    {
        searchDialog?.Close();
    }

    internal void FindNext()
    {
        if (searchDialog != null) searchDialog.FindNext();
        else if (lastQuery.Length > 0) FindQuery(lastQuery, true);
    }

    private string FindQuery(string query, bool focusLog)
    {
        query = query.Trim();
        if (query.Length == 0) return "Введите текст";
        string text = output.Text;
        int start = string.Equals(query, lastQuery, StringComparison.OrdinalIgnoreCase) && output.SelectionLength > 0
            ? output.SelectionStart + output.SelectionLength : 0;
        lastQuery = query;
        int match = text.IndexOf(query, Math.Min(start, text.Length), StringComparison.OrdinalIgnoreCase);
        if (match < 0 && start > 0) match = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (match < 0) return "Нет совпадений";
        SelectText(match, query.Length, focusLog);
        return "Найдено в журнале";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) CloseSearch();
        base.Dispose(disposing);
    }

    private void SelectLine(int start)
    {
        if (start < 0 || start >= output.TextLength) return;
        string text = output.Text;
        int end = text.IndexOf('\n', start);
        SelectText(start, (end < 0 ? text.Length : end) - start, true);
    }

    private void SelectText(int start, int count, bool focusLog)
    {
        if (focusLog) output.Focus();
        output.Select(start, count);
        output.ScrollToCaret();
    }

    internal void SetStatus(LaunchSession session)
    {
        string text = session.IsActive && !session.CanStop && session.Phase != LaunchPhase.Stopping
            ? session.Status + " Доступен просмотр журнала."
            : session.Status;
        if (session.Deferred != DeferredAction.None)
            text += session.Deferred == DeferredAction.Stop ? " · остановка после генерации" : " · перезапуск после генерации";
        launchState.Text = text;
        launchState.ForeColor = session.Phase == LaunchPhase.Failed ? Theme.Warning :
            session.Phase == LaunchPhase.Ready ? Theme.Accent : Theme.Muted;
        stop.Enabled = session.CanStop;
        restart.Text = session.Phase == LaunchPhase.Failed ? "Повторить запуск" : "Перезапустить";
        restart.Enabled = session.CanStop || (!session.IsActive && session.Phase != LaunchPhase.Idle);
        open.Enabled = File.Exists(session.LogPath);
        errorButton.Enabled = lastError >= 0;
    }

    internal string ReportLog()
    {
        return string.Join(Environment.NewLine, retained.Select(line => line.Text));
    }

    internal void Append(IList<LogLine> lines)
    {
        if (lines.Count == 0) return;
        LogLine previous = retained.Last?.Value;
        bool hadProgress = previous != null && previous.Progress != LogProgress.None;
        var updates = new List<LogLine>(lines.Count + 1);
        if (hadProgress) updates.Add(previous);

        // tqdm interleaves step and total counters, carriage returns and empty separator lines.
        // Keep the latest counter in place while preserving ordinary messages and the raw log file.
        foreach (LogLine line in lines)
        {
            int last = updates.Count - 1;
            LogLine tail = last >= 0 ? updates[last] : null;
            if (tail != null && tail.Progress != LogProgress.None)
            {
                if (string.IsNullOrWhiteSpace(line.Text)) continue;
                bool newRun = tail.Progress == line.Progress && tail.Percent == 100 && line.Percent < 100;
                if (line.Progress != LogProgress.None && !newRun)
                {
                    if (tail.Text != line.Text) updates[last] = line;
                    continue;
                }
            }
            updates.Add(line);
        }

        int replaceLength = 0;
        if (hadProgress)
        {
            if (updates[0] == previous) updates.RemoveAt(0);
            else
            {
                retained.RemoveLast();
                retainedLength -= previous.Text.Length + 1;
                if (IsVisibleLine(previous)) replaceLength = previous.Text.Length + 1;
            }
        }
        foreach (LogLine line in updates)
        {
            retained.AddLast(line);
            retainedLength += line.Text.Length + 1;
        }
        while (retained.Count > 1 && retainedLength > DisplayLimit)
        {
            retainedLength -= retained.First.Value.Text.Length + 1;
            retained.RemoveFirst();
        }
        if (updates.Count > 0) AppendVisible(updates.Where(IsVisibleLine), replaceLength);
    }

    internal string[] AdvisorErrors()
    {
        string[] lines = retained.Reverse().Where(line => line.Error && !line.Text.StartsWith("[Лаунчер]", StringComparison.Ordinal))
            .Select(line => line.Text).Distinct().Take(50).ToArray();
        return lines.Where(line => LaunchDiagnostics.Classify(line) != LaunchIssue.Unknown)
            .GroupBy(LaunchDiagnostics.Classify).Select(group => group.First())
            .Concat(lines.Where(line => LaunchDiagnostics.Classify(line) == LaunchIssue.Unknown).Take(2)).Take(10).ToArray();
    }

    internal string AdvisorAttention()
    {
        return retained.Reverse().Select(line => AdvisorSession.AttentionFromLog(line.Text)).FirstOrDefault(name => name != null);
    }

    private void ConfigureFilterMenu(Button button)
    {
        var menu = Theme.Menu();
        string[] labels = { "Все сообщения", "Ошибки", "Предупреждения" };
        for (int i = 0; i < labels.Length; i++)
        {
            int choice = i;
            var item = new ToolStripMenuItem(labels[i]);
            item.Click += (sender, args) => { SetFilter(choice); button.Invalidate(); };
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        var pause = new ToolStripMenuItem("Приостановить автопрокрутку") { CheckOnClick = true };
        pause.CheckedChanged += (sender, args) => pauseScroll = pause.Checked;
        menu.Items.Add(pause);
        menu.Opening += (sender, args) =>
        {
            for (int i = 0; i < labels.Length; i++) ((ToolStripMenuItem)menu.Items[i]).Checked = i == filter;
        };
        button.ContextMenuStrip = menu;
        button.Click += (sender, args) => menu.Show(button, new Point(0, button.Height));
        button.Disposed += (sender, args) => menu.Dispose();
    }

    private void SetFilter(int value)
    {
        if (value == filter) return;
        filter = value;
        output.Clear();
        copy.Enabled = false;
        lastError = diagnosticLine = -1;
        RowStyles[1].Height = 0;
        AppendVisible(retained.Where(IsVisibleLine));
    }

    private bool IsVisibleLine(LogLine line)
    {
        return filter == 0 || (filter == 1 ? line.Error : line.Warning);
    }

    private void AppendVisible(IEnumerable<LogLine> lines, int replaceLength = 0)
    {
        var buffer = new StringBuilder();
        var errors = new List<ErrorSpan>();
        int errorStart = -1;
        int textLength = output.TextLength;
        int appendAt = Math.Max(0, textLength - replaceLength);
        string diagnosticHint = null;
        foreach (LogLine line in lines)
        {
            if (line.Error)
            {
                if (errorStart < 0) errorStart = buffer.Length;
                lastError = appendAt + buffer.Length;
                string hint = LaunchDiagnostics.Describe(line.Text);
                if (hint != null)
                {
                    diagnosticLine = lastError;
                    diagnosticHint = hint;
                }
            }
            else if (errorStart >= 0)
            {
                errors.Add(new ErrorSpan { Start = errorStart, Length = buffer.Length - errorStart });
                errorStart = -1;
            }
            buffer.Append(line.Text.IndexOf('\r') >= 0 ? line.Text.Replace("\r\n", "\n").Replace('\r', '\n') : line.Text);
            buffer.Append('\n');
        }
        if (buffer.Length == 0) return;
        if (errorStart >= 0) errors.Add(new ErrorSpan { Start = errorStart, Length = buffer.Length - errorStart });

        int selectionStart = output.SelectionStart;
        int selectionLength = output.SelectionLength;
        bool follow = !pauseScroll && selectionLength == 0 &&
            (!output.Visible || textLength == 0 ||
            output.GetCharIndexFromPosition(new Point(1, output.ClientSize.Height - 4)) >= textLength - 2);
        Point scroll = Point.Empty;
        if (!follow && output.IsHandleCreated) GetSetScrollPosition(output.Handle, 0x04dd, IntPtr.Zero, ref scroll);

        IntPtr window = output.Visible && output.IsHandleCreated ? output.Handle : IntPtr.Zero;
        if (window != IntPtr.Zero) SendMessage(window, 0x000b, IntPtr.Zero, IntPtr.Zero); // WM_SETREDRAW
        try
        {
            output.Select(appendAt, textLength - appendAt);
            output.SelectionColor = Theme.Text;
            output.SelectedText = buffer.ToString();
            foreach (ErrorSpan span in errors)
            {
                output.Select(appendAt + span.Start, span.Length);
                output.SelectionColor = Theme.Warning;
            }

            int removed = Math.Max(0, output.TextLength - DisplayLimit);
            if (removed > 0)
            {
                output.Select(0, removed);
                output.SelectedText = "";
                lastError = Math.Max(-1, lastError - removed);
                diagnosticLine = Math.Max(-1, diagnosticLine - removed);
            }
            if (diagnosticHint != null && diagnosticLine >= 0) diagnostic.Text = diagnosticHint;
            int height = diagnosticLine >= 0 ? 32 : 0;
            if (RowStyles[1].Height != height) RowStyles[1].Height = height;

            if (follow)
            {
                output.Select(output.TextLength, 0);
                output.ScrollToCaret();
            }
            else
            {
                int start = Math.Min(output.TextLength, Math.Max(0, selectionStart - removed));
                output.Select(start, Math.Min(selectionLength, output.TextLength - start));
                if (output.IsHandleCreated) GetSetScrollPosition(output.Handle, 0x04de, IntPtr.Zero, ref scroll);
            }
        }
        finally
        {
            if (window != IntPtr.Zero)
            {
                SendMessage(window, 0x000b, new IntPtr(1), IntPtr.Zero);
                RedrawWindow(window, IntPtr.Zero, IntPtr.Zero, 0x0401); // RDW_FRAME | RDW_INVALIDATE
            }
        }
        copy.Enabled = output.TextLength > 0;
    }
}
