using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class WindowsStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "StableDiffusionLauncher";

    internal static void SetEnabled(bool enabled)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enabled) key.SetValue(ValueName, "\"" + Application.ExecutablePath + "\" --startup", RegistryValueKind.String);
            else key.DeleteValue(ValueName, false);
        }
    }
}

internal sealed class AutomationDialog : LauncherDialog
{
    private readonly ComboBox installation, profile;
    private readonly CheckBox startup, completion, hotkey;
    private readonly NumericUpDown retries;

    internal bool StartAtLogon { get { return startup.Checked; } }
    internal bool CompletionAlerts { get { return completion.Checked; } }
    internal bool GlobalHotkey { get { return hotkey.Checked; } }
    internal int RecoveryLimit { get { return (int)retries.Value; } }
    internal string BatchPath { get { return (installation.SelectedItem as Installation)?.BatchPath; } }
    internal string Profile { get { return (profile.SelectedItem as StartupProfile)?.Name; } }

    internal AutomationDialog(LaunchSettings settings, string selectedBatch) : base("Автоматизация")
    {
        var layout = Theme.Table(2, 8);
        layout.Padding = new Padding(18, 12, 18, 12);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 245));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        SetContent(layout, new Size(570, 360));

        completion = Check("Уведомлять о завершении генерации", settings.GenerationNotifications);
        layout.Controls.Add(completion, 0, 0);
        layout.SetColumnSpan(completion, 2);
        Label recovery = Theme.Label("Попытки автовосстановления", Theme.Text);
        recovery.Anchor = AnchorStyles.Left;
        layout.Controls.Add(recovery, 0, 1);
        retries = new NumericUpDown
        {
            Minimum = 0, Maximum = 10, Value = Math.Max(0, Math.Min(10, settings.RecoveryLimit)),
            Anchor = AnchorStyles.Left, Width = 70, BackColor = Theme.Surface, ForeColor = Theme.Text,
            AccessibleName = "Попытки автовосстановления"
        };
        layout.Controls.Add(retries, 1, 1);
        startup = Check("Запускать Stable Diffusion в трее при входе в Windows", settings.StartAtLogon);
        layout.Controls.Add(startup, 0, 2);
        layout.SetColumnSpan(startup, 2);

        installation = Choice("Установка для автозапуска");
        profile = Choice("Профиль для автозапуска");
        foreach (Installation item in settings.Installations) installation.Items.Add(item);
        installation.SelectedItem = settings.Find(settings.LogonBatch) ?? settings.Find(selectedBatch);
        if (installation.SelectedIndex < 0 && installation.Items.Count > 0) installation.SelectedIndex = 0;
        profile.Items.Add("Из BAT-файла");
        foreach (StartupProfile item in settings.Profiles) profile.Items.Add(item);
        profile.SelectedItem = (object)settings.Profiles.FirstOrDefault(item => item.Name == settings.LogonProfile) ?? profile.Items[0];
        AddChoice(layout, "Установка", installation, 3);
        AddChoice(layout, "Профиль", profile, 4);
        hotkey = Check("Ctrl+Alt+S открывает выбранный сеанс из любой программы", settings.GlobalHotkey);
        layout.Controls.Add(hotkey, 0, 5);
        layout.SetColumnSpan(hotkey, 2);
        Label hint = Theme.Label("0 попыток отключает автовосстановление для новых сеансов.", Theme.Muted, 9);
        hint.Anchor = AnchorStyles.Left;
        layout.Controls.Add(hint, 0, 6);
        layout.SetColumnSpan(hint, 2);

        var buttons = Theme.Table(3, 1);
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var cancel = Theme.ActionButton("Отмена", () => DialogResult = DialogResult.Cancel, 115);
        var save = Theme.ActionButton("Сохранить", () => DialogResult = DialogResult.OK, 132, true);
        buttons.Controls.Add(cancel, 1, 0);
        buttons.Controls.Add(save, 2, 0);
        layout.Controls.Add(buttons, 0, 7);
        layout.SetColumnSpan(buttons, 2);
        AcceptButton = save;
        CancelButton = cancel;
        Action refresh = () =>
        {
            installation.Enabled = profile.Enabled = startup.Checked;
            save.Enabled = !startup.Checked || installation.SelectedItem != null;
        };
        startup.CheckedChanged += (sender, args) => refresh();
        installation.SelectedIndexChanged += (sender, args) => refresh();
        refresh();
    }

    private static CheckBox Check(string text, bool value)
    {
        return new CheckBox { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Checked = value };
    }

    private static ComboBox Choice(string accessibleName)
    {
        return new DarkComboBox { AccessibleName = accessibleName, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, Anchor = AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Theme.Surface, ForeColor = Theme.Text, DropDownWidth = 480 };
    }

    private static void AddChoice(TableLayoutPanel layout, string label, ComboBox choice, int row)
    {
        Label text = Theme.Label(label, Theme.Muted);
        text.Anchor = AnchorStyles.Left;
        layout.Controls.Add(text, 0, row);
        layout.Controls.Add(choice, 1, row);
    }
}
