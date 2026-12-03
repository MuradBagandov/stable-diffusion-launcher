using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class DarkComboBox : ComboBox
{
    internal DarkComboBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        ItemHeight = Font.Height + 7;
        DropDown += (sender, args) => Invalidate();
        DropDownClosed += (sender, args) => Invalidate();
        SelectedIndexChanged += (sender, args) => Invalidate();
        GotFocus += (sender, args) => Invalidate();
        LostFocus += (sender, args) => Invalidate();
        EnabledChanged += (sender, args) => Invalidate();
        SizeChanged += (sender, args) => Invalidate();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ItemHeight = Font.Height + Math.Max(5, 7 * DeviceDpi / 96);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeControlTheme.Apply(this);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var fill = new SolidBrush(selected ? Theme.Highlight : Theme.Surface)) e.Graphics.FillRectangle(fill, e.Bounds);
        if (e.Index < 0 || e.Index >= Items.Count) return;

        DrawLabel(e.Graphics, Items[e.Index], e.Bounds);
    }

    protected override void WndProc(ref Message message)
    {
        if (!SystemInformation.HighContrast && message.Msg == 0x000f) // WM_PAINT
        {
            IntPtr dc = BeginPaint(message.HWnd, out PaintData paint);
            try
            {
                if (dc != IntPtr.Zero && ClientSize.Width > 0 && ClientSize.Height > 0)
                {
                    using (Graphics window = Graphics.FromHdc(dc))
                    using (BufferedGraphics buffer = BufferedGraphicsManager.Current.Allocate(window, ClientRectangle))
                    {
                        DrawField(buffer.Graphics);
                        buffer.Render();
                    }
                }
            }
            finally { EndPaint(message.HWnd, ref paint); }
            return;
        }
        if (!SystemInformation.HighContrast && message.Msg == 0x0014) // WM_ERASEBKGND
        {
            message.Result = new IntPtr(1);
            return;
        }
        base.WndProc(ref message);
    }

    private void DrawField(Graphics graphics)
    {
        Rectangle bounds = ClientRectangle;
        graphics.Clear(Theme.Surface);
        int arrowWidth = Math.Min(bounds.Width / 2, Math.Max(18, 22 * DeviceDpi / 96));
        var button = new Rectangle(bounds.Right - arrowWidth, 0, arrowWidth, bounds.Height);
        using (var fill = new SolidBrush(DroppedDown ? Theme.Highlight : Theme.Stripe)) graphics.FillRectangle(fill, button);
        using (var border = new Pen(Focused && Enabled ? Theme.Accent : Theme.Border))
            graphics.DrawRectangle(border, 0, 0, bounds.Width - 1, bounds.Height - 1);
        DrawLabel(graphics, SelectedItem, new Rectangle(0, 0, bounds.Width - arrowWidth, bounds.Height));
        int x = button.Left + button.Width / 2, y = button.Height / 2;
        using (var arrow = new Pen(Enabled ? Theme.Text : Theme.Muted))
            graphics.DrawLines(arrow, new[] { new Point(x - 4, y - 2), new Point(x, y + 2), new Point(x + 4, y - 2) });
    }

    private void DrawLabel(Graphics graphics, object item, Rectangle bounds)
    {
        int inset = 6 * DeviceDpi / 96;
        Rectangle label = Rectangle.Inflate(bounds, -inset, 0);
        if (label.Width > 0)
            TextRenderer.DrawText(graphics, GetItemText(item), Font, label,
                Enabled ? Theme.Text : Theme.Muted, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaintData
    {
        internal IntPtr Dc;
        internal int Erase, Left, Top, Right, Bottom, Restore, Incremental;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] internal byte[] Reserved;
    }

    [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out PaintData paint);
    [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref PaintData paint);
}

internal class DarkGridView : DataGridView
{
    internal DarkGridView()
    {
        DoubleBuffered = true;
        EnableHeadersVisualStyles = false;
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
        ColumnHeadersDefaultCellStyle.Padding = new Padding(5, 0, 3, 0);
        AddTrack(VerticalScrollBar, false, ScrollToRow);
        AddTrack(HorizontalScrollBar, true, value => HorizontalScrollingOffset = value);
    }

    private void ScrollToRow(int value)
    {
        if (Rows.Count == 0) return;
        int row = Math.Min(value, Rows.Count - 1);
        if (row >= 0 && Rows[row].Visible && !Rows[row].Frozen) FirstDisplayedScrollingRowIndex = row;
    }

    private void AddTrack(ScrollBar scrollbar, bool across, Action<int> setPosition)
    {
        var track = new DarkScrollTrack(across, setPosition);
        Controls.Add(track);
        track.BringToFront();
        EventHandler refresh = (sender, args) =>
        {
            bool show = scrollbar.Visible && !SystemInformation.HighContrast;
            if (show && across)
                track.UpdateRange(scrollbar.Bounds, scrollbar.Minimum, scrollbar.Maximum, scrollbar.LargeChange,
                    scrollbar.Value, scrollbar.SmallChange);
            else if (show)
                track.UpdateRange(scrollbar.Bounds, 0, Rows.Count - 1, DisplayedRowCount(false),
                    Math.Max(0, FirstDisplayedScrollingRowIndex), 1);
            if (track.Visible != show) track.Visible = show;
        };
        scrollbar.VisibleChanged += refresh;
        scrollbar.LocationChanged += refresh;
        scrollbar.SizeChanged += refresh;
        scrollbar.ValueChanged += refresh;
        Scroll += (sender, args) => refresh(sender, args);
        Layout += (sender, args) => refresh(sender, args);
    }
}

internal sealed class DarkTextBox : TextBox
{
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeControlTheme.Apply(this);
    }
}

internal sealed class DarkRichTextBox : RichTextBox
{
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeControlTheme.Apply(this);
    }
}

internal static class NativeControlTheme
{
    internal static void Apply(Control control)
    {
        if (Environment.OSVersion.Version.Build < 17763 || SystemInformation.HighContrast) return;
        try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr window, string application, string classes);
}

internal sealed class LauncherMenuRenderer : ToolStripProfessionalRenderer
{
    private sealed class MenuColors : ProfessionalColorTable
    {
        internal MenuColors() { UseSystemColors = false; }

        public override Color ToolStripDropDownBackground => Theme.Surface;
        public override Color MenuBorder => Theme.Border;
        public override Color MenuItemBorder => Theme.Highlight;
        public override Color MenuItemSelected => Theme.Highlight;
        public override Color MenuItemSelectedGradientBegin => Theme.Highlight;
        public override Color MenuItemSelectedGradientEnd => Theme.Highlight;
        public override Color ImageMarginGradientBegin => Theme.Surface;
        public override Color ImageMarginGradientMiddle => Theme.Surface;
        public override Color ImageMarginGradientEnd => Theme.Surface;
        public override Color SeparatorDark => Theme.Border;
        public override Color SeparatorLight => Theme.Border;
        public override Color CheckBackground => Theme.Surface;
        public override Color CheckSelectedBackground => Theme.Highlight;
        public override Color CheckPressedBackground => Theme.Highlight;
    }

    internal LauncherMenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item.Enabled ? Theme.Text : Theme.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        Rectangle box = e.ImageRectangle;
        int x = box.Left + box.Width / 2;
        int y = box.Top + box.Height / 2;
        using (var ink = new Pen(e.Item.Enabled ? Theme.Accent : Theme.Muted, 1.6f))
            e.Graphics.DrawLines(ink, new[] { new Point(x - 4, y), new Point(x - 1, y + 3), new Point(x + 5, y - 4) });
    }
}
