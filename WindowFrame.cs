using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class WindowFrame
{
    private const int CornerPreference = 33;
    private const int DoNotRound = 1;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int length);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern bool AdjustWindowRectEx(ref NativeRectangle rectangle, int style, bool menu, int extendedStyle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRectangle
    {
        internal int Left, Top, Right, Bottom;
    }

    internal static void UseSquareCorners(IntPtr window)
    {
        int preference = DoNotRound;
        try { DwmSetWindowAttribute(window, CornerPreference, ref preference, sizeof(int)); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    internal static bool HasAddedFrame(IntPtr window, Size original, Size restored)
    {
        var rectangle = new NativeRectangle { Right = original.Width, Bottom = original.Height };
        if (!AdjustWindowRectEx(ref rectangle, GetWindowLong(window, -16), false, GetWindowLong(window, -20))) return false;
        return restored.Width == rectangle.Right - rectangle.Left && restored.Height == rectangle.Bottom - rectangle.Top;
    }

    internal static Point ReadScreenPoint(IntPtr value)
    {
        long number = value.ToInt64();
        return new Point(unchecked((short)number), unchecked((short)(number >> 16)));
    }

    internal static IntPtr PackScreenPoint(Point point)
    {
        return new IntPtr(unchecked((int)(ushort)point.X | (int)(ushort)point.Y << 16));
    }

    internal static int ResizeHit(Rectangle client, Point cursor, int edge)
    {
        if (edge <= 0 || !client.Contains(cursor)) return 1;
        bool left = cursor.X < client.Left + edge, right = cursor.X >= client.Right - edge;
        bool top = cursor.Y < client.Top + edge, bottom = cursor.Y >= client.Bottom - edge;
        if (top) return left ? 13 : right ? 14 : 12;
        if (bottom) return left ? 16 : right ? 17 : 15;
        return left ? 10 : right ? 11 : 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        internal Point Reserved, MaximumSize, MaximumPosition, MinimumTrackSize, MaximumTrackSize;
    }

    internal static void LimitMaximize(Message message)
    {
        if (message.LParam == IntPtr.Zero) return;
        Screen screen = Screen.FromHandle(message.HWnd);
        Rectangle work = screen.WorkingArea;
        MinMaxInfo limits = Marshal.PtrToStructure<MinMaxInfo>(message.LParam);
        limits.MaximumPosition = new Point(work.Left - screen.Bounds.Left, work.Top - screen.Bounds.Top);
        limits.MaximumSize = new Point(work.Width, work.Height);
        Marshal.StructureToPtr(limits, message.LParam, false);
    }
}

internal class LauncherDialog : Form
{
    private const int CaptionHeight = 42;
    private readonly TableLayoutPanel frame;
    private readonly bool resizable;

    internal LauncherDialog(string title, bool resizable = false)
    {
        this.resizable = resizable;
        Text = title;
        Font = new Font("Segoe UI", 10);
        BackColor = Theme.Border;
        ForeColor = Theme.Text;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = resizable ? FormBorderStyle.Sizable : FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        DoubleBuffered = true;
        Padding = new Padding(resizable ? 6 : 1);
        Theme.SetWindowIcon(this);

        frame = Theme.Table(1, 2);
        frame.BackColor = Theme.Background;
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, CaptionHeight));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.Controls.Add(new WindowTitleBar(this, false), 0, 0);
        Controls.Add(frame);
    }

    internal void SetContent(Control content, Size size, Size? minimum = null)
    {
        frame.Controls.Add(content, 0, 1);
        ClientSize = FrameSize(size);
        if (minimum.HasValue) MinimumSize = FrameSize(minimum.Value);
    }

    private Size FrameSize(Size body)
    {
        return new Size(body.Width + Padding.Horizontal, body.Height + CaptionHeight + Padding.Vertical);
    }

    protected override Size SizeFromClientSize(Size clientSize) { return clientSize; }

    protected override void SetClientSizeCore(int width, int height)
    {
        SetBounds(Left, Top, width, height, BoundsSpecified.Size);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowFrame.UseSquareCorners(Handle);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.ClassStyle &= ~0x0003; // CS_HREDRAW | CS_VREDRAW
            return parameters;
        }
    }

    protected override void WndProc(ref Message message)
    {
        switch (message.Msg)
        {
            case 0x0083: // WM_NCCALCSIZE
            case 0x0085: // WM_NCPAINT
                message.Result = IntPtr.Zero;
                return;
            case 0x0086: // WM_NCACTIVATE
                message.Result = new IntPtr(1);
                return;
            case 0x0084: // WM_NCHITTEST
                Point cursor = PointToClient(WindowFrame.ReadScreenPoint(message.LParam));
                message.Result = new IntPtr(WindowFrame.ResizeHit(ClientRectangle, cursor, resizable ? Padding.Left : 0));
                return;
        }
        base.WndProc(ref message);
    }
}

internal sealed class WindowTitleBar : TableLayoutPanel
{
    private readonly Form owner;
    private readonly Panel caption;
    private readonly Bitmap captionIcon;
    private readonly CaptionButton minimize, maximize, close;
    private readonly ToolTip hints = new ToolTip();
    private Point lastClick;
    private long lastClickTime = long.MinValue;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr data, IntPtr position);

    [DllImport("user32.dll")]
    private static extern IntPtr GetSystemMenu(IntPtr window, bool reset);

    [DllImport("user32.dll")]
    private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr options);

    internal WindowTitleBar(Form owner, bool showWindowActions = true)
    {
        this.owner = owner;
        if (owner.Icon != null) captionIcon = owner.Icon.ToBitmap();
        AccessibleName = "Заголовок окна";
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
        BackColor = Theme.Surface;
        ColumnCount = showWindowActions ? 4 : 2;
        RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 1; i < ColumnCount; i++) ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 46));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        caption = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = owner.Text };
        caption.Paint += PaintCaption;
        caption.MouseDown += CaptionMouseDown;
        Controls.Add(caption, 0, 0);
        if (showWindowActions)
        {
            minimize = new CaptionButton(CaptionAction.Minimize, "Свернуть", () => owner.WindowState = FormWindowState.Minimized);
            maximize = new CaptionButton(CaptionAction.Maximize, "Развернуть", ToggleMaximized);
            Controls.Add(minimize, 1, 0);
            Controls.Add(maximize, 2, 0);
            hints.SetToolTip(minimize, minimize.AccessibleName);
        }
        close = new CaptionButton(CaptionAction.Close, "Закрыть", owner.Close);
        Controls.Add(close, ColumnCount - 1, 0);
        hints.SetToolTip(close, close.AccessibleName);
        UpdateActions();
    }

    internal void UpdateActions()
    {
        if (maximize == null) return;
        bool maximized = owner.WindowState == FormWindowState.Maximized;
        if (maximize.Restore == maximized && !string.IsNullOrEmpty(hints.GetToolTip(maximize))) return;
        maximize.Restore = maximized;
        maximize.AccessibleName = maximized ? "Восстановить размер" : "Развернуть";
        hints.SetToolTip(maximize, maximize.AccessibleName);
        maximize.Invalidate();
    }

    private void PaintCaption(object sender, PaintEventArgs e)
    {
        int inset = ScalePixel(12), iconSize = ScalePixel(22), gap = ScalePixel(10);
        if (captionIcon != null)
            e.Graphics.DrawImage(captionIcon, new Rectangle(inset, (caption.Height - iconSize) / 2, iconSize, iconSize),
                0, 0, captionIcon.Width, captionIcon.Height, GraphicsUnit.Pixel);
        int left = inset + iconSize + gap;
        var text = new Rectangle(left, 0, Math.Max(0, caption.Width - left), caption.Height);
        TextRenderer.DrawText(e.Graphics, owner.Text, Font, text, Theme.Text,
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    private int ScalePixel(int amount) { return Math.Max(1, (int)Math.Round(amount * DeviceDpi / 96.0)); }

    private void CaptionMouseDown(object sender, MouseEventArgs e)
    {
        Point screen = caption.PointToScreen(e.Location);
        if (e.Button == MouseButtons.Right)
        {
            ShowSystemMenu(screen);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        bool onIcon = e.X < ScalePixel(39);
        long now = Environment.TickCount & int.MaxValue;
        bool doubleClick = e.Clicks > 1 || (lastClickTime != long.MinValue && now >= lastClickTime &&
            now - lastClickTime <= SystemInformation.DoubleClickTime &&
            Math.Abs(screen.X - lastClick.X) <= SystemInformation.DoubleClickSize.Width / 2 &&
            Math.Abs(screen.Y - lastClick.Y) <= SystemInformation.DoubleClickSize.Height / 2);
        lastClick = screen;
        lastClickTime = doubleClick ? long.MinValue : now;

        if (doubleClick)
        {
            if (onIcon) owner.Close();
            else if (maximize != null) ToggleMaximized();
        }
        else if (onIcon) ShowSystemMenu(caption.PointToScreen(new Point(ScalePixel(6), caption.Height)));
        else
        {
            ReleaseCapture();
            SendMessage(owner.Handle, 0x00a1, new IntPtr(2), WindowFrame.PackScreenPoint(screen));
        }
    }

    private void ShowSystemMenu(Point at)
    {
        IntPtr window = owner.Handle;
        IntPtr menu = GetSystemMenu(window, false);
        if (menu == IntPtr.Zero) return;
        uint command = TrackPopupMenuEx(menu, 0x0102, at.X, at.Y, window, IntPtr.Zero);
        if (command != 0) SendMessage(window, 0x0112, new IntPtr(command), IntPtr.Zero);
    }

    private void ToggleMaximized()
    {
        owner.WindowState = owner.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            hints.Dispose();
            if (captionIcon != null) captionIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private enum CaptionAction { Minimize, Maximize, Close }

    private sealed class CaptionButton : Button
    {
        private readonly CaptionAction action;
        private bool hovered, pressed;
        internal bool Restore;

        internal CaptionButton(CaptionAction action, string label, Action click)
        {
            this.action = action;
            AccessibleName = label;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            TabStop = false;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            Click += (sender, args) => click();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) { pressed = false; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color background = Parent.BackColor;
            if (hovered || pressed)
                background = action == CaptionAction.Close ? (pressed ? Color.FromArgb(162, 50, 62) : Color.FromArgb(195, 53, 70)) :
                    (pressed ? Theme.Border : Theme.Highlight);
            e.Graphics.Clear(background);
            e.Graphics.TranslateTransform(Width / 2f, Height / 2f);
            e.Graphics.ScaleTransform(DeviceDpi / 96f, DeviceDpi / 96f);
            if (action == CaptionAction.Close) e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var ink = new Pen(Theme.Text, 1.1f))
            {
                if (action == CaptionAction.Minimize) e.Graphics.DrawLine(ink, -5, 1, 5, 1);
                else if (action == CaptionAction.Close)
                {
                    e.Graphics.DrawLine(ink, -5, -5, 5, 5);
                    e.Graphics.DrawLine(ink, -5, 5, 5, -5);
                }
                else if (!Restore) e.Graphics.DrawRectangle(ink, -5, -5, 10, 10);
                else
                {
                    e.Graphics.DrawRectangle(ink, -5, -2, 8, 8);
                    e.Graphics.DrawLines(ink, new[] { new Point(-2, -2), new Point(-2, -5), new Point(6, -5), new Point(6, 3), new Point(3, 3) });
                }
            }
        }
    }
}
