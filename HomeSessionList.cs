using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class HomeSessionList : Panel
{
    private HomeSessionRow[] rows = new HomeSessionRow[0];
    internal event Action<LaunchSession> SessionSelected;
    internal event Action<LaunchSession> AddressClicked;

    internal HomeSessionList()
    {
        Dock = DockStyle.Top;
        Height = 0;
        Margin = Padding.Empty;
        AccessibleName = "Сеансы Stable Diffusion на главной";
        DoubleBuffered = true;
    }

    internal void UpdateSessions(LaunchSession[] sessions, LaunchSession selected, LaunchSession copied)
    {
        SuspendLayout();
        try
        {
            if (!rows.Select(row => row.Session).SequenceEqual(sessions))
            {
                foreach (HomeSessionRow row in rows) row.Dispose();
                rows = sessions.Select(session => new HomeSessionRow(session,
                    () => SessionSelected?.Invoke(session), () => AddressClicked?.Invoke(session))).ToArray();
                Controls.AddRange(rows);
            }

            int top = rows.Length == 0 ? 0 : LogicalToDeviceUnits(16);
            foreach (HomeSessionRow row in rows)
            {
                row.UpdateSession(row.Session == selected, row.Session == copied);
                row.SetBounds(0, top, ClientSize.Width, row.Height);
                top += row.Height;
            }
            Height = top;
        }
        finally { ResumeLayout(); }
    }

    private sealed class HomeSessionRow : TableLayoutPanel
    {
        private static readonly Font HeadingFont = new Font("Segoe UI", 10, FontStyle.Bold);
        private static readonly Font StatusFont = new Font("Segoe UI", 9.5f);
        private const int HeaderHeight = 24;
        private const int StatusHeight = 23;
        private const int ProgressHeight = 7;
        private const int RowGap = 10;
        private readonly ToolTip hints = new ToolTip();
        private readonly LinkLabel headline, address;
        private readonly Label status;
        private readonly ProgressScale scale;
        private bool selected;
        internal LaunchSession Session { get; }

        internal HomeSessionRow(LaunchSession session, Action select, Action copy)
        {
            Session = session;
            Tag = session;
            DoubleBuffered = true;
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Margin = Padding.Empty;
            Padding = new Padding(0, 0, 0, RowGap);
            ColumnCount = 2;
            RowCount = 3;
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
            RowStyles.Add(new RowStyle(SizeType.Absolute, HeaderHeight));
            RowStyles.Add(new RowStyle(SizeType.Absolute, StatusHeight));
            RowStyles.Add(new RowStyle(SizeType.Absolute, ProgressHeight));
            Click += (sender, args) => select();

            headline = CreateLink(ContentAlignment.MiddleLeft, Theme.Text);
            headline.Font = HeadingFont;
            headline.LinkClicked += (sender, args) => select();
            Controls.Add(headline, 0, 0);
            address = CreateLink(ContentAlignment.MiddleRight, Theme.Accent);
            address.LinkClicked += (sender, args) =>
            {
                select();
                copy();
            };
            Controls.Add(address, 1, 0);

            status = new Label
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Muted, Font = StatusFont
            };
            status.Click += (sender, args) => select();
            Controls.Add(status, 0, 1);
            SetColumnSpan(status, 2);

            scale = new ProgressScale
            {
                Dock = DockStyle.Fill, Margin = new Padding(0, 2, 0, 1), Style = ProgressBarStyle.Continuous,
                AccessibleName = "Прогресс генерации", Visible = false
            };
            scale.Click += (sender, args) => select();
            Controls.Add(scale, 0, 2);
            SetColumnSpan(scale, 2);
        }

        private static LinkLabel CreateLink(ContentAlignment alignment, Color color)
        {
            return new LinkLabel
            {
                Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = alignment, AutoEllipsis = true,
                LinkColor = color, ActiveLinkColor = Theme.Text, LinkBehavior = LinkBehavior.NeverUnderline,
                UseMnemonic = false, Cursor = Cursors.Hand
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) hints.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs paint)
        {
            base.OnPaint(paint);
            if (!selected) return;
            using (var marker = new SolidBrush(Theme.Accent))
                paint.Graphics.FillRectangle(marker, 0, LogicalToDeviceUnits(3), LogicalToDeviceUnits(2),
                    LogicalToDeviceUnits(HeaderHeight + StatusHeight - 6));
        }

        internal void UpdateSession(bool selected, bool copied)
        {
            if (this.selected != selected)
            {
                this.selected = selected;
                Invalidate();
            }
            headline.Text = "Сеанс " + Session.Number;
            headline.LinkColor = selected ? Theme.Accent : Theme.Text;
            headline.AccessibleDescription = selected ? "Выбран для управления" : "Выбрать для управления";

            GenerationReading generation = Session.Generation;
            bool generating = Session.Phase == LaunchPhase.Ready && generation?.Busy == true;
            string statusText = StatusText(Session);
            if (generating && !string.IsNullOrEmpty(generation.Details))
                statusText += " · " + generation.Details;
            status.Text = statusText;
            SetHint(status, statusText);
            string hint = headline.Text + " · " + statusText;
            if (!string.IsNullOrEmpty(Session.Name)) hint += "\n" + Session.Name;
            if (Session.Phase == LaunchPhase.Ready && !Session.UsesGenerationApi)
                hint += "\nДля отображения прогресса и отложенной остановки запустите сеанс с --api.";
            SetHint(headline, hint);

            string url = Session.Address?.AbsoluteUri;
            address.Text = copied ? "Адрес скопирован" : url ?? "";
            address.Visible = url != null;
            SetHint(address, url == null ? "" : "Скопировать адрес · " + url);

            scale.UpdateFraction(generating ? generation.Fraction : 0);
            scale.AccessibleDescription = statusText;
            scale.Visible = generating;

            int headerHeight = LogicalToDeviceUnits(HeaderHeight);
            int statusHeight = LogicalToDeviceUnits(StatusHeight);
            int progressHeight = LogicalToDeviceUnits(ProgressHeight);
            int rowGap = LogicalToDeviceUnits(RowGap);
            int inset = LogicalToDeviceUnits(9);
            int statusInset = LogicalToDeviceUnits(4);
            headline.Margin = new Padding(inset, 0, 0, 0);
            address.Margin = new Padding(0, 0, inset, 0);
            status.Margin = new Padding(statusInset, 0, statusInset, 0);
            Padding = new Padding(0, 0, 0, rowGap);
            ColumnStyles[1].Width = LogicalToDeviceUnits(184) + inset;
            RowStyles[0].Height = headerHeight;
            RowStyles[1].Height = statusHeight;
            RowStyles[2].Height = progressHeight;
            Height = headerHeight + statusHeight + progressHeight + rowGap;
        }

        private void SetHint(Control control, string text)
        {
            if (hints.GetToolTip(control) != text) hints.SetToolTip(control, text);
        }

        private static string StatusText(LaunchSession session)
        {
            if (session.RecoveryDue.HasValue) return "Восстанавливается…";
            if (session.Phase != LaunchPhase.Ready) return session.Status;
            string generation = session.Generation?.Busy == true
                ? "Генерация " + session.Generation.Fraction.ToString("0%", CultureInfo.CurrentCulture) : null;
            if (session.Deferred != DeferredAction.None)
            {
                bool stopping = session.Deferred == DeferredAction.Stop;
                return generation == null ? (stopping ? "Остановка запланирована" : "Перезапуск запланирован") :
                    generation + (stopping ? " · затем остановка" : " · затем перезапуск");
            }
            if (!session.UsesGenerationApi) return "Готов к работе · без API";
            return generation ?? session.Generation?.Text ?? "Готов к работе";
        }
    }
}
