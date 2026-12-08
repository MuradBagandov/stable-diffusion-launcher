using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyVersion("1.40.0.0")]
[assembly: AssemblyFileVersion("1.40.0.0")]
[assembly: AssemblyTitle("Stable Diffusion Launcher")]
[assembly: AssemblyDescription("AUTOMATIC1111 WebUI launcher")]

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Guid sessionId;
        if (args.Length == 2 && args[0] == "--session-worker" && Guid.TryParseExact(args[1], "N", out sessionId))
        {
            SessionWorker.Run(sessionId);
            return;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        bool fromLogon = args.Length == 1 && args[0] == "--startup";
        bool firstInstance;
        using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\StableDiffusionLauncher-activate"))
        using (var instance = new Mutex(true, @"Local\StableDiffusionLauncher", out firstInstance))
        {
            if (!firstInstance)
            {
                if (!fromLogon) activate.Set();
                return;
            }

            using (var form = new MainForm { ActivationSignal = activate, StartFromLogon = fromLogon })
            {
                ThreadExceptionEventHandler showError = (sender, args) => form.ShowLauncherError(args.Exception.Message);
                Application.ThreadException += showError;
                try { Application.Run(form); }
                finally { Application.ThreadException -= showError; }
            }
        }
    }
}

internal static class Theme
{
    internal const int FieldHeight = 38;
    internal static readonly Color Background = Color.FromArgb(18, 22, 31);
    internal static readonly Color Surface = Color.FromArgb(28, 35, 48);
    internal static readonly Color Stripe = Color.FromArgb(32, 40, 54);
    internal static readonly Color Border = Color.FromArgb(45, 59, 78);
    internal static readonly Color Text = Color.FromArgb(239, 244, 251);
    internal static readonly Color DisabledText = Color.FromArgb(160, 160, 160);
    internal static readonly Color Muted = Color.FromArgb(171, 186, 206);
    internal static readonly Color Accent = Color.FromArgb(132, 226, 195);
    internal static readonly Color Warning = Color.FromArgb(255, 190, 149);
    internal static readonly Color Highlight = Color.FromArgb(45, 72, 81);
    internal static readonly Font Mono = new Font("Consolas", 10);
    private static readonly Font DescriptionHeading = new Font("Segoe UI", 9, FontStyle.Bold);
    private static readonly ToolStripRenderer MenuRenderer = new LauncherMenuRenderer();

    internal static Label Label(string text, Color? color = null, float size = 10, FontStyle style = FontStyle.Regular)
    {
        return new Label
        {
            Text = text, AutoSize = true, ForeColor = color ?? Text, Font = new Font("Segoe UI", size, style),
            Margin = Padding.Empty
        };
    }

    internal static Button Button(string text, Action onClick, bool primary = false)
    {
        var control = new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Height = 36,
            MinimumSize = new Size(0, 34), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            ForeColor = primary ? Background : Text, BackColor = primary ? Accent : Surface,
            Padding = new Padding(12, 0, 12, 0), Margin = new Padding(6, 0, 0, 0),
            Anchor = AnchorStyles.Right
        };
        control.FlatAppearance.BorderColor = primary ? Accent : Border;
        control.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(174, 241, 220) : Highlight;
        control.Click += (sender, args) => onClick();
        return control;
    }

    internal static Button ActionButton(string text, Action onClick, int width, bool primary = false)
    {
        Button button = Button(text, onClick, primary);
        button.AutoSize = false;
        button.Size = new Size(width, 38);
        button.Padding = Padding.Empty;
        button.Margin = new Padding(8, 0, 0, 0);
        return button;
    }

    internal static Button IconButton(string label, Action click, ToolTip hint, Action<Graphics, Pen> draw)
    {
        Button button = ActionButton("", click, FieldHeight);
        button.AccessibleName = label;
        button.MinimumSize = Size.Empty;
        button.Margin = new Padding(6, 0, 0, 0);
        button.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        hint.SetToolTip(button, label);
        button.Paint += (sender, args) =>
        {
            Graphics graphics = args.Graphics;
            GraphicsState previous = graphics.Save();
            graphics.TranslateTransform(button.ClientSize.Width / 2f, button.ClientSize.Height / 2f);
            graphics.ScaleTransform(graphics.DpiX / 96f, graphics.DpiY / 96f);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(button.Enabled ? Text : DisabledText, 1.5f)
                { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) draw(graphics, pen);
            graphics.Restore(previous);
        };
        return button;
    }

    internal static Button ToolbarIconButton(string label, Action click, ToolTip hints, Action<Graphics, Pen> draw)
    {
        Button button = IconButton(label, click, hints, draw);
        button.Anchor = AnchorStyles.Right;
        return button;
    }

    internal static void UseMutedDisabledText(Button button)
    {
        // Flat WinForms buttons use a system color for disabled text, regardless of ForeColor.
        button.Paint += (sender, args) =>
        {
            if (button.Enabled || SystemInformation.HighContrast) return;
            int border = button.FlatAppearance.BorderSize;
            Rectangle bounds = Rectangle.Inflate(button.ClientRectangle, -border, -border);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (var fill = new SolidBrush(button.BackColor)) args.Graphics.FillRectangle(fill, bounds);
            TextRenderer.DrawText(args.Graphics, button.Text, button.Font, bounds, DisabledText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        };
        button.EnabledChanged += (sender, args) => button.Invalidate();
    }

    internal static void SetWindowIcon(Form form)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher.ico"))
        using (var icon = new Icon(stream))
            form.Icon = (Icon)icon.Clone();
    }

    internal static TableLayoutPanel Panel(int columns, int rows, Color background, Padding padding)
    {
        var panel = Table(columns, rows);
        panel.BackColor = background;
        panel.Padding = padding;
        panel.Paint += DrawOutline;
        return panel;
    }

    internal static Control TextField(TextBox input)
    {
        var field = new Panel
        {
            Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Surface, Padding = new Padding(9, 4, 9, 4)
        };
        field.Paint += DrawOutline;
        input.BorderStyle = BorderStyle.None;
        if (input.Multiline) input.Dock = DockStyle.Fill;
        else
        {
            input.Dock = DockStyle.None;
            input.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            field.Layout += (sender, args) =>
            {
                Rectangle area = field.DisplayRectangle;
                int height = input.PreferredHeight;
                input.SetBounds(area.X, area.Y + Math.Max(0, (area.Height - height) / 2), area.Width, height);
            };
        }
        field.Controls.Add(input.Multiline ? (Control)new ScrollTextHost(input) : input);
        return field;
    }

    private static void DrawOutline(object sender, PaintEventArgs args)
    {
        var control = (Control)sender;
        if (control.Width < 2 || control.Height < 2) return;
        using (var outline = new Pen(Border))
            args.Graphics.DrawRectangle(outline, 0, 0, control.Width - 1, control.Height - 1);
    }

    internal static Control PickerField(TextBox input, Action open, string label)
    {
        var row = Table(2, 1);
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        row.Controls.Add(TextField(input), 0, 0);

        Button button = ActionButton("", open, FieldHeight);
        button.Size = new Size(FieldHeight, FieldHeight);
        button.Anchor = AnchorStyles.Top;
        button.AccessibleName = label;
        var hint = new ToolTip();
        hint.SetToolTip(button, label);
        button.Disposed += (sender, args) => hint.Dispose();
        button.Paint += (sender, args) => DrawFolder(button, args.Graphics);
        row.Controls.Add(button, 1, 0);
        return row;
    }

    private static void DrawFolder(Button button, Graphics graphics)
    {
        GraphicsState previous = graphics.Save();
        graphics.TranslateTransform(button.ClientSize.Width / 2f, button.ClientSize.Height / 2f);
        graphics.ScaleTransform(graphics.DpiX / 96f, graphics.DpiY / 96f);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ink = new Pen(Accent, 1.5f))
        {
            ink.LineJoin = LineJoin.Round;
            DrawFolderIcon(graphics, ink);
        }
        graphics.Restore(previous);
    }

    internal static void DrawFolderIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawPolygon(pen, new[]
        {
            new Point(-9, 6), new Point(-9, -6), new Point(-3, -6), new Point(0, -3),
            new Point(7, -3), new Point(7, 0), new Point(10, 0), new Point(7, 6)
        });
        graphics.DrawLines(pen, new[] { new Point(-9, 6), new Point(-5, 0), new Point(7, 0) });
    }

    internal static void DrawImageIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawRectangle(pen, -8, -7, 16, 14);
        graphics.DrawEllipse(pen, 2, -4, 3, 3);
        graphics.DrawLines(pen, new[] { new Point(-8, 5), new Point(-3, -1), new Point(1, 4), new Point(4, 1), new Point(8, 5) });
    }

    internal static void DrawSessionsIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawRectangle(pen, -8, -7, 16, 5);
        graphics.DrawRectangle(pen, -8, 2, 16, 5);
        graphics.DrawLine(pen, -5, -4.5f, -4, -4.5f);
        graphics.DrawLine(pen, -5, 4.5f, -4, 4.5f);
    }

    internal static TextBox TextBox(string name, bool mono = false)
    {
        var control = new DarkTextBox
        {
            AccessibleName = name, BorderStyle = BorderStyle.FixedSingle, BackColor = Surface,
            ForeColor = Text, Dock = DockStyle.Fill, Margin = Padding.Empty
        };
        if (mono) control.Font = Mono;
        return control;
    }

    internal static RichTextBox DescriptionBox()
    {
        return new DarkRichTextBox
        {
            AccessibleName = "Описание на русском и английском", Dock = DockStyle.Fill,
            Margin = Padding.Empty, BorderStyle = BorderStyle.None, BackColor = Surface,
            ForeColor = Text, ReadOnly = true, DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical
        };
    }

    internal static void SetPlainText(RichTextBox control, string value)
    {
        control.Clear();
        control.SelectionColor = Text;
        control.AppendText(value);
        control.Select(0, 0);
    }

    internal static void Describe(RichTextBox control, ArgumentOption option)
    {
        control.Clear();
        if (option == null) return;
        AppendDescription(control, "Русский", option.Description);
        control.AppendText("\n\n");
        AppendDescription(control, "English", option.EnglishDescription);
        control.Select(0, 0);
        control.ScrollToCaret();
    }

    private static void AppendDescription(RichTextBox control, string language, string description)
    {
        control.Select(control.TextLength, 0);
        control.SelectionFont = DescriptionHeading;
        control.SelectionColor = Accent;
        control.AppendText(language + "\n");
        control.Select(control.TextLength, 0);
        control.SelectionFont = control.Font;
        control.SelectionColor = Text;
        control.AppendText(description);
    }

    private sealed class BufferedTable : TableLayoutPanel
    {
        internal BufferedTable() { DoubleBuffered = true; }
    }

    internal static TableLayoutPanel Table(int columns, int rows)
    {
        return new BufferedTable
        {
            ColumnCount = columns, RowCount = rows, Dock = DockStyle.Fill,
            Margin = Padding.Empty, Padding = Padding.Empty
        };
    }

    internal static void DrawSplitter(object sender, PaintEventArgs args)
    {
        var split = (SplitContainer)sender;
        Rectangle grip = split.SplitterRectangle;
        int x = grip.Left + grip.Width / 2;
        int y = grip.Top + grip.Height / 2;
        bool horizontal = split.Orientation == Orientation.Horizontal;
        using (var track = new Pen(Border))
        {
            if (horizontal) args.Graphics.DrawLine(track, grip.Left, y, grip.Right, y);
            else args.Graphics.DrawLine(track, x, grip.Top, x, grip.Bottom);
        }
        using (var dot = new SolidBrush(Muted))
            for (int offset = -6; offset <= 6; offset += 6)
                args.Graphics.FillEllipse(dot, x - 1 + (horizontal ? offset : 0), y - 1 + (horizontal ? 0 : offset), 3, 3);
    }

    internal static ContextMenuStrip Menu()
    {
        var menu = new ContextMenuStrip();
        if (!SystemInformation.HighContrast) menu.Renderer = MenuRenderer;
        return menu;
    }

    internal static void DrawFilterIcon(Control control, Graphics graphics, bool active)
    {
        GraphicsState previous = graphics.Save();
        graphics.TranslateTransform(control.ClientSize.Width / 2f, control.ClientSize.Height / 2f);
        graphics.ScaleTransform(graphics.DpiX / 96f, graphics.DpiY / 96f);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var pen = new Pen(active ? Accent : Text, 1.6f) { LineJoin = LineJoin.Round })
            graphics.DrawPolygon(pen, new[] { new Point(-8, -6), new Point(8, -6), new Point(3, 0), new Point(3, 5),
                new Point(-2, 8), new Point(-2, 0) });
        graphics.Restore(previous);
    }

    internal static void AttachMenu(Button button, Action<ContextMenuStrip> populate)
    {
        var menu = Menu();
        button.ContextMenuStrip = menu;
        menu.Opening += (sender, args) =>
        {
            var previous = menu.Items.Cast<ToolStripItem>().ToArray();
            menu.Items.Clear();
            foreach (ToolStripItem item in previous) item.Dispose();
            populate(menu);
            args.Cancel = menu.Items.Count == 0;
        };
        button.Click += (sender, args) => menu.Show(button, new Point(0, button.Height));
        button.Disposed += (sender, args) => menu.Dispose();
    }
}

internal sealed class LaunchPane : Panel
{
    internal LaunchPane()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        Dock = DockStyle.Fill;
        Margin = Padding.Empty;
    }

    protected override void OnPaintBackground(PaintEventArgs paint)
    {
        if (ClientSize.Width == 0 || ClientSize.Height == 0) return;
        using (var fill = new LinearGradientBrush(ClientRectangle, Theme.Background, Color.FromArgb(23, 38, 48), 32f))
            paint.Graphics.FillRectangle(fill, ClientRectangle);
    }
}

internal sealed class MainForm : Form
{
    private const int SessionHotkey = 0x5344;
    internal const int SessionLimit = 3;
    private const string SessionLimitMessage = "Одновременно можно запустить до трёх сеансов. Остановите один из них, чтобы запустить новый.";
    private static readonly Size DefaultWindowSize = new Size(1140, 690);
    private static readonly Size MinimumWindowSize = new Size(1015, 570);
    private IntPtr hotkeyWindow;
    private WindowTitleBar titleBar;
    private Control activePage;
    private Size normalFrameSize;
    private FormWindowState frameState;
    private bool restoringFrameSize;
    private bool resizingWindow;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    private const string Wiki = "https://github.com/AUTOMATIC1111/stable-diffusion-webui/wiki/Command-Line-Arguments-and-Settings";
    private readonly List<ArgumentOption> catalog = ArgumentOption.ReadCatalog();
    private readonly System.Windows.Forms.Timer launchTimer = new System.Windows.Forms.Timer { Interval = 240 };
    private readonly System.Windows.Forms.Timer searchTimer = new System.Windows.Forms.Timer { Interval = 120 };
    private readonly System.Windows.Forms.Timer interfaceSaveTimer = new System.Windows.Forms.Timer { Interval = 280 };
    private readonly SessionResources resourceSampler = new SessionResources();
    private readonly HashSet<LaunchSession> interrupting = new HashSet<LaunchSession>();
    private Task<List<SessionReading>> resourceTask;
    private DateTime nextResourceSample;
    private ResourceOverview resources;
    private HomeSessionList homeSessions;
    private TableLayoutPanel homeActions;
    private ToolTip homeActionHints;
    private Button homeStop, homeRestart, homeStopAfterGeneration;
    private LaunchSession homeSession;
    private LaunchSession copiedSession;
    private DateTime addressCopiedUntil;
    private GenerationOverview generation;
    private NotifyIcon trayIcon;
    private ToolStripItem trayExit;
    private enum Notice { Ready, Failed, Generated }
    private readonly Queue<KeyValuePair<LaunchSession, Notice>> notifications = new Queue<KeyValuePair<LaunchSession, Notice>>();
    private LaunchSession currentNotification;
    private Notice currentNotice;
    private DateTime nextNotification;
    private bool exitFromTray;
    private List<LaunchSession> trayExitSessions;
    private readonly Dictionary<LaunchSession, string> trayExitFailures = new Dictionary<LaunchSession, string>();
    private readonly Dictionary<LaunchSession, string> pollingFailures = new Dictionary<LaunchSession, string>();
    private DateTime trayExitDeadline;
    private bool showingError;
    private string updateError;
    internal EventWaitHandle ActivationSignal { get; set; }
    internal bool StartFromLogon { get; set; }
    private int nextSessionNumber;
    private bool savingBatch;
    private LauncherState state;
    private LaunchSettings launchSettings;
    private readonly LauncherPreferences preferences;
    private BatchFile source;
    private string command = "";
    private List<ArgumentToken> tokens;
    private string readError, parseError, settingsError, preferencesError, launchSettingsError;
    private bool fillingGrid, splitterRestored;
    private int displayedCategory = -1;
    private FormWindowState lastVisibleWindowState;

    private TextBox path, search;
    private ComboBox group;
    private ComboBox installationChoice, profileChoice, parameterProfileChoice;
    private CheckBox favoritesOnly, enabledOnly;
    private readonly HashSet<ArgumentOption> changedOptions = new HashSet<ArgumentOption>();
    private SplitContainer split;
    private ArgumentList grid;
    private Label status, resultCount, detailName, detailStatus;
    private RichTextBox detailDescription;
    private TextBox detailValue;
    private Control detailValueFrame;
    private ArgumentOption describedOption;
    private Button toggle, edit, launchButton;
    private Button previousArguments, newSessionButton, loadProfile, saveProfileChanges;
    private Control launchPage, sessionsPage, parametersPage, journalPage;
    private CustomizationPage customizationPage;
    private SessionTabs sessionTabs;
    private Control journalGroup;
    private Panel journalConsole;
    private readonly Dictionary<TabPage, LaunchJournal> journalPanes = new Dictionary<TabPage, LaunchJournal>();
    private readonly HashSet<LaunchSession> pendingSessionCleanup = new HashSet<LaunchSession>();
    private Label emptyJournal;
    private RadioButton homeTab, sessionsTab, parametersTab, journalTab, customizationTab;

    internal MainForm()
    {
        Text = "Лаунчер Stable Diffusion";
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(24, 31, 43);
        ForeColor = Theme.Text;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = DefaultWindowSize;
        MinimumSize = MinimumWindowSize;
        DoubleBuffered = true;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        Theme.SetWindowIcon(this);

        try { launchSettings = LaunchSettings.Read(); }
        catch (Exception exception)
        {
            launchSettings = new LaunchSettings();
            launchSettingsError = exception.Message;
        }
        BuildTrayIcon();

        try { preferences = LauncherPreferences.Read(); }
        catch (Exception exception)
        {
            preferences = new LauncherPreferences();
            preferencesError = exception.Message;
        }
        BuildLayout();

        try { state = LauncherState.Read(); }
        catch (Exception exception)
        {
            state = new LauncherState();
            settingsError = exception.Message;
        }
        ReadSource(false);
        launchSettings.Remember(state.Path);
        RefreshLaunchChoices();
        TryAction(() =>
        {
            foreach (LaunchSession session in LaunchSession.RestoreAll(state.Path)) AddSessionTab(session, false);
            nextSessionNumber = sessionTabs.TabCount;
        });
        launchTimer.Tick += (sender, args) => UpdateLauncher();
        interfaceSaveTimer.Tick += (sender, args) => { if (!resizingWindow) SaveInterfacePreferences(); };
        Shown += (sender, args) =>
        {
            UpdateLaunch();
            TabPage active = sessionTabs.TabPages.Cast<TabPage>().LastOrDefault(page => ((LaunchSession)page.Tag).IsActive);
            if (active != null) sessionTabs.SelectedTab = active;
            launchTimer.Start();
            if (StartFromLogon && launchSettings.StartAtLogon) StartLogonSession();
        };
    }

    private void UpdateLauncher()
    {
        if (showingError || resizingWindow) return;
        try
        {
            if (ActivationSignal?.WaitOne(0) == true && !exitFromTray) RestoreFromTray();
            UpdateLaunch();
            if (CheckTrayExit()) return;
            UpdateGeneration();
            UpdateResources();
            if (customizationTab.Checked) customizationPage.RefreshChoices();
            ShowNextNotification();
            updateError = null;
        }
        catch (Exception exception)
        {
            if (exitFromTray) FailTrayExit(exception.Message);
            else if (updateError != exception.Message)
            {
                updateError = exception.Message;
                ShowLauncherError(exception.Message);
            }
        }
    }

    private void BuildLayout()
    {
        var root = Theme.Table(2, 2);
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 184));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(root);
        titleBar = new WindowTitleBar(this);
        root.Controls.Add(titleBar, 0, 0);
        root.SetColumnSpan(titleBar, 2);

        var navigation = Theme.Table(1, 6);
        navigation.AccessibleName = "Разделы лаунчера";
        navigation.Padding = new Padding(10, 14, 10, 10);
        navigation.BackColor = Theme.Background;
        navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 5; i++) navigation.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        navigation.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        navigation.Paint += (sender, args) =>
        {
            using (var border = new Pen(Theme.Border))
                args.Graphics.DrawLine(border, navigation.Width - 1, 0, navigation.Width - 1, navigation.Height);
        };
        homeTab = new NavigationButton("Главная", NavigationIcon.Home);
        sessionsTab = new NavigationButton("Сеансы", NavigationIcon.Sessions);
        journalTab = new NavigationButton("Журнал", NavigationIcon.Journal);
        customizationTab = new NavigationButton("Кастомизация", NavigationIcon.Customization);
        parametersTab = new NavigationButton("Параметры", NavigationIcon.Parameters);
        navigation.Controls.Add(homeTab, 0, 0);
        navigation.Controls.Add(sessionsTab, 0, 1);
        navigation.Controls.Add(journalTab, 0, 2);
        navigation.Controls.Add(customizationTab, 0, 3);
        navigation.Controls.Add(parametersTab, 0, 4);
        root.Controls.Add(navigation, 0, 1);

        var pages = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        parametersPage = BuildParameters();
        launchPage = BuildLaunchPage();
        sessionsPage = BuildSessionsPage();
        journalPage = BuildJournalPage();
        customizationPage = new CustomizationPage(() => state.Path, CustomizationSessions, ApplyCustomization);
        pages.Controls.Add(parametersPage);
        pages.Controls.Add(launchPage);
        pages.Controls.Add(sessionsPage);
        pages.Controls.Add(journalPage);
        pages.Controls.Add(customizationPage);
        root.Controls.Add(pages, 1, 1);
        homeTab.CheckedChanged += (sender, args) => { if (homeTab.Checked) SelectPage(launchPage); };
        sessionsTab.CheckedChanged += (sender, args) => { if (sessionsTab.Checked) SelectPage(sessionsPage); };
        parametersTab.CheckedChanged += (sender, args) => { if (parametersTab.Checked) SelectPage(parametersPage); };
        journalTab.CheckedChanged += (sender, args) => { if (journalTab.Checked) SelectPage(journalPage); };
        customizationTab.CheckedChanged += (sender, args) => { if (customizationTab.Checked) SelectPage(customizationPage); };
        homeTab.Checked = true;

        KeyDown += (sender, args) =>
        {
            if (args.Control && args.KeyCode == Keys.F)
            {
                if (journalTab.Checked)
                {
                    if (sessionTabs.SelectedTab != null) journalPanes[sessionTabs.SelectedTab].FocusSearch();
                }
                else if (customizationTab.Checked) customizationPage.FocusSearch();
                else
                {
                    parametersTab.Checked = true;
                    search.Focus();
                }
            }
            else if (args.Control && args.KeyCode == Keys.S && parametersTab.Checked) SaveBatch(false);
            else if (args.Control && args.KeyCode == Keys.S && customizationTab.Checked) customizationPage.Save();
            else if (args.Control && args.KeyCode == Keys.D && parametersTab.Checked) ChangeFavorite(CurrentOption);
            else if (args.Control && args.KeyCode == Keys.W && journalTab.Checked && sessionTabs.SelectedTab != null)
                RequestSessionClose(sessionTabs.SelectedTab);
            else if (args.KeyCode == Keys.F3 && journalTab.Checked && sessionTabs.SelectedTab != null)
                journalPanes[sessionTabs.SelectedTab].FindNext();
            else if (args.Control && args.KeyCode == Keys.Enter) LaunchOrOpen();
            else if (args.Control && args.KeyCode == Keys.Tab)
            {
                var views = new[] { homeTab, sessionsTab, journalTab, customizationTab, parametersTab };
                int current = Array.FindIndex(views, tab => tab.Checked);
                views[(current + (args.Shift ? views.Length - 1 : 1)) % views.Length].Checked = true;
            }
            else return;
            args.SuppressKeyPress = true;
        };
    }

    private void SelectPage(Control page)
    {
        if (activePage == page) return;
        if (activePage == parametersPage)
        {
            grid.ShowCellToolTips = false;
            RememberSplitter();
            splitterRestored = false;
        }
        activePage = page;
        Control pages = page.Parent;
        pages.SuspendLayout();
        try
        {
            launchPage.Visible = page == launchPage;
            sessionsPage.Visible = page == sessionsPage;
            parametersPage.Visible = page == parametersPage;
            journalPage.Visible = page == journalPage;
            customizationPage.Visible = page == customizationPage;
        }
        finally { pages.ResumeLayout(true); }
        if (page == parametersPage)
        {
            grid.ShowCellToolTips = true;
            RestoreSplitter();
            search.Focus();
        }
        if (page == customizationPage) customizationPage.LoadSelection();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Rectangle bounds = preferences.WindowBounds;
        Rectangle area = (bounds.IsEmpty ? Screen.FromHandle(Handle) : Screen.FromRectangle(bounds)).WorkingArea;
        Size minimum = ScaleWindowSize(MinimumWindowSize);
        Size fallback = ScaleWindowSize(DefaultWindowSize);
        var preferred = new Size(bounds.Width >= minimum.Width ? bounds.Width : fallback.Width,
            bounds.Height >= minimum.Height ? bounds.Height : fallback.Height);
        var position = bounds.IsEmpty ? new Point(area.Left + (area.Width - preferred.Width) / 2,
            area.Top + (area.Height - preferred.Height) / 2) : bounds.Location;
        MinimumSize = new Size(Math.Min(minimum.Width, area.Width), Math.Min(minimum.Height, area.Height));
        Bounds = FitBounds(position, preferred, MinimumSize, area);
        normalFrameSize = Size;
        if (preferences.Maximized) WindowState = FormWindowState.Maximized;
    }

    private Size ScaleWindowSize(Size size)
    {
        return new Size((int)Math.Round(size.Width * DeviceDpi / 96.0), (int)Math.Round(size.Height * DeviceDpi / 96.0));
    }

    private static Rectangle FitBounds(Point position, Size preferred, Size minimum, Rectangle area)
    {
        int width = Math.Min(Math.Max(minimum.Width, preferred.Width), area.Width);
        int height = Math.Min(Math.Max(minimum.Height, preferred.Height), area.Height);
        int x = Math.Max(area.Left, Math.Min(position.X, area.Right - width));
        int y = Math.Max(area.Top, Math.Min(position.Y, area.Bottom - height));
        return new Rectangle(x, y, width, height);
    }

    private void RestoreSplitter()
    {
        if (splitterRestored) return;
        parametersPage.PerformLayout();
        int available = split.ClientSize.Width - split.SplitterWidth;
        if (available < split.Panel1MinSize + split.Panel2MinSize) return;
        int left = (int)Math.Round(available * preferences.SplitFraction);
        split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(left, available - split.Panel2MinSize));
        splitterRestored = true;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        RememberFrameSize();
        UpdateWindowFrame();
        if (WindowState != FormWindowState.Minimized)
        {
            lastVisibleWindowState = WindowState;
            if (Visible && trayIcon != null) trayIcon.Visible = false;
        }
        else if (trayIcon != null && sessionTabs != null && HasCurrentSessions())
            trayIcon.Visible = true;
    }

    private void RememberFrameSize()
    {
        if (!IsHandleCreated || titleBar == null) return;
        FormWindowState current = WindowState;
        FormWindowState previous = frameState;
        frameState = current;
        if (current != FormWindowState.Normal || restoringFrameSize) return;
        if (previous == FormWindowState.Normal || normalFrameSize.IsEmpty)
        {
            normalFrameSize = Size;
            return;
        }

        // Check the final size after the host has finished processing the restore messages.
        Size expected = normalFrameSize;
        restoringFrameSize = true;
        BeginInvoke((Action)(() =>
        {
            try
            {
                if (!IsDisposed && WindowState == FormWindowState.Normal)
                {
                    if (Size != expected && WindowFrame.HasAddedFrame(Handle, expected, Size)) Size = expected;
                    normalFrameSize = Size;
                }
            }
            finally { restoringFrameSize = false; }
            if (activePage == parametersPage) RestoreSplitter();
        }));
    }

    protected override Size SizeFromClientSize(Size clientSize)
    {
        return clientSize;
    }

    protected override void SetClientSizeCore(int width, int height)
    {
        SetBounds(Left, Top, width, height, BoundsSpecified.Size);
    }

    private void UpdateWindowFrame()
    {
        titleBar?.UpdateActions();
        if (!IsHandleCreated || WindowState == FormWindowState.Minimized) return;
        int edge = WindowState == FormWindowState.Normal ? Math.Max(5, (int)Math.Round(6 * DeviceDpi / 96.0)) : 0;
        if (Padding.Left != edge) Padding = new Padding(edge);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            // On a size change the window manager can retain the existing client image.
            parameters.ClassStyle &= ~0x0003; // CS_HREDRAW | CS_VREDRAW
            return parameters;
        }
    }

    private void EndWindowResize(bool performLayout)
    {
        if (!resizingWindow) return;
        resizingWindow = false;
        ResumeLayout(performLayout);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (e.Cancel) return;
        SaveInterfacePreferences();
        if (e.CloseReason != CloseReason.UserClosing) return;
        if (exitFromTray)
        {
            e.Cancel = trayExitSessions != null;
            return;
        }
        if (!HasCurrentSessions()) return;
        e.Cancel = true;
        HideToTray();
    }

    private bool HasCurrentSessions()
    {
        return sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag)
            .Any(session => session.IsActive || session.RecoveryDue.HasValue);
    }

    private void HideToTray()
    {
        trayIcon.Visible = true;
        ShowInTaskbar = false;
        Hide();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        WindowFrame.UseSquareCorners(Handle);
        UpdateWindowFrame();
        RefreshHotkey();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        EndWindowResize(false);
        ReleaseHotkey();
        base.OnHandleDestroyed(e);
    }

    private void ReleaseHotkey()
    {
        if (hotkeyWindow == IntPtr.Zero) return;
        UnregisterHotKey(hotkeyWindow, SessionHotkey);
        hotkeyWindow = IntPtr.Zero;
    }

    private bool RefreshHotkey()
    {
        if (launchSettings?.GlobalHotkey != true)
        {
            ReleaseHotkey();
            return true;
        }
        if (!IsHandleCreated || hotkeyWindow != IntPtr.Zero) return true;
        if (!RegisterHotKey(Handle, SessionHotkey, 0x4003, (uint)Keys.S)) return false;
        hotkeyWindow = Handle;
        return true;
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == 0x0312 && message.WParam.ToInt64() == SessionHotkey && hotkeyWindow != IntPtr.Zero && !exitFromTray)
        {
            var session = SelectedSession;
            if (session?.Address != null) OpenBrowser(session);
            else if (session != null) OpenJournal(session);
            else RestoreFromTray();
            return;
        }
        switch (message.Msg)
        {
            case 0x0214: // WM_SIZING
                if (!resizingWindow)
                {
                    // Keep the child windows in place while the native sizing loop updates the frame.
                    resizingWindow = true;
                    SuspendLayout();
                }
                break;
            case 0x0232: // WM_EXITSIZEMOVE
                EndWindowResize(true);
                break;
            // Keep the native window styles for snapping and the system menu, with a full client surface.
            case 0x0083:
            case 0x0085:
                message.Result = IntPtr.Zero;
                return;
            case 0x0086:
                message.Result = new IntPtr(1);
                return;
            case 0x0084:
                Point cursor = PointToClient(WindowFrame.ReadScreenPoint(message.LParam));
                int edge = WindowState == FormWindowState.Normal ? Padding.Left : 0;
                message.Result = new IntPtr(WindowFrame.ResizeHit(ClientRectangle, cursor, edge));
                return;
            case 0x0024:
                base.WndProc(ref message);
                WindowFrame.LimitMaximize(message);
                return;
        }
        base.WndProc(ref message);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        launchTimer.Dispose();
        searchTimer.Dispose();
        interfaceSaveTimer.Dispose();
        ContextMenuStrip trayMenu = trayIcon.ContextMenuStrip;
        trayIcon.ContextMenuStrip = null;
        trayIcon.Visible = false;
        trayIcon.Dispose();
        trayMenu?.Dispose();
        if (resourceTask == null || resourceTask.IsCompleted) resourceSampler.Dispose();
        else resourceTask.ContinueWith(task => resourceSampler.Dispose(), TaskScheduler.Default);
        foreach (TabPage page in sessionTabs.TabPages) ((LaunchSession)page.Tag).Dispose();
        base.OnFormClosed(e);
    }

    private void BuildTrayIcon()
    {
        var menu = Theme.Menu();
        menu.Items.Add("Открыть лаунчер", null, (sender, args) => RestoreFromTray());
        trayExit = menu.Items.Add("Выйти из лаунчера", null, (sender, args) => ExitFromTray());
        menu.Items.Add(new ToolStripSeparator());
        var sessions = new ToolStripMenuItem("Активные сеансы");
        menu.Items.Add(sessions);
        var notify = new ToolStripMenuItem("Уведомления Windows") { Checked = launchSettings.Notifications };
        notify.Click += (sender, args) => TryAction(() =>
        {
            launchSettings.Notifications = !launchSettings.Notifications;
            PersistLaunchSettings();
            notify.Checked = launchSettings.Notifications;
            if (!notify.Checked) notifications.Clear();
        });
        menu.Items.Add(notify);
        menu.Opening += (sender, args) =>
        {
            foreach (ToolStripItem item in sessions.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
            foreach (TabPage page in sessionTabs.TabPages)
            {
                var session = (LaunchSession)page.Tag;
                if (!session.IsActive) continue;
                var entry = new ToolStripMenuItem(session.Caption);
                entry.DropDownItems.Add("Открыть WebUI", null, (item, click) => OpenBrowser(session)).Enabled = session.Address != null;
                entry.DropDownItems.Add("Открыть журнал", null, (item, click) => OpenJournal(session));
                entry.DropDownItems.Add("Остановить", null, (item, click) => StopLaunch(session, false)).Enabled = session.CanStop;
                entry.DropDownItems.Add("Перезапустить", null, (item, click) => StopLaunch(session, true)).Enabled = session.CanStop;
                sessions.DropDownItems.Add(entry);
            }
            sessions.Enabled = !exitFromTray && sessions.DropDownItems.Count > 0;
        };
        trayIcon = new NotifyIcon { Text = "Лаунчер Stable Diffusion", Icon = Icon, ContextMenuStrip = menu };
        trayIcon.DoubleClick += (sender, args) => RestoreFromTray();
        trayIcon.BalloonTipClicked += (sender, args) =>
        {
            LaunchSession session = currentNotification;
            currentNotification = null;
            if (session == null) return;
            if (currentNotice == Notice.Generated)
            {
                TryAction(() => OpenImageDirectory(SessionTools.LatestImageDirectory(session)));
                return;
            }
            OpenJournal(session);
            if (session.Address != null) OpenBrowser(session);
        };
    }

    private void ExitFromTray()
    {
        if (exitFromTray) return;
        exitFromTray = true;
        trayExit.Enabled = false;
        trayExit.Text = "Завершение сеансов…";
        trayIcon.Text = "Завершение сеансов Stable Diffusion";
        launchButton.Enabled = false;
        notifications.Clear();
        currentNotification = null;
        trayExitDeadline = DateTime.UtcNow.AddSeconds(20);
        trayExitSessions = new List<LaunchSession>();
        trayExitFailures.Clear();
        foreach (TabPage page in sessionTabs.TabPages)
        {
            var session = (LaunchSession)page.Tag;
            try
            {
                if (session.StopForExit()) trayExitSessions.Add(session);
            }
            catch (Exception exception)
            {
                trayExitFailures[session] = exception.Message;
                journalPanes[page].Append(new[] { new LogLine("[Лаунчер] Не удалось остановить сеанс. " + exception.Message, true) });
            }
        }
    }

    private bool CheckTrayExit()
    {
        if (trayExitSessions == null) return false;
        trayExitSessions.RemoveAll(session =>
        {
            if (trayExitFailures.ContainsKey(session)) return true;
            try { return !session.HasProcesses(); }
            catch (Exception exception)
            {
                trayExitFailures[session] = exception.Message;
                return true;
            }
        });
        if (trayExitSessions.Count == 0)
        {
            if (trayExitFailures.Count > 0)
            {
                FailTrayExit();
                return false;
            }
            trayExitSessions = null;
            Close();
            return IsDisposed;
        }
        if (DateTime.UtcNow < trayExitDeadline) return false;
        foreach (LaunchSession session in trayExitSessions)
            trayExitFailures[session] = "Завершение процесса не подтверждено.";
        FailTrayExit();
        return false;
    }

    private void FailTrayExit(string reason = null)
    {
        trayExitSessions = null;
        exitFromTray = false;
        trayExit.Enabled = true;
        trayExit.Text = "Выйти из лаунчера";
        trayIcon.Text = "Лаунчер Stable Diffusion";
        launchButton.Enabled = true;
        if (trayExitFailures.Count > 0) OpenJournal(trayExitFailures.Keys.First());
        string details = string.Join("\n", trayExitFailures.Select(item => "• " + item.Key.Caption + " — " + item.Value));
        ShowLauncherError("Не удалось завершить работу лаунчера.\n\n" +
            string.Join("\n", new[] { reason, details }.Where(value => !string.IsNullOrEmpty(value))));
    }

    private void OpenJournal(LaunchSession session)
    {
        RestoreFromTray();
        TabPage page = FindSessionTab(session);
        if (page == null) return;
        sessionTabs.SelectedTab = page;
        journalTab.Checked = true;
    }

    private void QueueNotification(LaunchSession session)
    {
        if (exitFromTray || session.RecoveryDue.HasValue || !session.Announce || session.AnnouncedPhase == session.Phase ||
            (session.Phase != LaunchPhase.Ready && session.Phase != LaunchPhase.Failed)) return;
        session.AnnouncedPhase = session.Phase;
        if (launchSettings.Notifications && (!Visible || WindowState == FormWindowState.Minimized))
            notifications.Enqueue(new KeyValuePair<LaunchSession, Notice>(session,
                session.Phase == LaunchPhase.Ready ? Notice.Ready : Notice.Failed));
    }

    private void ShowNextNotification()
    {
        if (notifications.Count == 0 || DateTime.UtcNow < nextNotification) return;
        if (Visible && WindowState != FormWindowState.Minimized)
        {
            notifications.Clear();
            return;
        }
        while (notifications.Count > 0)
        {
            var pending = notifications.Peek();
            if (pending.Value != Notice.Generated ||
                launchSettings.GenerationNotifications && pending.Key.IsActive && pending.Key.Generation?.Busy == false) break;
            notifications.Dequeue();
        }
        if (notifications.Count == 0) return;
        var notification = notifications.Dequeue();
        currentNotification = notification.Key;
        currentNotice = notification.Value;
        nextNotification = DateTime.UtcNow.AddSeconds(12);
        trayIcon.Visible = true;
        string title = currentNotice == Notice.Generated ? "Генерация завершена" :
            currentNotice == Notice.Ready ? "Stable Diffusion готова" : "Ошибка сеанса Stable Diffusion";
        string content = currentNotification.Caption;
        if (currentNotice == Notice.Failed && !string.IsNullOrEmpty(currentNotification.LastFailure))
            content += "\n" + currentNotification.LastFailure;
        if (content.Length > 245) content = content.Substring(0, 244) + "…";
        trayIcon.ShowBalloonTip(10000, title, content,
            currentNotice == Notice.Failed ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        if (!Visible)
        {
            ShowInTaskbar = true;
            Show();
        }
        if (WindowState == FormWindowState.Minimized) WindowState = lastVisibleWindowState;
        trayIcon.Visible = false;
        Activate();
    }

    private Control BuildLaunchPage()
    {
        var panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Background };
        var layout = Theme.Table(1, 1);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var center = new Panel { Anchor = AnchorStyles.None, Margin = Padding.Empty, Size = new Size(480, 72) };

        var controls = Theme.Table(2, 1);
        controls.Dock = DockStyle.Top;
        controls.Height = 72;
        controls.AccessibleName = "Управление выбранным сеансом";
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var launch = Theme.Button("Запустить Stable Diffusion", LaunchOrOpen, true);
        launchButton = launch;
        launch.AutoSize = false;
        launch.Dock = DockStyle.Fill;
        launch.Margin = Padding.Empty;
        launch.Font = new Font("Segoe UI", 15, FontStyle.Bold);
        launch.FlatAppearance.BorderSize = 0;
        launch.SizeChanged += (sender, args) => RoundHomeButton(launch);
        RoundHomeButton(launch);
        controls.Controls.Add(launch, 0, 0);

        var actions = Theme.Table(1, 3);
        homeActions = actions;
        actions.Dock = DockStyle.None;
        actions.Anchor = AnchorStyles.Right;
        actions.Size = new Size(34, 72);
        actions.Margin = new Padding(10, 0, 0, 0);
        actions.Visible = false;
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        actions.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        homeActionHints = new ToolTip();
        actions.Disposed += (sender, args) => homeActionHints.Dispose();
        homeStop = Theme.IconButton("Остановить", () => StopHomeSession(false), homeActionHints,
            (graphics, pen) => graphics.DrawRectangle(pen, -5, -5, 10, 10));
        homeRestart = Theme.IconButton("Перезапустить", () => StopHomeSession(true), homeActionHints, DrawHomeRestart);
        homeStopAfterGeneration = Theme.IconButton("Остановить после генерации", ToggleHomeStopAfterGeneration, homeActionHints, DrawHomeSchedule);
        int row = 0;
        foreach (Button button in new[] { homeStop, homeRestart, homeStopAfterGeneration })
        {
            button.Dock = DockStyle.Fill;
            button.Margin = row < 2 ? new Padding(0, 0, 0, 3) : Padding.Empty;
            button.CausesValidation = false;
            button.SizeChanged += (sender, args) => RoundHomeButton(button);
            RoundHomeButton(button);
            actions.Controls.Add(button, 0, row++);
        }
        controls.Controls.Add(actions, 1, 0);

        homeSessions = new HomeSessionList();
        homeSessions.Visible = false;
        homeSessions.SessionSelected += session =>
        {
            TabPage tab = FindSessionTab(session);
            if (tab != null && sessionTabs.SelectedTab != tab) sessionTabs.SelectedTab = tab;
        };
        homeSessions.AddressClicked += session => TryAction(() => CopyHomeSessionAddress(session));
        center.Controls.Add(homeSessions);
        center.Controls.Add(controls);
        homeSessions.SizeChanged += (sender, args) => center.Height = controls.Height + homeSessions.Height;
        controls.SizeChanged += (sender, args) => center.Height = controls.Height + homeSessions.Height;

        layout.Controls.Add(center, 0, 0);
        panel.Controls.Add(layout);
        return panel;
    }

    private void RoundHomeButton(Button button)
    {
        int width = button.Width, height = button.Height;
        int corner = Math.Min(LogicalToDeviceUnits(10), Math.Min(width, height));
        if (corner < 2) return;
        using (var outline = new GraphicsPath())
        {
            outline.AddArc(0, 0, corner, corner, 180, 90);
            outline.AddArc(width - corner, 0, corner, corner, 270, 90);
            outline.AddArc(width - corner, height - corner, corner, corner, 0, 90);
            outline.AddArc(0, height - corner, corner, corner, 90, 90);
            outline.CloseFigure();
            button.Region = new Region(outline);
        }
    }

    private static void DrawHomeRestart(Graphics graphics, Pen pen)
    {
        graphics.DrawArc(pen, -6, -6, 12, 12, 33, 284);
        graphics.DrawLines(pen, new[] { new Point(4, -8), new Point(4, -4), new Point(0, -4) });
    }

    private void DrawHomeSchedule(Graphics graphics, Pen pen)
    {
        if ((homeSession?.Deferred ?? DeferredAction.None) != DeferredAction.None)
        {
            graphics.DrawLine(pen, -5, -5, 5, 5);
            graphics.DrawLine(pen, -5, 5, 5, -5);
            return;
        }
        graphics.DrawEllipse(pen, -7, -7, 14, 14);
        graphics.DrawLines(pen, new[] { new Point(0, -4), Point.Empty, new Point(4, 2) });
    }

    private void NameHomeAction(Button button, string name)
    {
        if (button.AccessibleName == name) return;
        button.AccessibleName = name;
        homeActionHints.SetToolTip(button, name);
        button.Invalidate();
    }

    private void StopHomeSession(bool restart)
    {
        if (homeSession?.CanStop == true) StopLaunch(homeSession, restart);
    }

    private bool CanChangeHomeStopSchedule(LaunchSession session)
    {
        return !exitFromTray && session?.CanStop == true && session.CanGenerate &&
            (session.Deferred != DeferredAction.None || session.Generation?.Busy == true);
    }

    private void ToggleHomeStopAfterGeneration()
    {
        LaunchSession session = homeSession;
        if (!CanChangeHomeStopSchedule(session)) return;
        TryAction(() =>
        {
            session.Defer(session.Deferred == DeferredAction.None ? DeferredAction.Stop : DeferredAction.None);
            UpdateHomeButton();
        });
    }

    private void CopyHomeSessionAddress(LaunchSession session)
    {
        Uri address = session.Address;
        if (address == null) return;
        Clipboard.SetText(address.AbsoluteUri);
        copiedSession = session;
        addressCopiedUntil = DateTime.UtcNow.AddSeconds(2);
        UpdateHomeButton();
    }

    private Control BuildSessionsPage()
    {
        var page = new LaunchPane();
        var content = Theme.Table(1, 2);
        content.Padding = new Padding(22, 13, 22, 21);
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.Controls.Add(BuildLaunchChoices(), 0, 0);
        resources = new ResourceOverview(preferences);
        resources.LayoutChanged += () => { interfaceSaveTimer.Stop(); interfaceSaveTimer.Start(); };
        resources.OpenSession += OpenJournal;
        resources.SessionSelected += session =>
        {
            TabPage page = FindSessionTab(session);
            if (page != null) sessionTabs.SelectedTab = page;
        };
        resources.CloseSession += session =>
        {
            TabPage page = FindSessionTab(session);
            if (page != null) RequestSessionClose(page);
        };
        content.Controls.Add(resources, 0, 1);
        page.Controls.Add(content);
        return page;
    }

    private void UpdateGeneration()
    {
        if (exitFromTray) return;
        bool visible = Visible && WindowState != FormWindowState.Minimized;
        bool alert = launchSettings.Notifications && launchSettings.GenerationNotifications;
        LaunchSession selected = SelectedSession;
        foreach (TabPage page in sessionTabs.TabPages.Cast<TabPage>().ToArray())
        {
            var session = (LaunchSession)page.Tag;
            if (session.Phase != LaunchPhase.Ready || !session.UsesGenerationApi) continue;
            bool showingProgress = visible && (sessionsTab.Checked || homeTab.Checked || journalTab.Checked && session == selected);
            if (!alert && !showingProgress && session.Deferred == DeferredAction.None) continue;
            if (session.PollGeneration() && alert && !visible &&
                !notifications.Any(item => item.Key == session && item.Value == Notice.Generated))
                notifications.Enqueue(new KeyValuePair<LaunchSession, Notice>(session, Notice.Generated));
            DeferredAction action = session.TakeIdleAction();
            if (action != DeferredAction.None) StopLaunch(session, action == DeferredAction.Restart);
        }
        if (visible && journalTab.Checked) UpdateGenerationPanel(SelectedSession);
    }

    private void UpdateGenerationPanel(LaunchSession session)
    {
        bool interrupt = !exitFromTray && session?.CanGenerate == true &&
            session.Generation?.Busy == true && !interrupting.Contains(session);
        generation.UpdateSession(session, interrupt);
    }

    private async void InterruptSelectedGeneration()
    {
        var session = SelectedSession;
        if (exitFromTray || session?.CanGenerate != true || !interrupting.Add(session)) return;
        UpdateGenerationPanel(session);
        try { await session.InterruptGeneration(); }
        catch (Exception exception) { ShowLauncherError(exception.Message); }
        finally
        {
            interrupting.Remove(session);
            if (!IsDisposed) UpdateGenerationPanel(SelectedSession);
        }
    }

    private Control BuildLaunchChoices()
    {
        var choices = Theme.Table(5, 2);
        choices.Margin = new Padding(0, 0, 0, 8);
        choices.Padding = new Padding(0, 8, 0, 0);
        choices.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        choices.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        choices.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        installationChoice = FilterBox("Установка Stable Diffusion");
        profileChoice = FilterBox("Профиль запуска");
        installationChoice.Anchor = profileChoice.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        installationChoice.Margin = new Padding(0, 0, 16, 0);
        installationChoice.DropDownWidth = 520;
        installationChoice.SelectionChangeCommitted += (sender, args) =>
        {
            var item = (Installation)installationChoice.SelectedItem;
            TryAction(() => SelectInstallationFolder(Path.GetDirectoryName(item.BatchPath)));
            RefreshLaunchChoices();
        };
        profileChoice.SelectionChangeCommitted += (sender, args) => TryAction(() =>
        {
            launchSettings.SelectedProfile = (profileChoice.SelectedItem as StartupProfile)?.Name;
            PersistLaunchSettings();
            UpdateHomeButton();
        });
        choices.Controls.Add(FilterLabel("Установка"), 0, 0);
        choices.Controls.Add(installationChoice, 1, 0);
        choices.Controls.Add(FilterLabel("Профиль"), 2, 0);
        choices.Controls.Add(profileChoice, 3, 0);
        newSessionButton = Theme.ActionButton("Новый сеанс", () => SaveBatch(true), 144);
        newSessionButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        newSessionButton.MinimumSize = Size.Empty;
        newSessionButton.Margin = new Padding(16, 0, 0, 0);
        installationChoice.SizeChanged += (sender, args) => newSessionButton.Height = installationChoice.Height;
        newSessionButton.Height = installationChoice.Height;
        choices.Controls.Add(newSessionButton, 4, 0);
        return choices;
    }

    private void RefreshLaunchChoices()
    {
        installationChoice.BeginUpdate();
        try
        {
            installationChoice.Items.Clear();
            foreach (Installation installation in launchSettings.Installations) installationChoice.Items.Add(installation);
            installationChoice.SelectedItem = launchSettings.Find(state.Path);
        }
        finally { installationChoice.EndUpdate(); }
        RefreshProfileChoices();
        previousArguments.Enabled = launchSettings.Find(state.Path)?.PreviousArguments != null;
        UpdateHomeButton();
    }

    private void RefreshProfileChoices()
    {
        FillProfileChoice(profileChoice, "Из BAT-файла", launchSettings.SelectedProfile);
        FillProfileChoice(parameterProfileChoice, "Не выбран", launchSettings.SelectedParameterProfile);
        loadProfile.Enabled = saveProfileChanges.Enabled = parameterProfileChoice.SelectedItem is StartupProfile;
    }

    private void FillProfileChoice(ComboBox selector, string defaultItem, string name)
    {
        selector.BeginUpdate();
        try
        {
            selector.Items.Clear();
            selector.Items.Add(defaultItem);
            foreach (StartupProfile profile in launchSettings.Profiles) selector.Items.Add(profile);
            StartupProfile selected = launchSettings.Profiles.Find(profile => profile.Name == name);
            selector.SelectedItem = selected ?? (object)defaultItem;
        }
        finally { selector.EndUpdate(); }
    }

    private void UpdateResources()
    {
        bool sampleFailed = false;
        if (resourceTask != null)
        {
            if (!resourceTask.IsCompleted) return;
            if (resourceTask.Status == TaskStatus.RanToCompletion)
                resources.UpdateReadings(resourceTask.Result.Where(item => item.Session.IsActive).ToList());
            else if (resourceTask.IsFaulted)
            {
                _ = resourceTask.Exception;
                sampleFailed = true;
            }
            resourceTask = null;
        }
        bool monitorVisible = sessionsTab.Checked && Visible && WindowState != FormWindowState.Minimized;
        bool sampleDue = DateTime.UtcNow >= nextResourceSample;
        if (!sampleDue && !sampleFailed) return;
        var targets = sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag)
            .Where(session => session.IsActive).Select(session => new ResourceTarget(session)).ToList();
        if (sampleFailed && targets.Count > 0)
            resources.UpdateReadings(targets.Select(item => new SessionReading { Session = item.Session }).ToList());
        if (!sampleDue) return;
        nextResourceSample = DateTime.UtcNow.AddSeconds(monitorVisible ? 1 : 2);
        if (targets.Count == 0) resources.UpdateReadings(new SessionReading[0]);
        else resourceTask = Task.Run(() => resourceSampler.Sample(targets));
    }

    private Control BuildJournalPage()
    {
        var root = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Background,
            Margin = Padding.Empty, Padding = new Padding(22, 13, 22, 18) };
        emptyJournal = Theme.Label("Запусков пока не было", Theme.Muted);
        emptyJournal.AutoSize = false;
        emptyJournal.TextAlign = ContentAlignment.MiddleCenter;
        emptyJournal.Dock = DockStyle.Fill;
        root.Controls.Add(emptyJournal);

        var group = Theme.Table(1, 3);
        group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        group.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        group.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        group.RowStyles.Add(new RowStyle(SizeType.Absolute, 65));
        journalGroup = group;
        root.Controls.Add(journalGroup);

        sessionTabs = new SessionTabs
        {
            AccessibleName = "Сеансы Stable Diffusion", Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 4),
            DrawMode = TabDrawMode.OwnerDrawFixed, SizeMode = TabSizeMode.Fixed,
            ItemSize = new Size(236, 36), ShowToolTips = true
        };
        sessionTabs.CloseTab += RequestSessionClose;
        sessionTabs.SelectedIndexChanged += (sender, args) => ShowSelectedJournal();
        group.Controls.Add(sessionTabs, 0, 0);
        journalConsole = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = Theme.Background };
        group.Controls.Add(journalConsole, 0, 1);
        generation = new GenerationOverview(InterruptSelectedGeneration) { BackColor = Theme.Stripe };
        group.Controls.Add(generation, 0, 2);
        journalGroup.Visible = false;
        return root;
    }

    private void ShowSelectedJournal()
    {
        foreach (var pane in journalPanes)
            pane.Value.Visible = pane.Key == sessionTabs.SelectedTab;
        LaunchSession session = SelectedSession;
        if (generation != null) UpdateGenerationPanel(session);
        resources.SelectSession(session);
        emptyJournal.Visible = sessionTabs.TabCount == 0;
        journalGroup.Visible = sessionTabs.TabCount > 0;
        UpdateHomeButton();
    }

    private LaunchSession SelectedSession
    {
        get { return sessionTabs?.SelectedTab?.Tag as LaunchSession; }
    }

    private TabPage FindSessionTab(LaunchSession session)
    {
        return sessionTabs.TabPages.Cast<TabPage>().FirstOrDefault(page => page.Tag == session);
    }

    private void AddSessionTab(LaunchSession session, bool select)
    {
        var page = new TabPage(session.Caption)
        {
            Tag = session, ToolTipText = session.Caption, BackColor = Theme.Background, ForeColor = Theme.Text
        };
        var journal = new LaunchJournal(() => StopLaunch(session, false), () => StopLaunch(session, true),
            TryAction, () => OpenLog(session),
            kind => OpenResults(session, kind), menu => PopulateSessionMenu(session, menu));
        journalPanes.Add(page, journal);
        journalConsole.Controls.Add(journal);
        sessionTabs.TabPages.Add(page);
        if (select) sessionTabs.SelectedTab = page;
        ShowSelectedJournal();
    }

    private void RequestSessionClose(TabPage page)
    {
        if (exitFromTray) return;
        TryAction(() =>
        {
            var session = (LaunchSession)page.Tag;
            if (!session.IsActive) CloseSession(page);
            else
            {
                session.RequestClose();
                sessionTabs.Invalidate();
                UpdateLaunch();
            }
        });
    }

    private void CloseSession(TabPage page)
    {
        var session = (LaunchSession)page.Tag;
        if (session.IsActive) return;
        session.CloseTab();
        if (!session.CleanupFinished()) pendingSessionCleanup.Add(session);
        session.Dispose();
        pollingFailures.Remove(session);
        LaunchJournal journal = journalPanes[page];
        journalPanes.Remove(page);
        journal.Dispose();
        sessionTabs.TabPages.Remove(page);
        page.Dispose();
        ShowSelectedJournal();
    }

    private Control BuildParameters()
    {
        var root = Theme.Table(1, 2);
        var actionHints = new ToolTip();
        root.Disposed += (sender, args) => actionHints.Dispose();
        root.Padding = new Padding(22, 14, 22, 10);
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 98));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var installation = Theme.Panel(1, 3, Theme.Surface, new Padding(14, 6, 14, 5));
        installation.Margin = new Padding(0, 0, 0, 8);
        installation.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.FieldHeight));
        installation.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.FieldHeight));
        installation.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tools = Theme.Table(5, 1);
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 4; i++) tools.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Label folderLabel = Theme.Label("Папка программы", size: 10, style: FontStyle.Bold);
        folderLabel.Anchor = AnchorStyles.Left;
        tools.Controls.Add(folderLabel, 0, 0);
        tools.Controls.Add(Theme.ToolbarIconButton("Проверить установку…", CheckInstallation, actionHints, DrawInstallationCheck), 2, 0);
        tools.Controls.Add(Theme.ToolbarIconButton("Тест профилей…", ShowBenchmark, actionHints, DrawBenchmarkIcon), 3, 0);
        tools.Controls.Add(Theme.ToolbarIconButton("Автоматизация…", ShowAutomation, actionHints, DrawAutomationIcon), 4, 0);
        installation.Controls.Add(tools, 0, 0);
        path = Theme.TextBox("Папка Stable Diffusion", true);
        path.ReadOnly = true;
        installation.Controls.Add(Theme.PickerField(path, Browse, "Выбрать папку Stable Diffusion"), 0, 1);
        root.Controls.Add(installation, 0, 0);

        Color panelColor = Color.FromArgb(23, 30, 43);
        var configuration = Theme.Panel(1, 3, panelColor, new Padding(14, 8, 14, 1));
        configuration.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        configuration.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        configuration.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        configuration.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));

        var header = Theme.Table(9, 1);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Label heading = Theme.Label("Параметры запуска", size: 11, style: FontStyle.Bold);
        heading.Anchor = AnchorStyles.Left;
        heading.Margin = new Padding(0, 0, 14, 0);
        header.Controls.Add(heading, 0, 0);
        AddParameterProfileControls(header, actionHints);
        var wikiLink = new LinkLabel
        {
            Text = "Справочник WebUI", AutoSize = true, LinkColor = Theme.Accent, ActiveLinkColor = Theme.Text,
            VisitedLinkColor = Theme.Accent, Anchor = AnchorStyles.Right, Margin = new Padding(0, 0, 7, 0)
        };
        wikiLink.LinkClicked += (sender, args) => TryAction(() =>
        {
            using (Process.Start(new ProcessStartInfo(Wiki) { UseShellExecute = true })) { }
        });
        tools.Controls.Add(wikiLink, 1, 0);
        Button advisor = Theme.ToolbarIconButton("Советчик по настройкам", ShowAdvisor, actionHints, DrawAdvisorIcon);
        advisor.Margin = new Padding(12, 0, 0, 0);
        header.Controls.Add(advisor, 6, 0);
        header.Controls.Add(Theme.ToolbarIconButton("Проверить аргументы…", ShowArgumentChecks, actionHints, DrawArgumentsCheck), 7, 0);
        header.Controls.Add(Theme.ToolbarIconButton("Загрузить из BAT", Reload, actionHints, DrawLoadBatIcon), 8, 0);
        configuration.Controls.Add(header, 0, 0);

        split = new SplitContainer
        {
            AccessibleName = "Ширина списка и описания", Dock = DockStyle.Fill, Margin = Padding.Empty,
            Size = new Size(1000, 480), SplitterWidth = 13, SplitterDistance = 580, TabStop = true,
            Panel1MinSize = 325, Panel2MinSize = 285, BackColor = panelColor
        };
        split.Panel1.Controls.Add(BuildCatalog());
        split.Panel2.Controls.Add(BuildDetail());
        split.Paint += Theme.DrawSplitter;
        configuration.Controls.Add(split, 0, 1);

        var footer = Theme.Table(4, 1);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        status = Theme.Label("", Theme.Muted);
        status.AutoSize = false;
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Margin = new Padding(0, 0, 8, 0);
        footer.Controls.Add(status, 0, 0);
        previousArguments = Theme.ActionButton("Вернуть предыдущие…", RestorePreviousArguments, 198);
        footer.Controls.Add(previousArguments, 1, 0);
        footer.Controls.Add(Theme.ActionButton("Редактор аргументов…", EditRaw, 184), 2, 0);
        footer.Controls.Add(Theme.ActionButton("Сохранить параметры", () => SaveBatch(false), 184, true), 3, 0);
        configuration.Controls.Add(footer, 0, 2);
        root.Controls.Add(configuration, 0, 1);
        return root;
    }

    private void AddParameterProfileControls(TableLayoutPanel header, ToolTip hints)
    {
        header.Controls.Add(FilterLabel("Профиль"), 1, 0);
        parameterProfileChoice = FilterBox("Профиль во вкладке «Параметры»");
        parameterProfileChoice.SelectionChangeCommitted += (sender, args) => TryAction(() =>
        {
            launchSettings.SelectedParameterProfile = (parameterProfileChoice.SelectedItem as StartupProfile)?.Name;
            loadProfile.Enabled = saveProfileChanges.Enabled = parameterProfileChoice.SelectedItem is StartupProfile;
            PersistLaunchSettings();
        });
        header.Controls.Add(parameterProfileChoice, 2, 0);
        loadProfile = Theme.ToolbarIconButton("Загрузить в черновик", () => TryAction(LoadProfileIntoDraft), hints, DrawLoadProfileIcon);
        header.Controls.Add(loadProfile, 3, 0);
        saveProfileChanges = Theme.ToolbarIconButton("Сохранить изменения в профиль…", () => TryAction(SaveChangesToProfile),
            hints, DrawSaveProfileIcon);
        header.Controls.Add(saveProfileChanges, 4, 0);
        Button profiles = Theme.ToolbarIconButton("Профили…", () => { }, hints, DrawProfilesIcon);
        Theme.AttachMenu(profiles, PopulateProfilesMenu);
        header.Controls.Add(profiles, 5, 0);
    }

    private static void DrawInstallationCheck(Graphics graphics, Pen pen)
    {
        graphics.DrawPolygon(pen, new[]
        {
            new Point(-9, 7), new Point(-9, -7), new Point(-3, -7),
            new Point(0, -4), new Point(9, -4), new Point(9, 7)
        });
        DrawCheckMark(graphics, pen, 0, 2);
    }

    private static void DrawBenchmarkIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawArc(pen, -9, -8, 18, 18, 180, 180);
        graphics.DrawLine(pen, 0, 3, 4, -4);
        graphics.DrawLine(pen, -8, 6, 8, 6);
    }

    private static void DrawAutomationIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawPolygon(pen, new[]
        {
            new Point(-1, -9), new Point(-7, 1), new Point(-1, 1), new Point(-3, 9),
            new Point(7, -2), new Point(1, -2), new Point(4, -9)
        });
    }

    private static void DrawArgumentsCheck(Graphics graphics, Pen pen)
    {
        graphics.DrawRectangle(pen, -7, -9, 14, 18);
        graphics.DrawLine(pen, -4, -5, 4, -5);
        graphics.DrawLine(pen, -4, -2, 2, -2);
        DrawCheckMark(graphics, pen, 0, 4);
    }

    private static void DrawCheckMark(Graphics graphics, Pen pen, int x, int y)
    {
        graphics.DrawLines(pen, new[] { new Point(x - 3, y), new Point(x - 1, y + 2), new Point(x + 4, y - 3) });
    }

    private static void DrawProfilesIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawRectangle(pen, -8, -4, 13, 11);
        graphics.DrawLines(pen, new[] { new Point(-5, -8), new Point(9, -8), new Point(9, 3) });
        graphics.DrawLine(pen, -5, 0, 2, 0);
        graphics.DrawLine(pen, -5, 3, 0, 3);
    }

    private static void DrawLoadBatIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawLine(pen, 0, -9, 0, 2);
        graphics.DrawLines(pen, new[] { new Point(-4, -2), new Point(0, 2), new Point(4, -2) });
        graphics.DrawLines(pen, new[] { new Point(-8, 2), new Point(-8, 7), new Point(8, 7), new Point(8, 2) });
    }

    private static void DrawLoadProfileIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawLines(pen, new[]
        {
            new Point(-6, -4), new Point(-6, -8), new Point(2, -8), new Point(7, -3),
            new Point(7, 8), new Point(-6, 8), new Point(-6, 4)
        });
        graphics.DrawLines(pen, new[] { new Point(2, -8), new Point(2, -3), new Point(7, -3) });
        graphics.DrawLine(pen, -9, 0, 1, 0);
        graphics.DrawLines(pen, new[] { new Point(-2, -3), new Point(1, 0), new Point(-2, 3) });
    }

    private static void DrawSaveProfileIcon(Graphics graphics, Pen pen)
    {
        graphics.DrawPolygon(pen, new[]
        {
            new Point(-8, -8), new Point(4, -8), new Point(8, -4), new Point(8, 8), new Point(-8, 8)
        });
        graphics.DrawRectangle(pen, -4, -8, 7, 6);
        graphics.DrawRectangle(pen, -5, 1, 10, 7);
    }

    private static void DrawAdvisorIcon(Graphics graphics, Pen pen)
    {
        using (var bulb = new GraphicsPath())
        {
            bulb.AddBezier(-3, 5, -3, 1, -6, 1, -6, -3);
            bulb.AddBezier(-6, -3, -6, -10, 6, -10, 6, -3);
            bulb.AddBezier(6, -3, 6, 1, 3, 1, 3, 5);
            bulb.CloseFigure();
            graphics.DrawPath(pen, bulb);
        }
        graphics.DrawLine(pen, -2, 8, 2, 8);
    }

    private Control BuildCatalog()
    {
        var area = Theme.Table(1, 4);
        area.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        area.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        area.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        area.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var finder = Theme.Table(2, 1);
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        finder.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        finder.Controls.Add(FilterLabel("Поиск"), 0, 0);
        search = Theme.TextBox("Поиск по названию и описанию");
        search.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        finder.Controls.Add(search, 1, 0);
        area.Controls.Add(finder, 0, 0);

        group = FilterBox("Категория параметров");
        group.Items.Add("Все категории");
        foreach (string name in catalog.Select(option => option.Group).Distinct()) group.Items.Add(name);
        group.SelectedIndex = 0;
        var filters = Theme.Table(3, 1);
        filters.Padding = new Padding(0, 5, 0, 0);
        filters.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filters.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        favoritesOnly = CatalogFilter("Только избранное", ArgumentList.DrawFavorite);
        enabledOnly = CatalogFilter("Только включённые", ArgumentList.DrawStatus);
        group.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        filters.Controls.Add(group, 0, 0);
        filters.Controls.Add(favoritesOnly, 1, 0);
        filters.Controls.Add(enabledOnly, 2, 0);
        group.SizeChanged += (sender, args) => favoritesOnly.Height = enabledOnly.Height = group.Height;
        favoritesOnly.Height = enabledOnly.Height = group.Height;
        area.Controls.Add(filters, 0, 1);

        resultCount = Theme.Label("", Theme.Muted, 9);
        resultCount.Dock = DockStyle.Fill;
        resultCount.AutoSize = false;
        resultCount.AutoEllipsis = true;
        resultCount.TextAlign = ContentAlignment.MiddleLeft;
        area.Controls.Add(resultCount, 0, 2);

        grid = new ArgumentList();
        grid.CurrentCellChanged += (sender, args) => { if (!fillingGrid) ShowDetail(); };
        grid.CellClick += (sender, args) =>
        {
            if (args.RowIndex < 0) return;
            var option = grid.Rows[args.RowIndex].Tag as ArgumentOption;
            if (args.ColumnIndex == ArgumentList.EnabledColumn) ChangeSelection(option);
            else if (args.ColumnIndex == ArgumentList.FavoriteColumn) ChangeFavorite(option);
        };
        grid.CellDoubleClick += (sender, args) =>
        {
            if (args.RowIndex >= 0 && args.ColumnIndex == ArgumentList.ArgumentColumn
                && grid.Rows[args.RowIndex].Tag != null) ActivateOption();
        };
        grid.KeyDown += (sender, args) =>
        {
            if (args.KeyCode != Keys.Space && args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            if (args.KeyCode == Keys.Enter) ActivateOption();
            else if (grid.CurrentCell?.ColumnIndex == ArgumentList.FavoriteColumn) ChangeFavorite(CurrentOption);
            else ChangeSelection(CurrentOption);
        };
        area.Controls.Add(grid, 0, 3);

        searchTimer.Tick += (sender, args) => { if (!resizingWindow) FillGrid(); };
        search.TextChanged += (sender, args) => { searchTimer.Stop(); searchTimer.Start(); };
        group.SelectedIndexChanged += (sender, args) => { if (!group.DroppedDown) FillGrid(); };
        group.DropDownClosed += (sender, args) => { if (group.SelectedIndex != displayedCategory) FillGrid(); };
        return area;
    }

    private CheckBox CatalogFilter(string label, Action<Graphics, Rectangle, bool, bool> draw)
    {
        var filter = new CheckBox
        {
            AccessibleName = label, Appearance = Appearance.Button, FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface, ForeColor = Theme.Text, Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Cursor = Cursors.Hand, Size = new Size(34, group.Height), Margin = new Padding(7, 0, 0, 0)
        };
        filter.FlatAppearance.BorderColor = Theme.Border;
        filter.FlatAppearance.CheckedBackColor = Theme.Highlight;
        filter.FlatAppearance.MouseOverBackColor = Theme.Highlight;
        var hint = new ToolTip();
        hint.SetToolTip(filter, label);
        filter.Disposed += (sender, args) => hint.Dispose();
        filter.Paint += (sender, args) => draw(args.Graphics, filter.ClientRectangle, filter.Checked, true);
        filter.CheckedChanged += (sender, args) => FillGrid();
        return filter;
    }

    private static Label FilterLabel(string text)
    {
        Label label = Theme.Label(text, Theme.Muted);
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(0, 0, 9, 0);
        return label;
    }

    private static ComboBox FilterBox(string accessibleName)
    {
        return new DarkComboBox
        {
            AccessibleName = accessibleName,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty
        };
    }

    private Control BuildDetail()
    {
        var card = Theme.Table(1, 6);
        card.BackColor = Theme.Surface;
        card.Padding = new Padding(17, 16, 17, 12);
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        detailName = Theme.Label("");
        detailName.Font = new Font("Consolas", 13, FontStyle.Bold);
        detailName.Dock = DockStyle.Fill;
        detailName.AutoSize = false;
        detailName.AutoEllipsis = true;
        card.Controls.Add(detailName, 0, 0);
        detailStatus = Theme.Label("", Theme.Muted, 9);
        card.Controls.Add(detailStatus, 0, 1);
        detailDescription = Theme.DescriptionBox();
        detailDescription.Margin = new Padding(0, 0, 0, 10);
        card.Controls.Add(new ScrollTextHost(detailDescription), 0, 2);
        detailValue = Theme.TextBox("Текущее значение", true);
        detailValue.Multiline = true;
        detailValue.ReadOnly = true;
        detailValue.WordWrap = true;
        detailValue.ScrollBars = ScrollBars.Vertical;
        detailValue.Height = 45;
        detailValue.Dock = DockStyle.Top;
        detailValue.Margin = new Padding(0, 0, 0, 5);
        detailValueFrame = new ScrollTextHost(detailValue);
        card.Controls.Add(detailValueFrame, 0, 3);
        edit = Theme.ActionButton("Изменить значение", () => EditValue(CurrentOption), 184);
        edit.Margin = new Padding(0, 0, 0, 6);
        edit.Anchor = AnchorStyles.None;
        card.Controls.Add(edit, 0, 4);
        toggle = Theme.ActionButton("Включить", () => ChangeSelection(CurrentOption), 184, true);
        toggle.Margin = Padding.Empty;
        toggle.Anchor = AnchorStyles.None;
        card.Controls.Add(toggle, 0, 5);
        return card;
    }

    private ArgumentOption CurrentOption
    {
        get { return grid.CurrentRow == null ? null : (ArgumentOption)grid.CurrentRow.Tag; }
    }

    private void FillGrid()
    {
        searchTimer.Stop();
        ArgumentOption current = CurrentOption;
        int selectedColumn = grid.CurrentCell?.ColumnIndex ?? ArgumentList.ArgumentColumn;
        int oldScroll = grid.FirstDisplayedScrollingRowIndex;
        string selectedGroup = (string)group.SelectedItem;
        string[] words = search.Text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        var entries = catalog.Select(option => new { Option = option, Enabled = Matches(option).Count > 0 }).ToList();
        var visible = entries.Where(entry =>
        {
            ArgumentOption option = entry.Option;
            if (favoritesOnly.Checked && !preferences.Favorites.Contains(option.Name)) return false;
            if (enabledOnly.Checked && !entry.Enabled) return false;
            if (group.SelectedIndex > 0 && option.Group != selectedGroup) return false;
            string text = string.Join(" ", option.Names) + " " + option.Description + " " + option.EnglishDescription;
            return words.All(word => text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);
        }).ToList();

        fillingGrid = true;
        grid.SuspendLayout();
        try
        {
            grid.Rows.Clear();
            DataGridViewRow first = null;
            DataGridViewRow reselect = null;
            foreach (var section in visible.GroupBy(entry => entry.Option.Group))
            {
                grid.AddSection(section.Key);
                foreach (var entry in section.OrderByDescending(item => item.Enabled))
                {
                    DataGridViewRow row = grid.AddOption(entry.Option, entry.Enabled,
                        preferences.Favorites.Contains(entry.Option.Name), changedOptions.Contains(entry.Option));
                    if (first == null) first = row;
                    if (entry.Option == current) reselect = row;
                }
            }

            DataGridViewRow selected = reselect ?? first;
            if (selected != null)
            {
                if (reselect != null && oldScroll >= 0 && oldScroll < reselect.Index)
                    grid.FirstDisplayedScrollingRowIndex = oldScroll;
                grid.CurrentCell = selected.Cells[reselect == null ? ArgumentList.ArgumentColumn : selectedColumn];
            }
        }
        finally
        {
            grid.ResumeLayout();
            fillingGrid = false;
        }
        if (favoritesOnly.Checked && preferences.Favorites.Count == 0)
            resultCount.Text = "Отметьте нужные параметры звёздочкой";
        else
            resultCount.Text = visible.Count == 0 ? "Параметры не найдены" :
                string.Format("В списке {0}  ·  Включено {1}", visible.Count, entries.Count(entry => entry.Enabled));
        if (changedOptions.Count > 0) resultCount.Text += "  ·  Изменено " + changedOptions.Count;
        displayedCategory = group.SelectedIndex;
        ShowDetail();
    }

    private List<OptionOccurrence> Matches(ArgumentOption option)
    {
        return tokens == null || option == null
            ? new List<OptionOccurrence>()
            : ArgumentText.Find(tokens, option);
    }

    private void ShowDetail()
    {
        ArgumentOption option = CurrentOption;
        List<OptionOccurrence> occurrences = Matches(option);
        bool enabled = occurrences.Count > 0;
        detailName.Text = option == null ? "Выберите параметр" : option.Name;
        if (describedOption != option)
        {
            describedOption = option;
            Theme.Describe(detailDescription, option);
        }
        detailStatus.Text = option == null ? "" : (enabled ? "Включён" : "Выключен");
        bool changed = option != null && changedOptions.Contains(option);
        if (changed) detailStatus.Text += "  ·  Не сохранено";
        detailStatus.ForeColor = changed ? Theme.Warning : enabled ? Theme.Accent : Theme.Muted;
        detailValue.Text = string.Join(Environment.NewLine, occurrences.SelectMany(value => value.Values));
        detailValueFrame.Visible = option != null && !option.IsFlag && enabled;
        toggle.Text = enabled ? "Выключить" : "Включить";
        toggle.Visible = option != null;
        toggle.Enabled = option != null && tokens != null;
        edit.Visible = enabled && !option.IsFlag;
    }

    private void ActivateOption()
    {
        ArgumentOption option = CurrentOption;
        if (option == null) return;
        if (!option.IsFlag && Matches(option).Count > 0) EditValue(option);
        else ChangeSelection(option);
    }

    private void ChangeSelection(ArgumentOption option)
    {
        if (option == null || tokens == null) return;
        if (Matches(option).Count > 0) SetCommand(ArgumentText.Update(tokens, option, null));
        else if (option.IsFlag) SetCommand(ArgumentText.Update(tokens, option, new string[0]));
        else EditValue(option);
    }

    private void ChangeFavorite(ArgumentOption option)
    {
        if (option == null) return;
        if (!preferences.Favorites.Add(option.Name)) preferences.Favorites.Remove(option.Name);
        FillGrid();
        SaveInterfacePreferences();
        ShowState();
    }

    private void RememberSplitter()
    {
        int available = split.ClientSize.Width - split.SplitterWidth;
        if (activePage == parametersPage && splitterRestored && available > 0 && WindowState != FormWindowState.Minimized)
            preferences.SplitFraction = (double)split.SplitterDistance / available;
    }

    private void SaveInterfacePreferences()
    {
        interfaceSaveTimer.Stop();
        RememberSplitter();
        Rectangle normalBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (!normalFrameSize.IsEmpty)
            preferences.WindowBounds = new Rectangle(normalBounds.Location, normalFrameSize);
        FormWindowState currentState = WindowState == FormWindowState.Minimized ? lastVisibleWindowState : WindowState;
        preferences.Maximized = currentState == FormWindowState.Maximized;

        try
        {
            preferences.Save();
            preferencesError = null;
        }
        catch (Exception exception) { preferencesError = exception.Message; }
    }

    private void EditValue(ArgumentOption option)
    {
        if (option == null || tokens == null || option.IsFlag) return;
        List<OptionOccurrence> occurrences = Matches(option);
        List<string> values = option.IsRepeated
            ? occurrences.SelectMany(item => item.Values).ToList()
            : (occurrences.LastOrDefault()?.Values ?? new List<string>());
        using (var editor = new ArgumentEditor(option, values))
        {
            if (editor.ShowDialog(this) == DialogResult.OK)
                SetCommand(ArgumentText.Update(tokens, option, editor.Values));
        }
    }

    private void EditRaw()
    {
        using (var editor = new ArgumentEditor(command))
        {
            if (editor.ShowDialog(this) == DialogResult.OK) SetCommand(editor.Values[0]);
        }
    }

    private void SetCommand(string value)
    {
        command = value;
        state.Draft = source != null && command == source.Arguments ? null : command;
        RefreshArguments();
        Persist();
        ShowState();
    }

    private void RefreshArguments()
    {
        tokens = null;
        parseError = null;
        try { tokens = ArgumentText.Parse(command); }
        catch (FormatException exception) { parseError = exception.Message; }
        UpdateChangedOptions();
        FillGrid();
    }

    private void UpdateChangedOptions()
    {
        changedOptions.Clear();
        if (state.Draft == null || tokens == null) return;
        List<ArgumentToken> saved;
        try { saved = ArgumentText.Parse(state.Baseline ?? ""); }
        catch (FormatException) { return; }
        foreach (ArgumentOption option in catalog)
        {
            var before = ArgumentText.Find(saved, option);
            var after = ArgumentText.Find(tokens, option);
            if (before.Count != after.Count || before.Where((entry, index) => !entry.Values.SequenceEqual(after[index].Values)).Any())
                changedOptions.Add(option);
        }
    }

    private void ReadSource(bool discardDraft, BatchFile validated = null)
    {
        source = null;
        readError = null;
        try
        {
            path.Text = Path.GetDirectoryName(state.Path);
            source = validated ?? BatchFile.Read(state.Path);
        }
        catch (Exception exception) { readError = exception.Message; }
        if (discardDraft) state.Draft = null;
        if (state.Draft != null && source != null && state.Draft == source.Arguments) state.Draft = null;
        if (state.Draft == null && source != null) state.Baseline = source.Arguments;
        command = state.Draft ?? source?.Arguments ?? "";
        RefreshArguments();
        ShowState();
    }

    private bool ConfirmDiscard()
    {
        return state.Draft == null || LaunchDialogs.Confirm(this, "Сброс черновика аргументов",
            "Заменить текущий черновик аргументами из BAT-файла?", "Заменить");
    }

    private void Browse()
    {
        using (var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку установленной Stable Diffusion", ShowNewFolderButton = false
        })
        {
            if (Directory.Exists(path.Text)) dialog.SelectedPath = path.Text;
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            TryAction(() => SelectInstallationFolder(dialog.SelectedPath));
        }
    }

    private void SelectInstallationFolder(string folder)
    {
        string batchPath = Path.Combine(Path.GetFullPath(folder), BatchFile.Name);
        if (string.Equals(batchPath, state.Path, StringComparison.OrdinalIgnoreCase)) return;
        BatchFile selected = BatchFile.Read(batchPath);
        Installation previous = launchSettings.Remember(state.Path);
        previous.Baseline = state.Baseline;
        previous.Draft = state.Draft;
        Installation next = launchSettings.Remember(batchPath);
        PersistLaunchSettings();
        state.Path = batchPath;
        state.Baseline = next.Baseline ?? "";
        state.Draft = next.Draft;
        ReadSource(false, selected);
        Persist();
        RefreshLaunchChoices();
        ShowState();
        if (customizationTab.Checked) customizationPage.LoadSelection();
    }

    private void PersistLaunchSettings()
    {
        launchSettings.Save();
        launchSettingsError = null;
    }

    private void PopulateProfilesMenu(ContextMenuStrip menu)
    {
        var selected = parameterProfileChoice.SelectedItem as StartupProfile;
        menu.Items.Add("Сохранить текущие как профиль…", null, (sender, args) => TryAction(SaveProfile));
        if (selected != null)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Изменить аргументы «" + selected.Name + "»…", null, (sender, args) => TryAction(() => EditProfile(selected)));
            menu.Items.Add("Удалить профиль «" + selected.Name + "»", null, (sender, args) => TryAction(() =>
            {
                launchSettings.Profiles.Remove(selected);
                launchSettings.SelectedParameterProfile = null;
                if (launchSettings.SelectedProfile == selected.Name) launchSettings.SelectedProfile = null;
                PersistLaunchSettings();
                RefreshProfileChoices();
            }));
        }
    }

    private void SaveProfile()
    {
        string arguments = ArgumentText.NormalizeLineEntry(command);
        string name = LaunchDialogs.Name(this, "Новый профиль запуска", null, false);
        if (name == null) return;
        if (launchSettings.Profiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Профиль с таким названием уже существует. В меню профилей можно изменить его аргументы.");
        if (!LaunchDialogs.ConfirmProfileArguments(this, ArgumentChecks.Check(arguments, source))) return;
        launchSettings.Profiles.Add(new StartupProfile { Name = name, Arguments = arguments });
        launchSettings.SelectedParameterProfile = name;
        PersistLaunchSettings();
        RefreshProfileChoices();
    }

    private void LoadProfileIntoDraft()
    {
        if (!(parameterProfileChoice.SelectedItem is StartupProfile profile)) return;
        string arguments = profile.Arguments ?? "";
        if (state.Draft != null && command != arguments &&
            !LaunchDialogs.Confirm(this, "Загрузка профиля", "Заменить текущий черновик аргументами профиля «" + profile.Name + "»?", "Заменить"))
            return;
        SetCommand(arguments);
    }

    private void SaveChangesToProfile()
    {
        if (!(parameterProfileChoice.SelectedItem is StartupProfile profile)) return;
        string before = profile.Arguments ?? "";
        string arguments = ArgumentText.NormalizeLineEntry(command);
        if (before == arguments)
        {
            ShowStatus("Профиль «" + profile.Name + "» уже содержит эти параметры.");
            return;
        }
        if (!LaunchDialogs.ReviewChanges(this, before, arguments, ArgumentChecks.Check(arguments, source), profile.Name)) return;
        SaveProfileArguments(profile, arguments);
        ShowStatus("Изменения сохранены в профиль «" + profile.Name + "».");
    }

    private void EditProfile(StartupProfile profile)
    {
        using (var dialog = new ArgumentEditor(profile.Arguments))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Values[0] == profile.Arguments) return;
            string arguments = dialog.Values[0];
            if (!LaunchDialogs.ConfirmProfileArguments(this, ArgumentChecks.Check(arguments, source))) return;
            SaveProfileArguments(profile, arguments);
        }
    }

    private void SaveProfileArguments(StartupProfile profile, string arguments)
    {
        string previous = profile.Arguments;
        profile.Arguments = arguments;
        try { PersistLaunchSettings(); }
        catch
        {
            profile.Arguments = previous;
            throw;
        }
    }

    private void RestorePreviousArguments()
    {
        string previous = launchSettings.Find(state.Path)?.PreviousArguments;
        if (previous == null) return;
        if (state.Draft != null && state.Draft != previous && !ConfirmDiscard()) return;
        SetCommand(previous);
        SaveBatch(false);
    }

    private void Reload()
    {
        if (!ConfirmDiscard()) return;
        ReadSource(true);
        Persist();
        ShowState();
    }

    private void Persist()
    {
        try
        {
            state.Save();
            settingsError = null;
        }
        catch (Exception exception) { settingsError = exception.Message; }
    }

    private void LaunchOrOpen()
    {
        LaunchSession session = homeTab.Checked ? homeSession : SelectedSession;
        if (session?.Phase == LaunchPhase.Ready) OpenBrowser(session);
        else if (session?.IsActive == true || session?.Phase == LaunchPhase.Failed) journalTab.Checked = true;
        else SaveBatch(true);
    }

    private void OpenBrowser(LaunchSession session)
    {
        if (session.Address == null) return;
        TryAction(() =>
        {
            using (Process.Start(new ProcessStartInfo(session.Address.AbsoluteUri) { UseShellExecute = true })) { }
        });
    }

    private void StopLaunch(LaunchSession session, bool restart)
    {
        if (exitFromTray) return;
        if (!session.IsActive)
        {
            session.CancelRecovery();
            if (restart) SaveBatch(true, session);
            return;
        }
        if (!session.CanStop) return;

        TryAction(() => StopActiveSession(session, restart));
    }

    private void StopActiveSession(LaunchSession session, bool restart)
    {
        session.Stop(restart);
        UpdateLaunch();
    }

    private LaunchSession[] CustomizationSessions(IEnumerable<string> paths)
    {
        var files = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (files.Count == 0 || state == null || exitFromTray) return Array.Empty<LaunchSession>();
        return sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag).Where(session =>
            session.Phase == LaunchPhase.Ready && session.CanStop && session.Address != null &&
            string.Equals(session.BatchPath, state.Path, StringComparison.OrdinalIgnoreCase) && UsesCustomization(session, files))
            .OrderByDescending(session => session == SelectedSession).ToArray();
    }

    private static bool UsesCustomization(LaunchSession session, HashSet<string> files)
    {
        try { return files.Contains(session.CustomizationPath(false)) || files.Contains(session.CustomizationPath(true)); }
        catch (Exception exception) when (exception is IOException || exception is ArgumentException || exception is NotSupportedException)
        {
            return false;
        }
    }

    private void ApplyCustomization(LaunchSession session, bool deferred)
    {
        if (exitFromTray || session.Phase != LaunchPhase.Ready || !session.CanStop)
            throw new InvalidOperationException("Выбранный сеанс уже завершён или останавливается.");
        if (deferred) session.Defer(DeferredAction.Restart);
        else StopActiveSession(session, true);
    }

    private void UpdateLaunch()
    {
        pendingSessionCleanup.RemoveWhere(session => session.CleanupFinished());
        LaunchSession restarting = null;
        LaunchSession recovering = null;
        foreach (TabPage page in sessionTabs.TabPages.Cast<TabPage>().ToArray())
        {
            var session = (LaunchSession)page.Tag;
            LaunchJournal journal = journalPanes[page];
            LaunchPhase previous = session.Phase;
            string previousFailure = session.LastFailure;
            try
            {
                journal.Append(session.Poll());
                pollingFailures.Remove(session);
                if (session.LastFailure != null && previousFailure != session.LastFailure && trayExitSessions?.Contains(session) == true)
                    trayExitFailures[session] = session.LastFailure;
            }
            catch (Exception exception)
            {
                if (trayExitSessions?.Contains(session) == true) trayExitFailures[session] = exception.Message;
                if (!pollingFailures.TryGetValue(session, out string reported) || reported != exception.Message)
                {
                    pollingFailures[session] = exception.Message;
                    journal.Append(new[] { new LogLine("[Лаунчер] Не удалось обновить состояние сеанса. " + exception.Message, true) });
                    if (!exitFromTray)
                    {
                        OpenJournal(session);
                        ShowLauncherError(exception.Message);
                    }
                }
                continue;
            }
            bool newFailure = session.Phase == LaunchPhase.Failed && previous != LaunchPhase.Failed;
            if (!exitFromTray && !session.CloseRequested && newFailure && previous != LaunchPhase.Stopping) session.ScheduleRecovery();
            QueueNotification(session);
            if (session.CloseRequested && !session.IsActive)
            {
                session.CloseRequested = false;
                TryAction(() => CloseSession(page));
                if (!journalPanes.ContainsKey(page)) continue;
            }
            journal.SetStatus(session);
            if (page.Text != session.Caption)
            {
                page.Text = session.Caption;
                page.ToolTipText = session.Caption;
                sessionTabs.Invalidate();
            }
            if (newFailure && !session.RecoveryDue.HasValue &&
                session == SelectedSession && (homeTab.Checked || sessionsTab.Checked)) journalTab.Checked = true;
            if (!exitFromTray && session.Announce && newFailure && !session.RecoveryDue.HasValue &&
                Visible && WindowState != FormWindowState.Minimized)
            {
                OpenJournal(session);
                ShowLauncherError(session.LastFailure ?? session.Status);
            }
            else if (!exitFromTray && previous == LaunchPhase.Stopping && session.IsActive &&
                session.LastFailure != null && previousFailure != session.LastFailure && Visible && WindowState != FormWindowState.Minimized)
                ShowLauncherError(session.LastFailure);
            if (!exitFromTray && session.RestartRequested && !session.IsActive && session.Phase != LaunchPhase.Failed && restarting == null)
                restarting = session;
            if (!exitFromTray && session.RecoveryDue <= DateTime.UtcNow && recovering == null) recovering = session;
        }

        UpdateHomeButton();
        if (restarting != null && !savingBatch && !SessionLimitReached())
        {
            restarting.RestartRequested = false;
            SaveBatch(true, restarting);
        }
        else if (recovering != null && !savingBatch && !SessionLimitReached())
        {
            recovering.CancelRecovery();
            RunBatch(true, recovering, true, null, null);
        }
    }

    private void UpdateHomeButton()
    {
        var active = sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag)
            .Where(item => item.IsActive).OrderBy(item => item.Number).ToArray();
        bool full = active.Length >= SessionLimit;
        newSessionButton.Enabled = !full && !exitFromTray;
        newSessionButton.AccessibleDescription = full ? SessionLimitMessage : "";
        LaunchSession selected = SelectedSession;
        LaunchSession session = homeSession = selected?.IsActive == true ? selected : active.FirstOrDefault();
        homeActions.Visible = homeSessions.Visible = session != null;
        homeSessions.UpdateSessions(active, session, DateTime.UtcNow < addressCopiedUntil ? copiedSession : null);
        homeStop.Enabled = homeRestart.Enabled = !exitFromTray && session?.CanStop == true;
        homeStopAfterGeneration.Enabled = CanChangeHomeStopSchedule(session);
        DeferredAction deferred = session?.Deferred ?? DeferredAction.None;
        NameHomeAction(homeStopAfterGeneration, deferred == DeferredAction.Stop ? "Отменить остановку" :
            deferred == DeferredAction.Restart ? "Отменить перезапуск" : "Остановить после генерации");
        homeStopAfterGeneration.AccessibleDescription = deferred != DeferredAction.None ? "Отменить действие, запланированное для текущего сеанса." :
            session?.UsesGenerationApi == true
            ? "Доступно во время генерации. После её окончания остановится выбранный сеанс."
            : "Для отложенной остановки запустите сеанс с --api.";
        switch (session?.Phase ?? LaunchPhase.Idle)
        {
            case LaunchPhase.Starting:
                launchButton.Text = "Запускается…";
                launchButton.AccessibleDescription = "Открыть журнал сеанса";
                break;
            case LaunchPhase.Stopping:
                launchButton.Text = session.RestartRequested ? "Перезапускается…" : "Останавливается…";
                launchButton.AccessibleDescription = "Открыть журнал сеанса";
                break;
            case LaunchPhase.Ready:
                launchButton.Text = "Открыть Stable Diffusion";
                launchButton.AccessibleDescription = "Открыть локальный адрес выбранного сеанса";
                break;
            default:
                launchButton.Text = "Запустить Stable Diffusion";
                launchButton.AccessibleDescription = "";
                break;
        }
    }

    private void OpenLog(LaunchSession session)
    {
        TryAction(() =>
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            using (Process.Start(explorer, "/select,\"" + session.LogPath + "\"")) { }
        });
    }

    private void RenameSession(LaunchSession session)
    {
        TryAction(() =>
        {
            string name = LaunchDialogs.Name(this, "Имя сеанса", session.Name, true);
            if (name == null) return;
            session.Rename(name);
            UpdateLaunch();
        });
    }

    private void OpenResults(LaunchSession session, string kind)
    {
        TryAction(() => OpenImageDirectory(session.ResultsDirectory(kind)));
    }

    private static void OpenImageDirectory(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Папка с изображениями ещё не существует.\n" + folder);
        using (Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })) { }
    }

    private void CheckInstallation()
    {
        TryAction(() =>
        {
            var profile = parameterProfileChoice.SelectedItem as StartupProfile;
            using (var dialog = new InstallationCheckDialog(state.Path, profile?.Arguments ?? command, profile?.Name, ReservedSessionPorts()))
                dialog.ShowDialog(this);
        });
    }

    private void ShowArgumentChecks()
    {
        LaunchDialogs.ShowArgumentChecks(this, ArgumentChecks.Check(command, source));
    }

    private void ShowAdvisor() { ShowSessionAdvisor(null); }

    private void ShowSessionAdvisor(LaunchSession selected)
    {
        TryAction(() =>
        {
            string original = command, batchPath = state.Path;
            var available = journalPanes.Select(pair => new { Session = (LaunchSession)pair.Key.Tag, Journal = pair.Value })
                .Where(item => !item.Session.IsBenchmark)
                .OrderByDescending(item => item.Session.IsActive).ThenByDescending(item => item.Session.RequestedAt)
                .Select(item => new AdvisorSession(item.Session, batchPath, item.Journal, resources)).ToArray();
            var preferred = available.FirstOrDefault(item => item.Session == selected) ??
                available.FirstOrDefault(item => item.MatchesDraft && item.Session == SelectedSession && item.Session.IsActive) ??
                available.FirstOrDefault(item => item.MatchesDraft && item.Session.IsActive) ??
                available.FirstOrDefault(item => item.MatchesDraft && item.Session == SelectedSession) ??
                available.FirstOrDefault(item => item.MatchesDraft && item.Errors.Length != 0) ??
                available.FirstOrDefault(item => item.Session == SelectedSession && item.Session.IsActive);
            using (var dialog = new AdvisorDialog(original, source, batchPath, available, preferred))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (!string.Equals(state.Path, batchPath, StringComparison.OrdinalIgnoreCase) || command != original)
                    throw new InvalidOperationException("Черновик изменился. Откройте советчика снова, чтобы применить совет к текущим аргументам.");
                SetCommand(dialog.Draft);
                parametersTab.Checked = true;
                RevealAdvisedArgument(dialog.Flag);
                if (settingsError == null) ShowStatus(dialog.Flag + " добавлен в черновик. Нажмите «Сохранить параметры».");
            }
        });
    }

    private void RevealAdvisedArgument(string flag)
    {
        ArgumentOption option = catalog.First(item => item.Name == flag);
        var row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(item => item.Tag == option);
        if (row == null)
        {
            if (favoritesOnly.Checked && !preferences.Favorites.Contains(flag)) favoritesOnly.Checked = false;
            search.Clear();
            group.SelectedItem = option.Group;
            FillGrid();
            row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(item => item.Tag == option);
        }
        if (row != null) grid.CurrentCell = row.Cells[ArgumentList.ArgumentColumn];
    }

    private void ShowBenchmark()
    {
        TryAction(() =>
        {
            if (launchSettings.Profiles.Count == 0) throw new InvalidOperationException("Сохраните хотя бы один профиль запуска.");
            BatchFile batch = BatchFile.Read(state.Path);
            var profiles = new List<StartupProfile>(launchSettings.Profiles)
            {
                new StartupProfile { Name = "Из BAT-файла", Arguments = batch.Arguments }
            };
            using (var dialog = new ProfileBenchmarkDialog(profiles, (first, second, request, token, progress) =>
                ProfileBenchmark.Run(first, second, request, token, progress, profile => StartBenchmark(batch, profile), StopBenchmark)))
                dialog.ShowDialog(this);
        });
    }

    private LaunchSession StartBenchmark(BatchFile batch, StartupProfile profile)
    {
        if (exitFromTray) throw new InvalidOperationException("Лаунчер завершает работу.");
        string arguments = profile.Arguments;
        foreach (string name in new[] { "--autolaunch", "--share", "--api" })
        {
            ArgumentOption option = catalog.First(item => item.Name == name);
            arguments = ArgumentText.Update(ArgumentText.Parse(arguments), option, name == "--api" ? new string[0] : null);
        }
        var session = LaunchSession.New(batch.Path, ++nextSessionNumber, arguments, profile.Name, "Тест · " + profile.Name);
        session.SetBenchmark();
        StartSession(session, batch, null);
        AddSessionTab(session, false);
        return session;
    }

    private async Task StopBenchmark(LaunchSession session)
    {
        if (!session.StopForExit()) return;
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (session.HasProcesses())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Завершение тестового сеанса не подтверждено. Проверьте его в журнале.");
            await Task.Delay(200);
        }
    }

    private void ShowAutomation()
    {
        TryAction(() =>
        {
            using (var dialog = new AutomationDialog(launchSettings, state.Path))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (dialog.StartAtLogon) BatchFile.Read(dialog.BatchPath);
                bool previous = launchSettings.StartAtLogon;
                WindowsStartup.SetEnabled(dialog.StartAtLogon);
                launchSettings.StartAtLogon = dialog.StartAtLogon;
                launchSettings.LogonBatch = dialog.BatchPath;
                launchSettings.LogonProfile = dialog.Profile;
                launchSettings.RecoveryLimit = dialog.RecoveryLimit;
                launchSettings.GenerationNotifications = dialog.CompletionAlerts;
                launchSettings.GlobalHotkey = dialog.GlobalHotkey;
                try { PersistLaunchSettings(); }
                catch
                {
                    WindowsStartup.SetEnabled(previous);
                    launchSettings = LaunchSettings.Read();
                    throw;
                }
                if (!RefreshHotkey()) ShowLauncherError("Не удалось назначить Ctrl+Alt+S. Возможно, сочетание уже используется.");
            }
        });
    }

    private void StartLogonSession()
    {
        HideToTray();
        TryAction(() =>
        {
            string batch = launchSettings.LogonBatch;
            if (launchSettings.Find(batch) == null) throw new InvalidOperationException("Выберите установку для автозапуска.");
            string name = launchSettings.LogonProfile;
            StartupProfile profile = launchSettings.Profiles.Find(item => item.Name == name);
            if (name != null && profile == null) throw new InvalidOperationException("Профиль для автозапуска больше не доступен.");
            bool active = sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag).Any(session =>
                session.IsActive && string.Equals(session.BatchPath, batch, StringComparison.OrdinalIgnoreCase) && session.Profile == name);
            if (!active) RunBatch(true, null, false, batch, profile);
        });
    }

    private void PopulateSessionMenu(LaunchSession session, ContextMenuStrip menu)
    {
        menu.Items.Add("Карточка сеанса…", null, (sender, args) => TryAction(() =>
            LaunchDialogs.ShowText(this, "Карточка сеанса", SessionTools.Describe(session, true))));
        menu.Items.Add("Совет по ошибке…", null, (sender, args) => ShowSessionAdvisor(session)).Enabled = !session.IsBenchmark;
        menu.Items.Add("Сравнить с последним успешным…", null, (sender, args) => CompareLaunches(session)).Enabled =
            session.Phase == LaunchPhase.Failed;
        menu.Items.Add("Переименовать сеанс…", null, (sender, args) => RenameSession(session));
        menu.Items.Add("Сохранить диагностический ZIP…", null, (sender, args) => SaveReport(session));
        menu.Items.Add(new ToolStripSeparator());
        bool canDefer = session.Phase == LaunchPhase.Ready && session.UsesGenerationApi && !exitFromTray;
        menu.Items.Add("Остановить после генерации", null, (sender, args) => TryAction(() => session.Defer(DeferredAction.Stop))).Enabled = canDefer;
        menu.Items.Add("Перезапустить после генерации", null, (sender, args) => TryAction(() => session.Defer(DeferredAction.Restart))).Enabled = canDefer;
        menu.Items.Add("Отменить отложенное действие", null, (sender, args) => session.Defer(DeferredAction.None)).Enabled = session.Deferred != DeferredAction.None;
        menu.Items.Add("Отменить автовосстановление", null, (sender, args) => session.CancelRecovery()).Enabled = session.RecoveryDue.HasValue;
    }

    private async void CompareLaunches(LaunchSession session)
    {
        try
        {
            LaunchComparison comparison = await Task.Run(() => LaunchComparison.Read(session));
            if (!IsDisposed) LaunchDialogs.ShowLaunchComparison(this, comparison);
        }
        catch (Exception exception) { ShowLauncherError(exception.Message); }
    }

    private async void SaveReport(LaunchSession session)
    {
        try
        {
            using (var dialog = new SaveFileDialog { Filter = "ZIP-архив|*.zip", FileName = "StableDiffusion-report.zip" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string destination = dialog.FileName;
                string summary = SessionTools.Describe(session, false);
                TabPage tab = FindSessionTab(session);
                string journal = tab != null ? journalPanes[tab].ReportLog() : null;
                await Task.Run(() => SessionTools.WriteReport(destination, session, summary, journal));
                if (!IsDisposed) LaunchDialogs.ShowNotice(this, "Отчёт сохранён", destination);
            }
        }
        catch (Exception exception) { ShowLauncherError(exception.Message); }
    }

    private void SaveBatch(bool launch, LaunchSession restarting = null)
    {
        RunBatch(launch, restarting, false, null, null);
    }

    private void RunBatch(bool launch, LaunchSession restarting, bool recovering, string logonBatch, StartupProfile logonProfile)
    {
        if (savingBatch || launch && exitFromTray) return;
        savingBatch = true;
        try
        {
            if (launch && SessionLimitReached())
            {
                if (logonBatch == null && !recovering) ShowLauncherError(SessionLimitMessage);
                return;
            }
            ApplyBatch(launch, restarting, recovering, logonBatch, logonProfile);
        }
        catch (Exception exception) { ShowLauncherError(exception.Message); }
        finally { savingBatch = false; }
    }

    private bool SessionLimitReached()
    {
        var sessions = sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag).ToList();
        int occupied = sessions.Count(session => session.IsActive);
        if (occupied >= SessionLimit) return true;
        foreach (LaunchSession session in sessions.Where(item => !item.IsActive && item.Phase == LaunchPhase.Failed))
            if (session.HasProcesses() && ++occupied >= SessionLimit) return true;
        return false;
    }

    private void ApplyBatch(bool launch, LaunchSession restarting, bool recovering, string logonBatch, StartupProfile logonProfile)
    {
        string batchPath = logonBatch ?? restarting?.BatchPath ?? state.Path;
        StartupProfile profile = logonBatch != null ? logonProfile : launch && restarting == null ? profileChoice.SelectedItem as StartupProfile : null;
        string overrideArguments = restarting?.Arguments ?? profile?.Arguments;
        string profileName = restarting?.Profile ?? profile?.Name;
        int limit = recovering ? restarting.RecoveryLimit : launchSettings.RecoveryLimit;
        int attempt = recovering ? restarting.RecoveryAttempt + 1 : 0;
        LaunchSession started = null;
        Action save = () =>
        {
            BatchFile latest = BatchFile.Read(batchPath);
            if (logonBatch == null && overrideArguments == null && string.Equals(batchPath, state.Path, StringComparison.OrdinalIgnoreCase))
            {
                string arguments = state.Draft == null ? latest.Arguments : ArgumentText.NormalizeLineEntry(command);
                if (state.Draft != null && latest.Arguments != state.Baseline && latest.Arguments != arguments)
                {
                    if (!LaunchDialogs.Confirm(this, "BAT-файл изменился",
                        "Строка COMMANDLINE_ARGS изменилась вне лаунчера. Заменить её текущим черновиком?", "Заменить")) return;
                }

                if (latest.Arguments != arguments &&
                    !LaunchDialogs.ReviewChanges(this, latest.Arguments, arguments, ArgumentChecks.Check(arguments, latest))) return;
                latest.Write(arguments, () =>
                {
                    launchSettings.Remember(state.Path).PreviousArguments = latest.Arguments;
                    PersistLaunchSettings();
                });
                latest = source = BatchFile.Read(state.Path);
                readError = null;
                command = source.Arguments;
                state.Baseline = command;
                state.Draft = null;
                Persist();
                RefreshArguments();
                previousArguments.Enabled = launchSettings.Find(state.Path)?.PreviousArguments != null;
            }
            if (launch)
            {
                if (exitFromTray || IsDisposed) return;
                started = LaunchSession.New(batchPath, NumberForLaunch(restarting), overrideArguments, profileName, restarting?.Name, limit, attempt);
                StartSession(started, latest, restarting);
                AddSessionTab(started, true);
                if (restarting != null)
                {
                    TabPage previous = FindSessionTab(restarting);
                    if (previous != null) TryAction(() => CloseSession(previous));
                }
                UpdateLaunch();
            }
            if (settingsError != null || preferencesError != null || launchSettingsError != null) ShowState();
            else ShowStatus(launch ? "Ход запуска виден во вкладке «Журнал»." : "Аргументы сохранены в BAT-файле.");
        };
        if (!launch)
        {
            TryAction(save);
            return;
        }

        try { save(); }
        catch (Exception exception)
        {
            if (started == null) started = LaunchSession.New(batchPath, NumberForLaunch(restarting), overrideArguments, profileName, restarting?.Name, limit, attempt);
            if (!started.IsActive) started.ReportStartFailure(exception.Message);
            else ShowStatus(exception.Message, true);
            if (!sessionTabs.TabPages.Cast<TabPage>().Any(page => page.Tag == started)) AddSessionTab(started, true);
            UpdateLaunch();
            journalTab.Checked = true;
            ShowLauncherError(exception.Message);
        }
    }

    private int NumberForLaunch(LaunchSession restarting)
    {
        if (restarting != null && !sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag)
            .Any(session => session != restarting && session.Number == restarting.Number)) return restarting.Number;
        return ++nextSessionNumber;
    }

    private void StartSession(LaunchSession session, BatchFile batch, LaunchSession restarting)
    {
        if (SessionLimitReached()) throw new InvalidOperationException(SessionLimitMessage);
        string selectedArguments = session.Arguments ?? batch.Arguments;
        session.PrepareArguments(selectedArguments);
        session.RecordArgumentFindings(ArgumentChecks.Check(selectedArguments, batch));
        var arguments = ArgumentText.Parse(selectedArguments);
        ArgumentOption portOption = catalog.First(option => option.Name == "--port");
        var occurrences = ArgumentText.Find(arguments, portOption);
        int requestedPort = SessionWorker.RequestedPort(occurrences.LastOrDefault());

        int preferredPort = restarting != null && restarting.Port > 0 ? restarting.Port : requestedPort;
        int port = SessionWorker.ChoosePort(preferredPort, ReservedSessionPorts());
        string effective = port == requestedPort && occurrences.Count == 1
            ? selectedArguments
            : ArgumentText.Update(arguments, portOption, new[] { port.ToString(CultureInfo.InvariantCulture) });
        session.Start(batch, effective, port);
    }

    private int[] ReservedSessionPorts()
    {
        return sessionTabs.TabPages.Cast<TabPage>().Select(page => (LaunchSession)page.Tag)
            .Where(session => session.IsActive)
            .SelectMany(session => session.AnnouncedAddress == null ? new[] { session.Port } :
                new[] { session.Port, session.AnnouncedAddress.Port }).ToArray();
    }

    private void ShowState()
    {
        if (settingsError != null || preferencesError != null || launchSettingsError != null)
            ShowStatus("Не удалось обработать настройки лаунчера. " + (settingsError ?? preferencesError ?? launchSettingsError), true);
        else if (readError != null)
            ShowStatus(readError, true);
        else if (source != null && source.EditRestriction != null)
            ShowStatus(source.EditRestriction, true);
        else if (parseError != null)
            ShowStatus(parseError + " Откройте редактор аргументов.", true);
        else if (state.Draft != null && source != null && source.Arguments != state.Baseline)
            ShowStatus("BAT изменился вне лаунчера. Черновик сохранён.", true);
        else if (state.Draft != null)
            ShowStatus("Черновик сохранён. Чтобы применить его, сохраните BAT или запустите Stable Diffusion.");
        else
            ShowStatus("Аргументы загружены из BAT-файла.");
    }

    private void ShowStatus(string message, bool warning = false)
    {
        status.Text = message;
        status.ForeColor = warning ? Theme.Warning : Theme.Muted;
    }

    private void TryAction(Action action)
    {
        try { action(); }
        catch (Exception exception)
        {
            ShowLauncherError(exception.Message);
        }
    }

    internal void ShowLauncherError(string message)
    {
        if (showingError || IsDisposed) return;
        if (exitFromTray)
        {
            FailTrayExit(message);
            return;
        }
        showingError = true;
        try
        {
            if (!ShowInTaskbar || WindowState == FormWindowState.Minimized) RestoreFromTray();
            ShowStatus(message, true);
            LaunchDialogs.ShowNotice(this, Text, message, true);
        }
        finally { showingError = false; }
    }
}
