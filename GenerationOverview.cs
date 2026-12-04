using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class ProgressScale : ProgressBar
{
    internal ProgressScale()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Maximum = 1000;
    }

    internal void UpdateFraction(double fraction)
    {
        int value = (int)Math.Round(fraction * Maximum);
        if (Value == value) return;
        Value = value;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs paint)
    {
        if (Width < 3 || Height < 3) return;
        using (var track = new SolidBrush(Theme.Border)) paint.Graphics.FillRectangle(track, ClientRectangle);
        using (var fill = new SolidBrush(Theme.Accent))
        {
            int width = (int)Math.Round((Width - 2) * (Value / (double)Maximum));
            if (width > 0) paint.Graphics.FillRectangle(fill, 1, 1, width, Height - 2);
        }
    }
}

internal sealed class GenerationOverview : TableLayoutPanel
{
    private readonly Label status;
    private readonly ProgressScale scale;
    private readonly Button cancel;

    internal GenerationOverview(Action interrupt)
    {
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 8, 0, 0);
        Padding = new Padding(12, 5, 12, 5);
        BackColor = Theme.Surface;
        ColumnCount = 3;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 48));
        RowStyles.Add(new RowStyle(SizeType.Percent, 52));

        Label title = Theme.Label("Прогресс генерации", Theme.Text, 11, FontStyle.Bold);
        title.Anchor = AnchorStyles.Left;
        Controls.Add(title, 0, 0);
        status = Theme.Label("Запустите сеанс Stable Diffusion", Theme.Muted);
        status.Dock = DockStyle.Fill;
        status.AutoSize = false;
        status.AutoEllipsis = true;
        status.TextAlign = ContentAlignment.MiddleRight;
        Controls.Add(status, 1, 0);
        cancel = Theme.ActionButton("Отменить генерацию", interrupt, 179);
        Theme.UseMutedDisabledText(cancel);
        cancel.Height = 34;
        Controls.Add(cancel, 2, 0);
        SetRowSpan(cancel, 2);

        scale = new ProgressScale
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty,
            Height = 14, Style = ProgressBarStyle.Continuous,
            AccessibleName = "Шкала прогресса генерации"
        };
        Controls.Add(scale, 0, 1);
        SetColumnSpan(scale, 2);
    }

    internal void UpdateSession(LaunchSession session, bool allowInterrupt)
    {
        GenerationReading reading = session?.Phase == LaunchPhase.Ready ? session.Generation : null;
        string text = "Запустите сеанс Stable Diffusion";
        if (session != null)
        {
            if (session.Phase != LaunchPhase.Ready) text = session.Status;
            else if (!session.UsesGenerationApi) text = "Для показа прогресса включите --api";
            else text = reading?.Text ?? "Чтение прогресса…";
        }
        status.Text = text;
        status.ForeColor = reading?.Fraction > 0 ? Theme.Accent : Theme.Muted;
        cancel.Enabled = allowInterrupt;
        scale.UpdateFraction(reading?.Fraction ?? 0);
        scale.AccessibleDescription = text;
    }
}
