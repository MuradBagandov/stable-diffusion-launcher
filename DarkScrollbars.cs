using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class DarkScrollTrack : Control
{
    private readonly bool horizontal;
    private readonly Action<int> scroll;
    private readonly Timer repeat;
    private int minimum, limit, page = 1, position, step = 1;
    private int dragOffset = -1, repeatDelta;

    internal DarkScrollTrack(bool horizontal, Action<int> scroll)
    {
        this.horizontal = horizontal;
        this.scroll = scroll;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AccessibleRole = AccessibleRole.ScrollBar;
        AccessibleName = horizontal ? "Горизонтальная прокрутка" : "Вертикальная прокрутка";
        Visible = false;
        repeat = new Timer();
        repeat.Tick += (sender, args) =>
        {
            repeat.Interval = 80;
            MoveBy(repeatDelta);
        };
    }

    private int Length => horizontal ? Width : Height;
    private int Cross => horizontal ? Height : Width;
    private int Arrow => Math.Min(Length / 2, Cross);
    private int Rail => Length - 2 * Arrow;
    private int ThumbLength => Math.Min(Rail, Math.Max(Cross,
        (int)Math.Round(Rail * (page / (double)Math.Max(1L, (long)limit - minimum + page)))));
    private int Travel => Rail - ThumbLength;
    private int ThumbStart => Arrow + (limit > minimum ?
        (int)Math.Round(Travel * ((position - minimum) / (double)(limit - minimum))) : 0);

    internal void UpdateRange(Rectangle bounds, int min, int max, int pageSize, int value, int smallChange)
    {
        if (Bounds != bounds) Bounds = bounds;
        int view = Math.Max(1, pageSize);
        int last = Math.Max(min, max - view + 1);
        int current = Math.Max(min, Math.Min(value, last));
        int increment = Math.Max(1, smallChange);
        if (minimum == min && limit == last && page == view && position == current && step == increment) return;
        minimum = min;
        limit = last;
        page = view;
        position = current;
        step = increment;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.Stripe);
        if (Cross < 5 || Length < 5) return;
        int thickness = Math.Max(3, Cross - 6);
        if (limit > minimum && ThumbLength > 0)
        {
            Rectangle knob = horizontal
                ? new Rectangle(ThumbStart, (Cross - thickness) / 2, ThumbLength, thickness)
                : new Rectangle((Cross - thickness) / 2, ThumbStart, thickness, ThumbLength);
            using (var fill = new SolidBrush(Capture ? Theme.Accent : Color.FromArgb(86, 108, 136)))
                e.Graphics.FillRectangle(fill, knob);
        }
        using (var ink = new Pen(limit > minimum ? Theme.Muted : Theme.Border, 1.25f))
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            DrawArrow(e.Graphics, ink, Arrow / 2, -1);
            DrawArrow(e.Graphics, ink, Length - Arrow / 2 - 1, 1);
        }
    }

    private void DrawArrow(Graphics graphics, Pen ink, int at, int direction)
    {
        int mid = Cross / 2;
        if (horizontal)
            graphics.DrawLines(ink, new[] { new Point(at - direction * 2, mid - 3), new Point(at + direction, mid),
                new Point(at - direction * 2, mid + 3) });
        else
            graphics.DrawLines(ink, new[] { new Point(mid - 3, at - direction * 2), new Point(mid, at + direction),
                new Point(mid + 3, at - direction * 2) });
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || limit <= minimum) return;
        int at = horizontal ? e.X : e.Y;
        Capture = true;
        if (at >= ThumbStart && at < ThumbStart + ThumbLength)
        {
            dragOffset = at - ThumbStart;
            Invalidate();
            return;
        }
        repeatDelta = at < Arrow ? -step : at >= Length - Arrow ? step : at < ThumbStart ? -page : page;
        MoveBy(repeatDelta);
        repeat.Interval = 360;
        repeat.Start();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragOffset < 0 || !Capture || Travel == 0) return;
        int at = horizontal ? e.X : e.Y;
        int offset = Math.Max(0, Math.Min(Travel, at - Arrow - dragOffset));
        ScrollTo(minimum + (int)Math.Round((limit - minimum) * (offset / (double)Travel)));
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int lines = SystemInformation.MouseWheelScrollLines;
        int amount = lines < 0 ? page : step * lines;
        MoveBy(-e.Delta / SystemInformation.MouseWheelScrollDelta * amount);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture)
        {
            repeat.Stop();
            dragOffset = -1;
            Invalidate();
        }
        base.OnMouseCaptureChanged(e);
    }

    private void MoveBy(int amount) { ScrollTo((int)Math.Max(minimum, Math.Min(limit, (long)position + amount))); }

    private void ScrollTo(int target)
    {
        if (target != position) scroll(target);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) repeat.Dispose();
        base.Dispose(disposing);
    }
}

// The Win32 edit control keeps its own scroll range and keyboard behavior. Opaque sibling
// controls cover its scrollbar pixels without repainting in the edit control's window DC.
internal sealed class ScrollTextHost : Panel
{
    private readonly TextBoxBase input;
    private readonly DarkScrollTrack vertical, horizontal;
    private readonly Panel corner;
    private bool refreshQueued;

    internal ScrollTextHost(TextBoxBase input)
    {
        this.input = input;
        Size = input.Size;
        MinimumSize = input.MinimumSize;
        Margin = input.Margin;
        if (input.Dock == DockStyle.None) Anchor = input.Anchor;
        else Dock = input.Dock;
        BackColor = input.BackColor;
        input.Dock = DockStyle.Fill;
        input.Margin = Padding.Empty;
        vertical = new DarkScrollTrack(false, value => ScrollTo(false, value));
        horizontal = new DarkScrollTrack(true, value => ScrollTo(true, value));
        corner = new Panel { BackColor = Theme.Stripe, Visible = false, TabStop = false };
        Controls.Add(vertical);
        Controls.Add(horizontal);
        Controls.Add(corner);
        Controls.Add(input);

        input.HandleCreated += (sender, args) => Attach();
        input.TextChanged += (sender, args) => QueueRefresh();
        input.SizeChanged += (sender, args) => QueueRefresh();
        input.VisibleChanged += (sender, args) => QueueRefresh();
        if (input.IsHandleCreated) Attach();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        QueueRefresh();
    }

    private void Attach()
    {
        new ScrollObserver(input, QueueRefresh);
        QueueRefresh();
    }

    private void QueueRefresh()
    {
        if (refreshQueued || !IsHandleCreated || !input.IsHandleCreated || !Visible || IsDisposed) return;
        refreshQueued = true;
        BeginInvoke((Action)(() =>
        {
            refreshQueued = false;
            if (!IsDisposed && input.IsHandleCreated) RefreshTracks();
        }));
    }

    private void RefreshTracks()
    {
        int style = NativeScroll.GetWindowLong(input.Handle, -16);
        ReadTrack(vertical, false, (style & 0x00200000) != 0);
        ReadTrack(horizontal, true, (style & 0x00100000) != 0);
        bool showCorner = vertical.Visible && horizontal.Visible;
        if (showCorner) corner.Bounds = new Rectangle(vertical.Left, horizontal.Top, vertical.Width, horizontal.Height);
        if (corner.Visible != showCorner) corner.Visible = showCorner;
    }

    private void ReadTrack(DarkScrollTrack track, bool across, bool available)
    {
        bool show = false;
        if (available && NativeScroll.TryRead(input.Handle, across, out NativeScroll.ScrollData data))
        {
            Point start = PointToClient(data.Bounds.Location);
            Rectangle bounds = Rectangle.Intersect(ClientRectangle, new Rectangle(start, data.Bounds.Size));
            if (bounds.Width > 0 && bounds.Height > 0)
            {
                track.UpdateRange(bounds, data.Minimum, data.Maximum, data.Page, data.Value, across ? 12 : 1);
                show = true;
            }
        }
        if (track.Visible != show) track.Visible = show;
    }

    private void ScrollTo(bool across, int value)
    {
        if (!input.IsHandleCreated) return;
        if (value >= 0 && value <= ushort.MaxValue)
        {
            int scrollWord = unchecked((value << 16) | 4); // SB_THUMBPOSITION
            NativeScroll.Send(input.Handle, across ? 0x0114 : 0x0115, new IntPtr(scrollWord), IntPtr.Zero);
        }
        else if (input is RichTextBox)
        {
            Point position = Point.Empty;
            NativeScroll.SendPoint(input.Handle, 0x04dd, IntPtr.Zero, ref position); // EM_GETSCROLLPOS
            if (across) position.X = value; else position.Y = value;
            NativeScroll.SendPoint(input.Handle, 0x04de, IntPtr.Zero, ref position); // EM_SETSCROLLPOS
        }
        else if (!across)
        {
            int current = NativeScroll.Send(input.Handle, 0x00ce, IntPtr.Zero, IntPtr.Zero).ToInt32(); // EM_GETFIRSTVISIBLELINE
            NativeScroll.Send(input.Handle, 0x00b6, IntPtr.Zero, new IntPtr(value - current)); // EM_LINESCROLL
        }
        RefreshTracks();
    }

    private sealed class ScrollObserver : NativeWindow
    {
        private readonly Action refresh;
        internal ScrollObserver(Control control, Action refresh)
        {
            this.refresh = refresh;
            AssignHandle(control.Handle);
            control.HandleDestroyed += Release;
        }

        private void Release(object sender, EventArgs args)
        {
            ((Control)sender).HandleDestroyed -= Release;
            ReleaseHandle();
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            switch (message.Msg)
            {
                case 0x0085: // WM_NCPAINT
                case 0x0114: // WM_HSCROLL
                case 0x0115: // WM_VSCROLL
                case 0x020a: // WM_MOUSEWHEEL
                case 0x00b7: // EM_SCROLLCARET
                case 0x04de: // EM_SETSCROLLPOS
                    refresh();
                    break;
            }
        }
    }
}

internal static class NativeScroll
{
    internal struct ScrollData
    {
        internal Rectangle Bounds;
        internal int Minimum, Maximum, Page, Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BarInfo
    {
        internal int Size, Left, Top, Right, Bottom, Button, ThumbStart, ThumbEnd, Reserved;
        internal int BarState, NearState, BeforeState, ThumbState, AfterState, FarState;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RangeInfo
    {
        internal int Size, Mask, Minimum, Maximum, Page, Position, Track;
    }

    internal static bool TryRead(IntPtr window, bool horizontal, out ScrollData data)
    {
        data = new ScrollData();
        var bar = new BarInfo { Size = Marshal.SizeOf(typeof(BarInfo)) };
        var range = new RangeInfo { Size = Marshal.SizeOf(typeof(RangeInfo)), Mask = 7 }; // SIF_RANGE | SIF_PAGE | SIF_POS
        if (!GetScrollBarInfo(window, horizontal ? -6 : -5, ref bar) || (bar.BarState & 0x18000) != 0 ||
            !GetScrollInfo(window, horizontal ? 0 : 1, ref range)) return false;
        data.Bounds = Rectangle.FromLTRB(bar.Left, bar.Top, bar.Right, bar.Bottom);
        data.Minimum = range.Minimum;
        data.Maximum = range.Maximum;
        data.Page = range.Page;
        data.Value = range.Position;
        return true;
    }

    internal static int VerticalPosition(IntPtr window, out bool atEnd)
    {
        var range = new RangeInfo { Size = Marshal.SizeOf(typeof(RangeInfo)), Mask = 7 }; // SIF_RANGE | SIF_PAGE | SIF_POS
        atEnd = !GetScrollInfo(window, 1, ref range) ||
            range.Position >= Math.Max(range.Minimum, range.Maximum - Math.Max(1, range.Page) + 1) - 1;
        return range.Position;
    }

    [DllImport("user32.dll")] private static extern bool GetScrollBarInfo(IntPtr window, int bar, ref BarInfo info);
    [DllImport("user32.dll")] private static extern bool GetScrollInfo(IntPtr window, int bar, ref RangeInfo info);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] internal static extern IntPtr Send(IntPtr window, int message, IntPtr param, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] internal static extern IntPtr SendPoint(IntPtr window, int message, IntPtr param, ref Point point);
}
