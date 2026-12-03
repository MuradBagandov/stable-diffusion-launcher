using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

internal sealed class ResourceHistory : Control
{
    private const int WindowSeconds = 300;
    private const double MiB = 1024d * 1024;
    internal static readonly Color VideoColor = Color.FromArgb(166, 162, 255);
    internal static readonly Color CpuColor = Color.FromArgb(255, 201, 121);
    internal static readonly Color GpuColor = Color.FromArgb(120, 194, 255);
    private readonly LauncherPreferences preferences;
    private readonly Dictionary<LaunchSession, List<Sample>> history = new Dictionary<LaunchSession, List<Sample>>();
    private LaunchSession selected;

    private sealed class Sample
    {
        internal DateTime Time;
        internal double? Ram, Vram, Cpu, Gpu;
    }

    internal ResourceHistory(LauncherPreferences preferences)
    {
        this.preferences = preferences;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Fill;
        BackColor = Theme.Background;
        AccessibleName = "График ОЗУ, видеопамяти, ЦП и GPU за последние пять минут";
        Margin = Padding.Empty;
    }

    internal void Record(IList<SessionReading> readings)
    {
        DateTime now = DateTime.UtcNow;
        foreach (LaunchSession session in history.Keys.Where(session => !session.IsActive).ToArray()) history.Remove(session);
        foreach (SessionReading item in readings)
        {
            if (!history.TryGetValue(item.Session, out List<Sample> samples))
            {
                samples = new List<Sample>();
                history.Add(item.Session, samples);
            }
            samples.RemoveAll(sample => (now - sample.Time).TotalSeconds > WindowSeconds);
            samples.Add(new Sample { Time = now, Ram = item.Ram, Vram = item.Vram, Cpu = item.Cpu, Gpu = item.Gpu });
        }
        Invalidate();
    }

    internal void SelectSession(LaunchSession session)
    {
        if (selected == session) return;
        selected = session;
        Invalidate();
    }

    internal double? PeakMemory(LaunchSession session, bool video)
    {
        return history.TryGetValue(session, out List<Sample> values) ? values.Max(sample => video ? sample.Vram : sample.Ram) : null;
    }

    protected override void OnPaint(PaintEventArgs paint)
    {
        base.OnPaint(paint);
        Graphics graphics = paint.Graphics;
        if (Width < 150 || Height < 65) return;
        bool showMemory = preferences.GraphRam || preferences.GraphVram;
        bool showPercent = preferences.GraphCpu || preferences.GraphGpu;
        if (!showMemory && !showPercent)
        {
            DrawLabel(graphics, "Включите показатели, которые хотите увидеть на графике.", ClientRectangle, Theme.Muted);
            return;
        }
        if (selected == null || !history.TryGetValue(selected, out List<Sample> values))
        {
            TextRenderer.DrawText(graphics, "Выберите активный сеанс для просмотра графика.", Font,
                new Rectangle(9, 0, Width - 18, Height), Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            return;
        }

        double? peakRam = preferences.GraphRam ? values.Max(sample => sample.Ram) : null;
        double? peakVram = preferences.GraphVram ? values.Max(sample => sample.Vram) : null;
        var legend = new Rectangle(0, 0, Width, 22);
        AddLegend(graphics, "Пики за 5 минут", ref legend, Theme.Muted);
        if (preferences.GraphRam) AddLegend(graphics, "ОЗУ  " + Format(peakRam), ref legend, Theme.Accent);
        if (preferences.GraphVram) AddLegend(graphics, "VRAM  " + Format(peakVram), ref legend, VideoColor);
        if (preferences.GraphCpu) AddLegend(graphics, "ЦП  " + FormatPercent(values.Max(sample => sample.Cpu)), ref legend, CpuColor);
        if (preferences.GraphGpu) AddLegend(graphics, "GPU  " + FormatPercent(values.Max(sample => sample.Gpu)), ref legend, GpuColor);

        double maximum = Math.Max(MiB, Math.Max(peakRam.GetValueOrDefault(), peakVram.GetValueOrDefault()));
        int left = showMemory ? TextRenderer.MeasureText(graphics, Format(maximum), Font).Width + 4 : 4;
        int right = showPercent ? TextRenderer.MeasureText(graphics, "100%", Font).Width + 4 : 4;
        if (Width <= left + right + 100) return;
        var plot = new Rectangle(left, 31, Width - left - right, Height - 51);
        using (var gridPen = new Pen(Theme.Border))
        {
            for (int i = 0; i <= 5; i++)
            {
                int x = plot.Left + plot.Width * i / 5;
                graphics.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
            }
            for (int i = 0; i <= 4; i++)
            {
                int y = plot.Top + plot.Height * i / 4;
                graphics.DrawLine(gridPen, plot.Left, y, plot.Right, y);
            }
        }
        if (showMemory)
        {
            DrawLabel(graphics, Format(maximum), new Rectangle(0, plot.Top - 9, left, 18), Theme.Muted);
            DrawLabel(graphics, "0", new Rectangle(0, plot.Bottom - 9, left, 18), Theme.Muted);
        }
        if (showPercent)
        {
            DrawLabel(graphics, "100%", new Rectangle(plot.Right + 4, plot.Top - 9, right, 18), Theme.Muted);
            DrawLabel(graphics, "0%", new Rectangle(plot.Right + 4, plot.Bottom - 9, right, 18), Theme.Muted);
        }
        DrawLabel(graphics, "5 мин назад", new Rectangle(plot.X, plot.Bottom, 132, 20), Theme.Muted);
        TextRenderer.DrawText(graphics, "Сейчас", Font, new Rectangle(plot.Right - 100, plot.Bottom, 100, 20), Theme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        DateTime now = DateTime.UtcNow;
        if (preferences.GraphRam) DrawSeries(graphics, plot, values, now, maximum, sample => sample.Ram, Theme.Accent);
        if (preferences.GraphVram) DrawSeries(graphics, plot, values, now, maximum, sample => sample.Vram, VideoColor);
        if (preferences.GraphCpu) DrawSeries(graphics, plot, values, now, 100, sample => sample.Cpu, CpuColor);
        if (preferences.GraphGpu) DrawSeries(graphics, plot, values, now, 100, sample => sample.Gpu, GpuColor);
    }

    private void AddLegend(Graphics graphics, string label, ref Rectangle bounds, Color color)
    {
        if (bounds.Width <= 0) return;
        DrawLabel(graphics, label, bounds, color);
        int width = TextRenderer.MeasureText(graphics, label, Font).Width + 16;
        bounds.X += width;
        bounds.Width -= width;
    }

    private void DrawLabel(Graphics graphics, string label, Rectangle bounds, Color color)
    {
        TextRenderer.DrawText(graphics, label, Font, bounds, color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    private static void DrawSeries(Graphics graphics, Rectangle plot, List<Sample> samples, DateTime now,
        double maximum, Func<Sample, double?> select, Color color)
    {
        PointF? previous = null;
        using (var pen = new Pen(color, 2))
        {
            foreach (Sample sample in samples)
            {
                double? value = select(sample);
                double age = (now - sample.Time).TotalSeconds;
                if (!value.HasValue || age > WindowSeconds)
                {
                    previous = null;
                    continue;
                }
                float x = plot.Right - (float)(Math.Max(0, age) / WindowSeconds * plot.Width);
                float y = plot.Bottom - (float)(value.Value / maximum * plot.Height);
                var point = new PointF(x, y);
                if (previous.HasValue) graphics.DrawLine(pen, previous.Value, point);
                else graphics.DrawEllipse(pen, point.X - 1, point.Y - 1, 2, 2);
                previous = point;
            }
        }
    }

    private static string Format(double? bytes)
    {
        if (!bytes.HasValue) return "—";
        double mb = bytes.Value / MiB;
        return mb < 1024 ? mb.ToString("0", CultureInfo.CurrentCulture) + " МБ" :
            (mb / 1024).ToString("0.0", CultureInfo.CurrentCulture) + " ГБ";
    }

    private static string FormatPercent(double? value)
    {
        return value.HasValue ? value.Value.ToString("0.#", CultureInfo.CurrentCulture) + "%" : "—";
    }
}
