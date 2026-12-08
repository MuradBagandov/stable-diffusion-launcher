using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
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
    private const int DisplayTrimTarget = 320 * 1024;
    private static readonly Color ConsoleBackground = Color.FromArgb(17, 20, 26);
    private static readonly Color ErrorColor = Color.FromArgb(255, 130, 144);
    private static readonly Color InfoColor = Color.FromArgb(141, 183, 233);
    private readonly RichTextBox output;
    private readonly TextBox searchInput;
    private readonly ComboBox levels;
    private readonly TableLayoutPanel consoleLayout;
    private readonly Label launchState, visibleCount, searchStatus;
    private readonly Label sessionNumber, messageCount, warningCount, errorCount;
    private readonly Button restart, stop, copy, open, errorButton, clear;
    private readonly LinkLabel diagnostic;
    private readonly LinkedList<LogLine> retained = new LinkedList<LogLine>();
    private int retainedLength, hiddenCount, warnings, failures, displayedLines;
    private bool pauseScroll;
    private string lastQuery = "";
    private int lastError = -1, diagnosticLine = -1;

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr parameter, IntPtr data);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr ReadPoint(IntPtr window, int message, ref Point point, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr window, IntPtr rectangle, IntPtr region, uint flags);

    internal LaunchJournal(Action stopLaunch, Action restartLaunch, Action<Action> tryAction, Action openLog,
        Action<string> openResults, Action<ContextMenuStrip> sessionMenu)
    {
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = Theme.Background;
        ColumnCount = 1;
        RowCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        var actionHints = new ToolTip();
        var searchTimer = new Timer { Interval = 180 };
        Disposed += (sender, args) => { actionHints.Dispose(); searchTimer.Dispose(); };

        var summary = Theme.Table(4, 1);
        summary.Margin = new Padding(0, 0, 0, 9);
        summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        sessionNumber = AddMetric(summary, 0, "Сеанс", Theme.Text, "—");
        messageCount = AddMetric(summary, 1, "Сообщения", Theme.Text, "0");
        warningCount = AddMetric(summary, 2, "Предупреждения", Theme.Warning, "0");
        errorCount = AddMetric(summary, 3, "Ошибки", ErrorColor, "0");
        Controls.Add(summary, 0, 0);

        consoleLayout = new JournalCard(1, 4, Theme.Surface, new Padding(12, 8, 12, 3));
        consoleLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        consoleLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        consoleLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        consoleLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        consoleLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        Controls.Add(consoleLayout, 0, 1);

        var head = Theme.Table(5, 2);
        head.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        head.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 194));
        head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 2; i < 5; i++) head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        consoleLayout.Controls.Add(head, 0, 0);

        searchInput = new DarkTextBox { AccessibleName = "Поиск по консоли", BackColor = ConsoleBackground, ForeColor = Theme.Text };
        var placeholder = Theme.Label("Поиск по консоли…", Theme.Muted, 9);
        placeholder.BackColor = ConsoleBackground;
        placeholder.Cursor = Cursors.IBeam;
        placeholder.Click += (sender, args) => searchInput.Focus();
        searchInput.TextChanged += (sender, args) =>
        {
            placeholder.Visible = searchInput.TextLength == 0;
            searchStatus.Text = "";
            searchTimer.Stop();
            if (searchInput.TextLength > 0) searchTimer.Start();
            else lastQuery = "";
        };
        searchInput.KeyDown += (sender, args) =>
        {
            if (args.KeyCode != Keys.Enter && args.KeyCode != Keys.Escape) return;
            searchTimer.Stop();
            if (args.KeyCode == Keys.Escape) searchInput.Clear();
            else FindNext();
            args.SuppressKeyPress = true;
        };
        searchTimer.Tick += (sender, args) =>
        {
            searchTimer.Stop();
            if (Visible && searchInput.TextLength > 0 && lastQuery != searchInput.Text.Trim()) FindNext();
        };
        actionHints.SetToolTip(searchInput, "Ctrl+F · поиск по консоли   F3 · следующее совпадение");
        Control searchField = Theme.TextField(searchInput);
        searchField.BackColor = ConsoleBackground;
        searchField.Margin = new Padding(0, 2, 0, 3);
        searchField.Controls.Add(placeholder);
        placeholder.BringToFront();
        searchField.Layout += (sender, args) => placeholder.Location = new Point(searchInput.Left + 1,
            (searchField.Height - placeholder.Height) / 2);
        actionHints.SetToolTip(placeholder, "Ctrl+F · поиск по консоли");
        head.Controls.Add(searchField, 0, 0);
        searchStatus = StatusLabel(Theme.Muted);
        searchStatus.Margin = new Padding(8, 0, 4, 0);
        head.Controls.Add(searchStatus, 1, 0);
        levels = new DarkComboBox { AccessibleName = "Уровень сообщений", Width = 160, Margin = Padding.Empty,
            Anchor = AnchorStyles.Left };
        levels.Items.AddRange(new[] { "Все уровни", "Ошибки", "Предупреждения", "Информация" });
        levels.SelectedIndex = 0;
        levels.SelectedIndexChanged += (sender, args) => RebuildVisible();
        head.Controls.Add(levels, 0, 1);

        var follow = new JournalFollowSwitch { Checked = true };
        follow.CheckedChanged += (sender, args) =>
        {
            pauseScroll = !follow.Checked;
            if (!pauseScroll) FollowJournal();
        };
        actionHints.SetToolTip(follow, "Включите, чтобы перейти к последней строке. Прокрутка вверх временно останавливает слежение.");
        head.Controls.Add(follow, 2, 0);
        head.SetRowSpan(follow, 2);

        copy = Theme.ToolbarIconButton("Скопировать журнал", () => tryAction(() => Clipboard.SetText(output.Text)), actionHints, DrawCopyIcon);
        clear = Theme.ToolbarIconButton("Очистить окно журнала", ClearView, actionHints, DrawClearIcon);
        copy.Size = clear.Size = new Size(31, 31);
        actionHints.SetToolTip(clear, "Очистить окно журнала · файл журнала сохраняется");
        copy.Enabled = clear.Enabled = false;
        head.Controls.Add(copy, 3, 0);
        head.Controls.Add(clear, 4, 0);
        head.SetRowSpan(copy, 2);
        head.SetRowSpan(clear, 2);

        diagnostic = new LinkLabel
        {
            Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 2), AutoEllipsis = true,
            LinkColor = Theme.Warning, ActiveLinkColor = Theme.Text, VisitedLinkColor = Theme.Warning,
            TextAlign = ContentAlignment.MiddleLeft, AccessibleName = "Подсказка об ошибке, переход к строке журнала"
        };
        diagnostic.LinkClicked += (sender, args) => SelectLine(diagnosticLine);
        consoleLayout.Controls.Add(diagnostic, 0, 1);

        output = new DarkRichTextBox
        {
            AccessibleName = "Вывод запуска Stable Diffusion", ReadOnly = true, Dock = DockStyle.Fill,
            BackColor = ConsoleBackground, ForeColor = Theme.Text, Font = Theme.Mono, DetectUrls = false,
            BorderStyle = BorderStyle.None, Margin = Padding.Empty, ScrollBars = RichTextBoxScrollBars.Vertical, HideSelection = false
        };
        var frame = new JournalCard(1, 1, ConsoleBackground, new Padding(10, 8, 5, 6), 6);
        frame.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.Controls.Add(new ScrollTextHost(output), 0, 0);
        consoleLayout.Controls.Add(frame, 0, 2);

        var footer = Theme.Table(2, 1);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 182));
        launchState = StatusLabel(Theme.Muted);
        launchState.AccessibleName = "Состояние потока";
        visibleCount = StatusLabel(Theme.Muted);
        visibleCount.TextAlign = ContentAlignment.MiddleRight;
        footer.Controls.Add(launchState, 0, 0);
        footer.Controls.Add(visibleCount, 1, 0);
        consoleLayout.Controls.Add(footer, 0, 3);

        var actions = Theme.Table(7, 1);
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < 7; i++) actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        errorButton = Theme.ToolbarIconButton("К последней ошибке", () => SelectLine(lastError), actionHints, DrawErrorIcon);
        errorButton.Enabled = false;
        Button results = Theme.ToolbarIconButton("Открыть папку с изображениями", () => { }, actionHints, Theme.DrawImageIcon);
        Theme.AttachMenu(results, menu =>
        {
            menu.Items.Add("Из текста · txt2img", null, (sender, args) => openResults("txt2img"));
            menu.Items.Add("Из изображения · img2img", null, (sender, args) => openResults("img2img"));
            menu.Items.Add("Обработка · extras", null, (sender, args) => openResults("extras"));
        });
        var session = Theme.ToolbarIconButton("Сеанс…", () => { }, actionHints, Theme.DrawSessionsIcon);
        Theme.AttachMenu(session, sessionMenu);
        stop = Theme.ActionButton("Остановить", stopLaunch, 126);
        restart = Theme.ActionButton("Перезапустить", restartLaunch, 165, true);
        open = Theme.ToolbarIconButton("Открыть папку журнала", openLog, actionHints, Theme.DrawFolderIcon);
        actions.Controls.Add(errorButton, 1, 0);
        actions.Controls.Add(results, 2, 0);
        actions.Controls.Add(session, 3, 0);
        actions.Controls.Add(open, 4, 0);
        actions.Controls.Add(stop, 5, 0);
        actions.Controls.Add(restart, 6, 0);
        Controls.Add(actions, 0, 2);
        UpdateCounts();
    }

    private static Label AddMetric(TableLayoutPanel summary, int column, string caption, Color color, string initial)
    {
        var card = new JournalCard(1, 2, Theme.Surface, new Padding(11, 6, 8, 5))
        {
            Margin = new Padding(0, 0, column < 3 ? 9 : 0, 0)
        };
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var title = StatusLabel(Theme.Muted, 8);
        title.Text = caption;
        var value = StatusLabel(color, 15, FontStyle.Bold);
        value.Text = initial;
        value.AccessibleName = caption;
        card.Controls.Add(title, 0, 0);
        card.Controls.Add(value, 0, 1);
        summary.Controls.Add(card, column, 0);
        return value;
    }

    private static Label StatusLabel(Color color, float size = 9, FontStyle style = FontStyle.Regular)
    {
        var label = Theme.Label("", color, size, style);
        label.AutoSize = false;
        label.AutoEllipsis = true;
        label.Dock = DockStyle.Fill;
        label.TextAlign = ContentAlignment.MiddleLeft;
        return label;
    }

    private static void DrawErrorIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawPolygon(pen, new[] { new Point(0, -8), new Point(9, 7), new Point(-9, 7) });
        graphics.DrawLine(pen, 0, -3, 0, 1);
        graphics.DrawLine(pen, 0, 4, 0.1f, 4);
    }

    private static void DrawCopyIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawRectangle(pen, -4, -4, 12, 12);
        graphics.DrawLines(pen, new[]
        {
            new Point(-8, 4), new Point(-8, -8), new Point(4, -8), new Point(4, -6)
        });
    }

    private static void DrawClearIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawLine(pen, -8, -5, 8, -5);
        graphics.DrawLines(pen, new[] { new Point(-6, -5), new Point(-5, 8), new Point(5, 8), new Point(6, -5) });
        graphics.DrawLine(pen, -3, -8, 3, -8);
        graphics.DrawLine(pen, -2, -2, -2, 4);
        graphics.DrawLine(pen, 2, -2, 2, 4);
    }

    internal void FocusSearch()
    {
        searchInput.Focus();
        searchInput.SelectAll();
    }

    internal void FindNext()
    {
        if (searchInput.TextLength == 0) { FocusSearch(); return; }
        searchStatus.Text = FindQuery(searchInput.Text, !searchInput.Focused);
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
        sessionNumber.Text = session.Number > 0 ? "#" + session.Number.ToString("0000") : "Прежний";
        launchState.Text = (session.Phase == LaunchPhase.Ready ? "●  Поток подключён · " : "") + text;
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
        return string.Join(Environment.NewLine, retained.Select(line => line.Prefix + line.Text));
    }

    internal void Append(IList<LogLine> lines)
    {
        if (lines.Count == 0) return;
        LogLine previous = retained.Count > hiddenCount ? retained.Last?.Value : null;
        bool hadProgress = previous != null && previous.Progress != LogProgress.None;
        var updates = new List<LogLine>(lines.Count + 1);
        if (hadProgress) updates.Add(previous);

        // tqdm interleaves step and total counters, carriage returns and empty separator lines.
        // Keep the latest counter in place, including when reading logs written by older workers.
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
                retainedLength -= previous.DisplayLength;
                if (IsVisibleLine(previous)) replaceLength = previous.DisplayLength;
            }
        }
        int oldRecords = retained.Count;
        foreach (LogLine line in updates)
        {
            retained.AddLast(line);
            retainedLength += line.DisplayLength;
            if (line.Error) failures++;
            if (line.Warning) warnings++;
        }
        int removedLength = 0, removedRecords = 0, skippedUpdates = 0;
        if (retainedLength > DisplayLimit)
        {
            while (retained.Count > 1 && retainedLength > DisplayTrimTarget)
            {
                LogLine oldest = retained.First.Value;
                retainedLength -= oldest.DisplayLength;
                retained.RemoveFirst();
                if (oldest.Error) failures--;
                if (oldest.Warning) warnings--;
                if (oldRecords > 0)
                {
                    oldRecords--;
                    if (hiddenCount > 0) hiddenCount--;
                    else if (IsVisibleLine(oldest))
                    {
                        removedLength += oldest.DisplayLength;
                        removedRecords++;
                    }
                }
                else skippedUpdates++;
            }
        }
        AppendVisible(updates.Skip(skippedUpdates).Where(IsVisibleLine), replaceLength, removedLength, removedRecords);
        UpdateCounts();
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

    private void ClearView()
    {
        hiddenCount = retained.Count;
        RebuildVisible();
    }

    private void RebuildVisible()
    {
        output.Clear();
        displayedLines = 0;
        lastError = diagnosticLine = -1;
        lastQuery = "";
        searchStatus.Text = "";
        consoleLayout.RowStyles[1].Height = 0;
        AppendVisible(retained.Skip(hiddenCount).Where(IsVisibleLine));
        UpdateCounts();
    }

    private bool IsVisibleLine(LogLine line)
    {
        switch (levels.SelectedIndex)
        {
            case 1: return line.Error;
            case 2: return line.Warning;
            case 3: return !line.Error && !line.Warning;
            default: return true;
        }
    }

    private void UpdateCounts()
    {
        messageCount.Text = retained.Count.ToString("N0");
        warningCount.Text = warnings.ToString("N0");
        errorCount.Text = failures.ToString("N0");
        visibleCount.Text = displayedLines.ToString("N0") + " из " + retained.Count.ToString("N0") + " строк";
        copy.Enabled = displayedLines != 0;
        clear.Enabled = hiddenCount < retained.Count;
        errorButton.Enabled = lastError >= 0;
    }

    private void FollowJournal()
    {
        output.Select(output.TextLength, 0);
        if (output.IsHandleCreated) SendMessage(output.Handle, 0x0115, new IntPtr(7), IntPtr.Zero); // WM_VSCROLL, SB_BOTTOM
    }

    private int CharacterY(int index)
    {
        var point = Point.Empty;
        ReadPoint(output.Handle, 0x00d6, ref point, new IntPtr(index)); // EM_POSFROMCHAR (POINTL)
        return point.Y;
    }

    private static void AppendRtfText(StringBuilder rtf, string text)
    {
        foreach (char character in text)
        {
            switch (character)
            {
                case '\\': case '{': case '}':
                    rtf.Append('\\').Append(character);
                    break;
                case '\n':
                    rtf.Append(@"\par ");
                    break;
                case '\t':
                    rtf.Append(@"\tab ");
                    break;
                default:
                    if (character >= ' ' && character <= '~') rtf.Append(character);
                    else rtf.Append(@"\u").Append(((short)character).ToString(CultureInfo.InvariantCulture)).Append('?');
                    break;
            }
        }
    }

    private static string RtfColor(Color color)
    {
        return @"\red" + color.R + @"\green" + color.G + @"\blue" + color.B + ";";
    }

    private void AppendVisible(IEnumerable<LogLine> lines, int replaceLength = 0, int removed = 0, int removedRecords = 0)
    {
        var buffer = new StringBuilder(@"{\rtf1\ansi\uc1{\fonttbl{\f0 Consolas;}}{\colortbl;");
        buffer.Append(RtfColor(Theme.Text)).Append(RtfColor(Theme.Muted)).Append(RtfColor(InfoColor))
            .Append(RtfColor(Theme.Warning)).Append(RtfColor(ErrorColor)).Append(@"}\f0\fs")
            .Append((int)(output.Font.SizeInPoints * 2)).Append(' ');
        int textLength = output.TextLength;
        int appendAt = Math.Max(0, textLength - replaceLength);
        int characters = 0, addedRecords = 0;
        string diagnosticHint = null;
        foreach (LogLine line in lines)
        {
            if (line.Error)
            {
                lastError = appendAt + characters;
                string hint = LaunchDiagnostics.Describe(line.Text);
                if (hint != null)
                {
                    diagnosticLine = lastError;
                    diagnosticHint = hint;
                }
            }

            buffer.Append(@"\cf2 ");
            AppendRtfText(buffer, line.Prefix.Substring(0, 11)); // Timestamp and following space.
            buffer.Append(line.Error ? @"\cf5 " : line.Warning ? @"\cf4 " : @"\cf3 ");
            AppendRtfText(buffer, line.Prefix.Substring(11));
            buffer.Append(@"\cf1 ");
            AppendRtfText(buffer, line.Text);
            buffer.Append(@"\par ");
            characters += line.DisplayLength;
            addedRecords++;
        }
        if (addedRecords == 0 && removed == 0 && replaceLength == 0) return;
        buffer.Append('}');

        int selectionStart = output.SelectionStart;
        int selectionLength = output.SelectionLength;
        bool atEnd = true;
        int scrollY = output.IsHandleCreated ? NativeScroll.VerticalPosition(output.Handle, out atEnd) : 0;
        bool follow = !pauseScroll && selectionLength == 0 && (textLength == 0 || atEnd);
        int anchor = 0, anchorY = 0;
        if (!follow && output.IsHandleCreated && removed > 0)
        {
            int first = SendMessage(output.Handle, 0x00ce, IntPtr.Zero, IntPtr.Zero).ToInt32(); // EM_GETFIRSTVISIBLELINE
            anchor = Math.Max(0, output.GetFirstCharIndexFromLine(first));
            anchorY = CharacterY(anchor);
        }

        IntPtr window = output.Visible && output.IsHandleCreated ? output.Handle : IntPtr.Zero;
        if (window != IntPtr.Zero) SendMessage(window, 0x000b, IntPtr.Zero, IntPtr.Zero); // WM_SETREDRAW
        try
        {
            if (addedRecords > 0 || replaceLength > 0)
            {
                output.Select(appendAt, textLength - appendAt);
                if (addedRecords > 0) output.SelectedRtf = buffer.ToString();
                else output.SelectedText = "";
            }
            if (removed > 0)
            {
                output.Select(0, Math.Min(removed, output.TextLength));
                output.SelectedText = "";
                lastError = Math.Max(-1, lastError - removed);
                diagnosticLine = Math.Max(-1, diagnosticLine - removed);
            }
            displayedLines += addedRecords - removedRecords - (replaceLength > 0 ? 1 : 0);
            if (diagnosticHint != null && diagnosticLine >= 0) diagnostic.Text = diagnosticHint;
            int height = diagnosticLine >= 0 ? 28 : 0;
            if (consoleLayout.RowStyles[1].Height != height) consoleLayout.RowStyles[1].Height = height;

            if (follow) FollowJournal();
            else
            {
                int start = Math.Min(output.TextLength, Math.Max(0, selectionStart - removed));
                int end = Math.Min(output.TextLength, Math.Max(start, selectionStart + selectionLength - removed));
                output.Select(start, end - start);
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
        if (!follow && output.IsHandleCreated)
        {
            if (removed == 0 && scrollY <= ushort.MaxValue)
            {
                int thumb = unchecked((scrollY << 16) | 4); // SB_THUMBPOSITION uses the native scrollbar range.
                SendMessage(output.Handle, 0x0115, new IntPtr(thumb), IntPtr.Zero);
            }
            else
            {
                if (removed > 0)
                {
                    // RichEdit may scale its scrollbar range for long documents. Measure the new anchor in pixels.
                    var top = Point.Empty;
                    NativeScroll.SendPoint(output.Handle, 0x04de, IntPtr.Zero, ref top);
                    scrollY = anchor < removed ? 0 : CharacterY(Math.Min(output.TextLength, anchor - removed)) - anchorY;
                }
                var scroll = new Point(0, Math.Max(0, scrollY));
                NativeScroll.SendPoint(output.Handle, 0x04de, IntPtr.Zero, ref scroll); // EM_SETSCROLLPOS
            }
        }
    }
}

internal sealed class JournalCard : TableLayoutPanel
{
    private readonly int corner;

    internal JournalCard(int columns, int rows, Color fill, Padding padding, int corner = 9)
    {
        this.corner = corner;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        Padding = padding;
        ColumnCount = columns;
        RowCount = rows;
        BackColor = fill;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Background);
        int diameter = Math.Min(corner * 2 * DeviceDpi / 96, Math.Min(Width - 1, Height - 1));
        if (diameter < 2) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int right = Width - 1 - diameter, bottom = Height - 1 - diameter;
        using (var path = new GraphicsPath())
        using (var fill = new SolidBrush(BackColor))
        using (var stroke = new Pen(Theme.Border))
        {
            path.AddArc(0, 0, diameter, diameter, 180, 90);
            path.AddArc(right, 0, diameter, diameter, 270, 90);
            path.AddArc(right, bottom, diameter, diameter, 0, 90);
            path.AddArc(0, bottom, diameter, diameter, 90, 90);
            path.CloseFigure();
            e.Graphics.FillPath(fill, path);
            e.Graphics.DrawPath(stroke, path);
        }
    }
}

internal sealed class JournalFollowSwitch : CheckBox
{
    internal JournalFollowSwitch()
    {
        Text = "Автопрокрутка";
        AccessibleName = Text;
        Size = new Size(125, 31);
        Margin = new Padding(0, 0, 4, 0);
        Anchor = AnchorStyles.Right;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        CheckedChanged += (sender, args) => Invalidate();
        GotFocus += (sender, args) => Invalidate();
        LostFocus += (sender, args) => Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent.BackColor);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        var textBounds = new Rectangle(2, 0, Math.Max(0, Width - 40 * DeviceDpi / 96), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, Theme.Muted,
            TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        int diameter = 16 * DeviceDpi / 96;
        int left = Width - 35 * DeviceDpi / 96, right = Width - diameter - 3;
        int top = (Height - diameter) / 2;
        using (var pill = new GraphicsPath())
        using (var track = new SolidBrush(Checked ? Color.FromArgb(50, 88, 59) : Theme.Border))
        using (var knob = new SolidBrush(Checked ? Color.FromArgb(171, 230, 129) : Theme.Muted))
        {
            pill.AddArc(left, top, diameter, diameter, 90, 180);
            pill.AddArc(right, top, diameter, diameter, 270, 180);
            pill.CloseFigure();
            e.Graphics.FillPath(track, pill);
            e.Graphics.FillEllipse(knob, (Checked ? right : left) + 2, top + 2, diameter - 4, diameter - 4);
        }
    }
}
