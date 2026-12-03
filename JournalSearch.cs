using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class JournalSearch : LauncherDialog
{
    private readonly TextBox input;
    private readonly Label result;
    private readonly Func<string, string> find;

    internal JournalSearch(Form owner, string initial, Func<string, string> find) : base("Поиск в журнале")
    {
        this.find = find;
        Font = owner.Font;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        var layout = Theme.Table(2, 2);
        layout.Padding = new Padding(12, 12, 12, 8);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        input = Theme.TextBox("Текст для поиска в журнале");
        input.Text = initial;
        layout.Controls.Add(Theme.TextField(input), 0, 0);
        Button next = Theme.ActionButton("Найти далее", FindNext, 122, true);
        layout.Controls.Add(next, 1, 0);
        AcceptButton = next;
        result = Theme.Label("Enter / F3 — далее   ·   Esc — закрыть", Theme.Muted, 9);
        result.Anchor = AnchorStyles.Left;
        layout.Controls.Add(result, 0, 1);
        layout.SetColumnSpan(result, 2);
        SetContent(layout, new Size(480, 98));
        Rectangle workspace = Screen.FromControl(owner).WorkingArea;
        Location = new Point(Math.Max(workspace.Left, Math.Min(owner.Right - Width - 22, workspace.Right - Width)),
            Math.Max(workspace.Top, Math.Min(owner.Top + 85, workspace.Bottom - Height)));
    }

    internal void FocusQuery()
    {
        input.Focus();
        input.SelectAll();
    }

    internal void FindNext()
    {
        result.Text = find(input.Text);
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        switch (keys)
        {
            case Keys.Escape: Close(); return true;
            case Keys.F3: FindNext(); return true;
            case Keys.Control | Keys.F: FocusQuery(); return true;
            default: return base.ProcessCmdKey(ref message, keys);
        }
    }
}
