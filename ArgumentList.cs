using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class ArgumentList : DarkGridView
{
    internal const int EnabledColumn = 0;
    internal const int ArgumentColumn = 1;
    internal const int FavoriteColumn = 2;
    private static readonly Color Section = Color.FromArgb(38, 48, 65);
    private static readonly Color Outline = Color.FromArgb(100, 121, 145);
    internal static readonly Color FavoriteColor = Color.FromArgb(249, 203, 117);
    private readonly Font sectionFont = new Font("Segoe UI", 9, FontStyle.Bold);
    private readonly Font nameFont = new Font("Consolas", 11);
    private readonly Font descriptionFont = new Font("Segoe UI", 9.5f);

    internal ArgumentList()
    {
        AccessibleName = "Аргументы запуска по категориям";
        Dock = DockStyle.Fill;
        ReadOnly = true;
        RowHeadersVisible = false;
        ColumnHeadersVisible = false;
        BorderStyle = BorderStyle.None;
        BackgroundColor = Theme.Surface;
        GridColor = Theme.Border;
        AllowUserToAddRows = false;
        AllowUserToDeleteRows = false;
        AllowUserToResizeRows = false;
        AllowUserToResizeColumns = false;
        MultiSelect = false;
        SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        ScrollBars = ScrollBars.Vertical;
        Margin = Padding.Empty;

        RowTemplate.Height = 54;
        DefaultCellStyle.BackColor = Theme.Surface;
        DefaultCellStyle.ForeColor = Theme.Text;
        DefaultCellStyle.SelectionBackColor = Theme.Highlight;
        DefaultCellStyle.SelectionForeColor = Theme.Text;
        AlternatingRowsDefaultCellStyle.BackColor = Theme.Stripe;

        Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Включён", Width = 45 });
        Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Аргумент и назначение",
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Избранное", Width = 42 });
    }

    internal void AddSection(string category)
    {
        DataGridViewRow row = Rows[Rows.Add(false, category, false)];
        row.Height = Math.Max(29, sectionFont.Height + 12);
    }

    internal DataGridViewRow AddOption(ArgumentOption option, bool enabled, bool favorite, bool changed)
    {
        DataGridViewRow row = Rows[Rows.Add(enabled, option.Name + Environment.NewLine + option.Description, favorite)];
        row.Tag = option;
        row.Cells[ArgumentColumn].Tag = changed;
        row.Height = Math.Max(RowTemplate.Height, nameFont.Height + descriptionFont.Height + 16);
        row.Cells[ArgumentColumn].ToolTipText = (changed ? "Изменено после последнего сохранения" + Environment.NewLine : "") +
            string.Join(", ", option.Names) + Environment.NewLine + option.Description;
        row.Cells[FavoriteColumn].ToolTipText = favorite ? "Убрать из избранного" : "Добавить в избранное";
        return row;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        HitTestInfo hit = HitTest(e.X, e.Y);
        if (hit.RowIndex >= 0 && Rows[hit.RowIndex].Tag == null) return;
        base.OnMouseDown(e);
    }

    protected override bool ProcessDataGridViewKey(KeyEventArgs e)
    {
        int step = e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.Down ? 1 : 0;
        if (step != 0 && e.Modifiers == Keys.None && CurrentRow != null)
        {
            int next = CurrentRow.Index + step;
            if (next >= 0 && next < Rows.Count && Rows[next].Tag == null)
            {
                MoveToOption(next, step);
                return true;
            }
        }

        bool processed = base.ProcessDataGridViewKey(e);
        if (CurrentRow != null && CurrentRow.Tag == null)
        {
            int direction = e.KeyCode == Keys.PageUp || e.KeyCode == Keys.End ? -1 : 1;
            if (!MoveToOption(CurrentRow.Index, direction)) MoveToOption(CurrentRow.Index, -direction);
        }
        return processed;
    }

    private bool MoveToOption(int index, int step)
    {
        for (int i = index; i >= 0 && i < Rows.Count; i += step)
        {
            if (Rows[i].Tag == null) continue;
            CurrentCell = Rows[i].Cells[ArgumentColumn];
            return true;
        }
        return false;
    }

    protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e)
    {
        base.OnCellPainting(e);
        if (e.Handled || e.RowIndex < 0 || e.ColumnIndex < 0) return;

        Rectangle cell = e.CellBounds;
        var option = Rows[e.RowIndex].Tag as ArgumentOption;
        if (option == null)
        {
            using (var fill = new SolidBrush(Section)) e.Graphics.FillRectangle(fill, cell);
            if (e.ColumnIndex == ArgumentColumn)
                DrawLine(e.Graphics, (string)e.Value, sectionFont, Theme.Accent, cell,
                    (cell.Height - sectionFont.Height) / 2);
        }
        else
        {
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border |
                DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Focus);
            if (e.ColumnIndex == EnabledColumn) DrawStatus(e.Graphics, cell, e.Value is bool && (bool)e.Value);
            else if (e.ColumnIndex == FavoriteColumn) DrawFavorite(e.Graphics, cell, e.Value is bool && (bool)e.Value);
            else
            {
                int top = (cell.Height - nameFont.Height - descriptionFont.Height - 3) / 2;
                bool changed = Rows[e.RowIndex].Cells[ArgumentColumn].Tag is bool marked && marked;
                DrawLine(e.Graphics, option.Name + (changed ? "  · изменён" : ""), nameFont,
                    changed ? Theme.Warning : Theme.Text, cell, top);
                DrawLine(e.Graphics, option.Description, descriptionFont, Theme.Muted, cell, top + nameFont.Height + 3);
            }
        }
        e.Handled = true;
    }

    private static void DrawLine(Graphics graphics, string text, Font font, Color color, Rectangle cell, int top)
    {
        var line = new Rectangle(cell.Left + 2, cell.Top + top, Math.Max(0, cell.Width - 14), font.Height + 2);
        TextRenderer.DrawText(graphics, text, font, line, color, TextFormatFlags.NoPadding |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.PreserveGraphicsClipping);
    }

    internal static void DrawStatus(Graphics graphics, Rectangle cell, bool enabled, bool filter = false)
    {
        const int size = 17;
        int x = cell.Left + (cell.Width - size) / 2;
        int y = cell.Top + (cell.Height - size) / 2;
        SmoothingMode previous = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (enabled)
        {
            using (var fill = new SolidBrush(Theme.Accent)) graphics.FillEllipse(fill, x, y, size, size);
        }
        else
        {
            using (var edge = new Pen(filter ? Theme.Muted : Outline, 1.3f)) graphics.DrawEllipse(edge, x, y, size, size);
        }
        if (enabled || filter)
        {
            using (var tick = new Pen(enabled ? Theme.Background : Theme.Muted, 1.8f))
            {
                tick.StartCap = tick.EndCap = LineCap.Round;
                graphics.DrawLines(tick, new[] { new Point(x + 4, y + 8), new Point(x + 7, y + 11), new Point(x + 13, y + 5) });
            }
        }
        graphics.SmoothingMode = previous;
    }

    private static readonly PointF[] Star =
    {
        new PointF(0, -9), new PointF(2.5f, -3), new PointF(9, -3), new PointF(4, 1),
        new PointF(6, 8), new PointF(0, 4), new PointF(-6, 8), new PointF(-4, 1),
        new PointF(-9, -3), new PointF(-2.5f, -3)
    };

    internal static void DrawFavorite(Graphics graphics, Rectangle cell, bool favorite, bool filter = false)
    {
        GraphicsState previous = graphics.Save();
        graphics.TranslateTransform(cell.Left + cell.Width / 2f, cell.Top + cell.Height / 2f);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (favorite)
        {
            using (var fill = new SolidBrush(FavoriteColor)) graphics.FillPolygon(fill, Star);
        }
        else
        {
            using (var edge = new Pen(filter ? Theme.Muted : Outline, 1.2f)) graphics.DrawPolygon(edge, Star);
        }
        graphics.Restore(previous);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            sectionFont.Dispose();
            nameFont.Dispose();
            descriptionFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
