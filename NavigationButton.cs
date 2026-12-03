using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal enum NavigationIcon { Home, Sessions, Journal, Customization, Parameters }

internal sealed class NavigationButton : RadioButton
{
    private readonly NavigationIcon icon;

    internal NavigationButton(string text, NavigationIcon icon)
    {
        this.icon = icon;
        Text = text;
        AccessibleName = text;
        Appearance = Appearance.Button;
        Dock = DockStyle.Fill;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        FlatAppearance.CheckedBackColor = Theme.Stripe;
        FlatAppearance.MouseOverBackColor = Theme.Highlight;
        TextAlign = ContentAlignment.MiddleLeft;
        Padding = new Padding(34, 0, 3, 0);
        Margin = new Padding(0, 0, 0, 6);
        Cursor = Cursors.Hand;
        ForeColor = Theme.Muted;
    }

    protected override void OnCheckedChanged(EventArgs args)
    {
        ForeColor = Checked ? Theme.Text : Theme.Muted;
        base.OnCheckedChanged(args);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        Graphics graphics = args.Graphics;
        float scale = DeviceDpi / 96f;
        if (Checked)
        {
            using (var marker = new SolidBrush(Theme.Accent))
                graphics.FillRectangle(marker, 0, 7 * scale, 3 * scale, Height - 14 * scale);
        }

        GraphicsState previous = graphics.Save();
        graphics.TranslateTransform(18 * scale, Height / 2f);
        graphics.ScaleTransform(scale, scale);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(Checked ? Theme.Accent : Theme.Muted, 1.4f)
            { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            switch (icon)
            {
                case NavigationIcon.Home:
                    graphics.DrawLines(pen, new[] { new Point(-8, -1), new Point(0, -8), new Point(8, -1) });
                    graphics.DrawLines(pen, new[] { new Point(-6, -2), new Point(-6, 7), new Point(6, 7), new Point(6, -2) });
                    graphics.DrawLine(pen, 0, 7, 0, 2);
                    break;
                case NavigationIcon.Sessions:
                    graphics.DrawRectangle(pen, -8, -7, 16, 5);
                    graphics.DrawRectangle(pen, -8, 2, 16, 5);
                    graphics.DrawLine(pen, -5, -4.5f, -4, -4.5f);
                    graphics.DrawLine(pen, -5, 4.5f, -4, 4.5f);
                    break;
                case NavigationIcon.Journal:
                    graphics.DrawRectangle(pen, -6, -8, 12, 16);
                    for (int line = -4; line <= 4; line += 4) graphics.DrawLine(pen, -3, line, 3, line);
                    break;
                case NavigationIcon.Customization:
                    graphics.DrawLines(pen, new[] { new Point(-7, 7), new Point(-5, 1), new Point(4, -8),
                        new Point(8, -4), new Point(-1, 5), new Point(-7, 7) });
                    graphics.DrawLine(pen, 1, -5, 5, -1);
                    graphics.DrawLine(pen, -5, 1, -1, 5);
                    break;
                case NavigationIcon.Parameters:
                    graphics.DrawLine(pen, -8, -4, 8, -4);
                    graphics.DrawLine(pen, -8, 4, 8, 4);
                    graphics.DrawLine(pen, -3, -7, -3, -1);
                    graphics.DrawLine(pen, 3, 1, 3, 7);
                    break;
            }
        }
        graphics.Restore(previous);
    }
}
