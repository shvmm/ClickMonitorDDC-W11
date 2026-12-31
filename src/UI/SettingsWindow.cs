using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClickMonitorDDCW11.Core;

namespace ClickMonitorDDCW11.UI
{
    public sealed class SettingsWindow : Window
    {
        private readonly DdcMonitorController _controller;
        private readonly CliExecutor _cli;
        private readonly AppSettings _settings;
        private readonly Action _onSettingsSaved;

        private ThemePalette _palette;
        private TabControl _tabs;

        public SettingsWindow(
            DdcMonitorController controller,
            CliExecutor cli,
            AppSettings settings,
            Action onSettingsSaved)
        {
            _controller = controller;
            _cli = cli;
            _settings = settings;
            _onSettingsSaved = onSettingsSaved;

            Title = "ClickMonitorDDC W11 — Settings";
            Width = 680;
            Height = 560;
            MinWidth = 600;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            SourceInitialized += delegate { ApplyThemeAndBuild(); };
            ApplyThemeAndBuild();
        }

        private void ApplyThemeAndBuild()
        {
            _palette = UiTheme.Resolve(_settings.ThemeMode);
            Background = _palette.WindowBg;
            Foreground = _palette.TextPrimary;
            UiTheme.ApplyWindows11WindowChrome(this, _palette);

            int selectedTab = _tabs != null ? _tabs.SelectedIndex : 0;

            Grid root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _tabs = new TabControl { Background = _palette.WindowBg, BorderBrush = _palette.CardBorder };
            _tabs.Items.Add(new TabItem { Header = "General", Content = BuildGeneralTab() });
            _tabs.Items.Add(new TabItem { Header = "Profiles", Content = BuildProfilesTab() });
            _tabs.Items.Add(new TabItem { Header = "Hotkeys", Content = BuildHotkeysTab() });
            _tabs.Items.Add(new TabItem { Header = "Automation", Content = BuildAutomationTab() });
            _tabs.Items.Add(new TabItem { Header = "CLI & Diagnostics", Content = BuildDiagnosticsTab() });
            _tabs.SelectedIndex = Math.Max(0, Math.Min(selectedTab, _tabs.Items.Count - 1));

            Grid.SetRow(_tabs, 0);
            root.Children.Add(_tabs);

            DockPanel footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            Button closeBtn = UiTheme.CreatePillButton("Save & Close", _palette, true);
            closeBtn.Padding = new Thickness(16, 6, 16, 6);
            closeBtn.Click += delegate
            {
                SaveSettings();
                Close();
            };
            DockPanel.SetDock(closeBtn, Dock.Right);
            footer.Children.Add(closeBtn);

            TextBlock pathLbl = new TextBlock
            {
                Text = "Config: " + SettingsStore.SettingsFilePath,
                FontSize = 11,
                Foreground = _palette.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            footer.Children.Add(pathLbl);

            Grid.SetRow(footer, 1);
            root.Children.Add(footer);

            Content = root;
        }

        private void SaveSettings()
        {
            SettingsStore.Save(_settings);
            if (_onSettingsSaved != null) _onSettingsSaved();
        }

        // --- Tab 1: General & Appearance ---

        private UIElement BuildGeneralTab()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) };
            StackPanel sp = new StackPanel();

            // Appearance Card
            StackPanel themeStack = new StackPanel();
            themeStack.Children.Add(SectionHeading("Appearance"));

            DockPanel themeRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            TextBlock themeLbl = new TextBlock { Text = "UI Theme (Light Mode default):", VerticalAlignment = VerticalAlignment.Center, Foreground = _palette.TextPrimary };
            DockPanel.SetDock(themeLbl, Dock.Left);
            themeRow.Children.Add(themeLbl);

            ComboBox themeCombo = new ComboBox { Width = 180, HorizontalAlignment = HorizontalAlignment.Right };
            themeCombo.Items.Add("Light");
            themeCombo.Items.Add("Dark");
            themeCombo.Items.Add("System");
            themeCombo.SelectedItem = _settings.ThemeMode ?? "Light";
            themeCombo.SelectionChanged += delegate
            {
                if (themeCombo.SelectedItem != null)
                {
                    _settings.ThemeMode = themeCombo.SelectedItem.ToString();
                    SaveSettings();
                    ApplyThemeAndBuild();
                }
            };
            themeRow.Children.Add(themeCombo);
            themeStack.Children.Add(themeRow);
            sp.Children.Add(UiTheme.CreateCard(_palette, themeStack));

            // Tray & Behavior Card
            StackPanel behStack = new StackPanel();
            behStack.Children.Add(SectionHeading("System Tray & DDC/CI Behavior"));

            behStack.Children.Add(MakeCheck("Start ClickMonitorDDC W11 automatically with Windows", _settings.StartWithWindows, delegate(bool v) { _settings.StartWithWindows = v; SaveSettings(); }));
            behStack.Children.Add(MakeCheck("Show live numeric brightness icon in the Windows 11 system tray", _settings.ShowNumericTrayIcon, delegate(bool v) { _settings.ShowNumericTrayIcon = v; SaveSettings(); }));
            behStack.Children.Add(MakeCheck("Split tray icon to show both Brightness (top) and Contrast (bottom)", _settings.TrayShowContrastSplit, delegate(bool v) { _settings.TrayShowContrastSplit = v; SaveSettings(); }));
            behStack.Children.Add(MakeCheck("Enable mouse-wheel scrolling over tray icon (Ctrl+Scroll = Contrast)", _settings.EnableTrayMouseWheel, delegate(bool v) { _settings.EnableTrayMouseWheel = v; SaveSettings(); }));
            behStack.Children.Add(MakeCheck("Auto-switch Color Preset to User 1 when adjusting RGB Gain", _settings.AutoSwitchToUserPresetForRgb, delegate(bool v) { _settings.AutoSwitchToUserPresetForRgb = v; SaveSettings(); }));

            DockPanel stepRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            stepRow.Children.Add(new TextBlock { Text = "Tray Mouse-Wheel Step (%):", VerticalAlignment = VerticalAlignment.Center, Foreground = _palette.TextPrimary });
            ComboBox stepCombo = new ComboBox { Width = 100, HorizontalAlignment = HorizontalAlignment.Right };
            int[] steps = new int[] { 1, 2, 5, 10, 15, 20 };
            for (int i = 0; i < steps.Length; i++) stepCombo.Items.Add(steps[i]);
            stepCombo.SelectedItem = _settings.ScrollStep;
            stepCombo.SelectionChanged += delegate
            {
                if (stepCombo.SelectedItem is int)
                {
                    _settings.ScrollStep = (int)stepCombo.SelectedItem;
                    SaveSettings();
                }
            };
            stepRow.Children.Add(stepCombo);
            behStack.Children.Add(stepRow);

            sp.Children.Add(UiTheme.CreateCard(_palette, behStack));
            sv.Content = sp;
            return sv;
        }

        // --- Tab 2: Profiles ---

        private UIElement BuildProfilesTab()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) };
            StackPanel sp = new StackPanel();

            // Capture current monitor as new profile
            StackPanel captureStack = new StackPanel();
            captureStack.Children.Add(SectionHeading("Create Profile from Current Monitor State"));
            DockPanel capRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            TextBox nameBox = new TextBox { Width = 220, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            nameBox.Text = "My Profile";
            Button saveProfBtn = UiTheme.CreatePillButton("Save Snapshot", _palette, true);
            saveProfBtn.Click += delegate
            {
                string pName = (nameBox.Text ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(pName)) return;
                List<MonitorState> mons = _controller.GetMonitors();
                MonitorState m = mons.Count > 0 ? mons[0] : null;
                MonitorProfile prof = new MonitorProfile { Name = pName };
                if (m != null)
                {
                    if (m.Brightness.Supported) prof.Brightness = m.Brightness.Percent;
                    if (m.Contrast.Supported) prof.Contrast = m.Contrast.Percent;
                    if (m.RedGain.Supported) prof.RedGain = m.RedGain.Percent;
                    if (m.GreenGain.Supported) prof.GreenGain = m.GreenGain.Percent;
                    if (m.BlueGain.Supported) prof.BlueGain = m.BlueGain.Percent;
                    if (m.Saturation.Supported) prof.Saturation = m.Saturation.Percent;
                    if (m.DigitalVibranceSupported) prof.DigitalVibrance = m.DigitalVibrancePercent;
                    if (m.ColorPresetSupported) prof.ColorPreset = m.CurrentColorPreset;
                    prof.SoftwareDimPercent = m.SoftwareDimPercent;
                    prof.SoftwareWarmthPercent = m.SoftwareWarmthPercent;
                }
                else
                {
                    prof.Brightness = 70;
                    prof.Contrast = 70;
                }
                // Replace if same name exists
                _settings.Profiles.RemoveAll(delegate(MonitorProfile x) { return x.Name.Equals(pName, StringComparison.OrdinalIgnoreCase); });
                _settings.Profiles.Add(prof);
                SaveSettings();
                ApplyThemeAndBuild();
            };
            DockPanel.SetDock(nameBox, Dock.Left);
            capRow.Children.Add(nameBox);
            capRow.Children.Add(saveProfBtn);
            captureStack.Children.Add(capRow);
            sp.Children.Add(UiTheme.CreateCard(_palette, captureStack));

            // Existing profiles
            StackPanel listStack = new StackPanel();
            listStack.Children.Add(SectionHeading("Saved Profiles"));
            for (int i = 0; i < _settings.Profiles.Count; i++)
            {
                MonitorProfile prof = _settings.Profiles[i];
                DockPanel row = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };

                StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(btns, Dock.Right);

                Button applyBtn = UiTheme.CreatePillButton("Apply", _palette, false);
                applyBtn.Margin = new Thickness(0, 0, 6, 0);
                applyBtn.Click += delegate { _controller.ApplyProfile(prof, null); };
                btns.Children.Add(applyBtn);

                Button delBtn = UiTheme.CreatePillButton("Delete", _palette, false);
                delBtn.Click += delegate
                {
                    _settings.Profiles.Remove(prof);
                    SaveSettings();
                    ApplyThemeAndBuild();
                };
                btns.Children.Add(delBtn);
                row.Children.Add(btns);

                StackPanel info = new StackPanel();
                info.Children.Add(new TextBlock { Text = prof.Name, FontWeight = FontWeights.SemiBold, Foreground = _palette.TextPrimary });
                info.Children.Add(new TextBlock
                {
                    Text = string.Format("B: {0}% • C: {1}% • RGB: {2}/{3}/{4} • DV: {5}% • Dim: {6}% • Warm: {7}%",
                        prof.Brightness.HasValue ? prof.Brightness.Value.ToString() : "-",
                        prof.Contrast.HasValue ? prof.Contrast.Value.ToString() : "-",
                        prof.RedGain.HasValue ? prof.RedGain.Value.ToString() : "-",
                        prof.GreenGain.HasValue ? prof.GreenGain.Value.ToString() : "-",
                        prof.BlueGain.HasValue ? prof.BlueGain.Value.ToString() : "-",
                        prof.DigitalVibrance.HasValue ? prof.DigitalVibrance.Value.ToString() : "-",
                        prof.SoftwareDimPercent,
                        prof.SoftwareWarmthPercent),
                    FontSize = 11,
                    Foreground = _palette.TextSecondary
                });
                row.Children.Add(info);
                listStack.Children.Add(row);
            }
            sp.Children.Add(UiTheme.CreateCard(_palette, listStack));

            sv.Content = sp;
            return sv;
        }

        // --- Tab 3: Hotkeys ---

        private UIElement BuildHotkeysTab()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) };
            StackPanel sp = new StackPanel();

            StackPanel hkCard = new StackPanel();
            hkCard.Children.Add(SectionHeading("Global Hotkeys (Work Even in Fullscreen Games)"));
            hkCard.Children.Add(new TextBlock
            {
                Text = "Each hotkey executes any ClickMonitorDDC-compatible command (e.g. 'b +10', 'c -5', 'p Night', or 't b 15 t b 85').",
                FontSize = 11.5,
                Foreground = _palette.TextSecondary,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 8)
            });

            for (int i = 0; i < _settings.Hotkeys.Count; i++)
            {
                HotkeyBinding hk = _settings.Hotkeys[i];
                Grid row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                CheckBox cb = new CheckBox { IsChecked = hk.Enabled, VerticalAlignment = VerticalAlignment.Center };
                cb.Checked += delegate { hk.Enabled = true; SaveSettings(); };
                cb.Unchecked += delegate { hk.Enabled = false; SaveSettings(); };
                Grid.SetColumn(cb, 0);
                row.Children.Add(cb);

                TextBlock name = new TextBlock { Text = hk.DisplayName, VerticalAlignment = VerticalAlignment.Center, Foreground = _palette.TextPrimary, FontWeight = FontWeights.SemiBold };
                Grid.SetColumn(name, 1);
                row.Children.Add(name);

                Border shortcutBadge = UiTheme.CreateBadge(FormatHotkey(hk), _palette.BadgeBg, _palette.BadgeText);
                shortcutBadge.HorizontalAlignment = HorizontalAlignment.Left;
                Grid.SetColumn(shortcutBadge, 2);
                row.Children.Add(shortcutBadge);

                TextBox cmdBox = new TextBox { Text = hk.Command, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
                cmdBox.LostFocus += delegate { hk.Command = cmdBox.Text; SaveSettings(); };
                Grid.SetColumn(cmdBox, 3);
                row.Children.Add(cmdBox);

                hkCard.Children.Add(row);
            }

            sp.Children.Add(UiTheme.CreateCard(_palette, hkCard));
            sv.Content = sp;
            return sv;
        }

        // --- Tab 4: Automation (Schedules & Per-App Auto-Profiles) ---

        private UIElement BuildAutomationTab()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) };
            StackPanel sp = new StackPanel();

            // Time-based Schedules
            StackPanel schedStack = new StackPanel();
            schedStack.Children.Add(SectionHeading("Time-of-Day Auto-Schedules"));
            schedStack.Children.Add(MakeCheck("Enable automatic time-of-day profile switching", _settings.EnableSchedules, delegate(bool v) { _settings.EnableSchedules = v; SaveSettings(); }));

            for (int i = 0; i < _settings.Schedules.Count; i++)
            {
                ScheduleRule rule = _settings.Schedules[i];
                DockPanel row = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
                CheckBox en = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                en.Checked += delegate { rule.Enabled = true; SaveSettings(); };
                en.Unchecked += delegate { rule.Enabled = false; SaveSettings(); };
                DockPanel.SetDock(en, Dock.Left);
                row.Children.Add(en);

                Button del = UiTheme.CreatePillButton("Remove", _palette, false);
                del.Click += delegate { _settings.Schedules.Remove(rule); SaveSettings(); ApplyThemeAndBuild(); };
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);

                TextBlock info = new TextBlock
                {
                    Text = string.Format("At {0}  →  Apply Profile '{1}'", rule.TimeFormatted, rule.ProfileName),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = _palette.TextPrimary
                };
                row.Children.Add(info);
                schedStack.Children.Add(row);
            }

            // Add schedule bar
            StackPanel addSched = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            TextBox timeBox = new TextBox { Width = 70, Height = 26, Text = "20:00", VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            ComboBox profCombo = BuildProfileCombo();
            profCombo.Width = 150;
            profCombo.Margin = new Thickness(0, 0, 6, 0);
            Button addSchedBtn = UiTheme.CreatePillButton("+ Add Schedule", _palette, true);
            addSchedBtn.Click += delegate
            {
                string[] parts = (timeBox.Text ?? "").Split(':');
                int h, m;
                if (parts.Length == 2 && int.TryParse(parts[0], out h) && int.TryParse(parts[1], out m) && h >= 0 && h <= 23 && m >= 0 && m <= 59 && profCombo.SelectedItem != null)
                {
                    _settings.Schedules.Add(new ScheduleRule { Enabled = true, Hour = h, Minute = m, ProfileName = profCombo.SelectedItem.ToString() });
                    _settings.EnableSchedules = true;
                    SaveSettings();
                    ApplyThemeAndBuild();
                }
            };
            addSched.Children.Add(timeBox);
            addSched.Children.Add(profCombo);
            addSched.Children.Add(addSchedBtn);
            schedStack.Children.Add(addSched);
            sp.Children.Add(UiTheme.CreateCard(_palette, schedStack));

            // Per-App Rules (Event-Driven, Zero Polling)
            StackPanel appStack = new StackPanel();
            appStack.Children.Add(SectionHeading("Per-Application Auto-Profiles (Event-Driven, Zero Polling)"));
            appStack.Children.Add(MakeCheck("Automatically switch profiles when specific apps take focus", _settings.EnableAppRules, delegate(bool v) { _settings.EnableAppRules = v; SaveSettings(); }));

            for (int i = 0; i < _settings.AppRules.Count; i++)
            {
                AppProfileRule rule = _settings.AppRules[i];
                DockPanel row = new DockPanel { Margin = new Thickness(0, 6, 0, 2) };
                CheckBox en = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                en.Checked += delegate { rule.Enabled = true; SaveSettings(); };
                en.Unchecked += delegate { rule.Enabled = false; SaveSettings(); };
                DockPanel.SetDock(en, Dock.Left);
                row.Children.Add(en);

                Button del = UiTheme.CreatePillButton("Remove", _palette, false);
                del.Click += delegate { _settings.AppRules.Remove(rule); SaveSettings(); ApplyThemeAndBuild(); };
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);

                TextBlock info = new TextBlock
                {
                    Text = string.Format("{0}  →  '{1}'{2}", rule.ProcessName, rule.ProfileName, rule.RestoreOnExit ? " (Restore on exit)" : ""),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = _palette.TextPrimary
                };
                row.Children.Add(info);
                appStack.Children.Add(row);
            }

            StackPanel addApp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            TextBox procBox = new TextBox { Width = 140, Height = 26, Text = "photoshop.exe", VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            ComboBox appProfCombo = BuildProfileCombo();
            appProfCombo.Width = 140;
            appProfCombo.Margin = new Thickness(0, 0, 6, 0);
            Button addAppBtn = UiTheme.CreatePillButton("+ Add App Rule", _palette, true);
            addAppBtn.Click += delegate
            {
                string pn = (procBox.Text ?? "").Trim();
                if (!string.IsNullOrEmpty(pn) && appProfCombo.SelectedItem != null)
                {
                    if (!pn.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) pn += ".exe";
                    _settings.AppRules.Add(new AppProfileRule { Enabled = true, ProcessName = pn, ProfileName = appProfCombo.SelectedItem.ToString(), RestoreOnExit = true });
                    _settings.EnableAppRules = true;
                    SaveSettings();
                    ApplyThemeAndBuild();
                }
            };
            addApp.Children.Add(procBox);
            addApp.Children.Add(appProfCombo);
            addApp.Children.Add(addAppBtn);
            appStack.Children.Add(addApp);

            sp.Children.Add(UiTheme.CreateCard(_palette, appStack));
            sv.Content = sp;
            return sv;
        }

        // --- Tab 5: Diagnostics & CLI ---

        private UIElement BuildDiagnosticsTab()
        {
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10) };
            StackPanel sp = new StackPanel();

            // Live CLI Tester
            StackPanel cliCard = new StackPanel();
            cliCard.Children.Add(SectionHeading("ClickMonitorDDC Command Runner"));
            DockPanel runRow = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            TextBox cmdInput = new TextBox { Height = 28, Text = "b 75 c 70", VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            TextBox cmdOut = new TextBox
            {
                IsReadOnly = true,
                Height = 62,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = _palette.SubtleBg,
                Foreground = _palette.TextPrimary,
                BorderBrush = _palette.CardBorder
            };

            Button runBtn = UiTheme.CreatePillButton("Run Command", _palette, true);
            runBtn.Click += delegate
            {
                List<string> toks = CliExecutor.Tokenize(cmdInput.Text);
                string res = _cli.Execute(toks.ToArray());
                cmdOut.Text = string.IsNullOrEmpty(res) ? "(Executed)" : res;
            };
            DockPanel.SetDock(runBtn, Dock.Right);
            runRow.Children.Add(runBtn);
            runRow.Children.Add(cmdInput);
            cliCard.Children.Add(runRow);
            cliCard.Children.Add(cmdOut);
            sp.Children.Add(UiTheme.CreateCard(_palette, cliCard));

            // Monitor Capabilities & HDR/ACM Dump
            StackPanel diagCard = new StackPanel();
            diagCard.Children.Add(SectionHeading("Detected Displays, Windows 11 HDR/ACM & MCCS Capabilities"));

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("NVIDIA NVAPI: " + _controller.NvidiaStatusMessage);
            sb.AppendLine();
            sb.AppendLine(_cli.FormatMonitorList());
            List<MonitorState> mons = _controller.GetMonitors();
            for (int i = 0; i < mons.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(mons[i].Capabilities.RawString))
                {
                    sb.AppendLine(string.Format("[{0}] Raw MCCS Capabilities:", i + 1));
                    sb.AppendLine(mons[i].Capabilities.RawString);
                    sb.AppendLine();
                }
            }
            sb.AppendLine(CliExecutor.GetHelpText());

            TextBox diagBox = new TextBox
            {
                IsReadOnly = true,
                Height = 220,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Text = sb.ToString(),
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = _palette.SubtleBg,
                Foreground = _palette.TextPrimary,
                BorderBrush = _palette.CardBorder
            };
            diagCard.Children.Add(diagBox);
            sp.Children.Add(UiTheme.CreateCard(_palette, diagCard));

            sv.Content = sp;
            return sv;
        }

        private TextBlock SectionHeading(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.TextPrimary,
                Margin = new Thickness(0, 0, 0, 6)
            };
        }

        private CheckBox MakeCheck(string text, bool isChecked, Action<bool> onChange)
        {
            CheckBox cb = new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                Foreground = _palette.TextPrimary,
                Margin = new Thickness(0, 4, 0, 4)
            };
            cb.Checked += delegate { onChange(true); };
            cb.Unchecked += delegate { onChange(false); };
            return cb;
        }

        private ComboBox BuildProfileCombo()
        {
            ComboBox cb = new ComboBox { Height = 26 };
            for (int i = 0; i < _settings.Profiles.Count; i++)
                cb.Items.Add(_settings.Profiles[i].Name);
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
            return cb;
        }

        private static string FormatHotkey(HotkeyBinding hk)
        {
            List<string> parts = new List<string>();
            if ((hk.Modifiers & Native.NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((hk.Modifiers & Native.NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
            if ((hk.Modifiers & Native.NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
            if ((hk.Modifiers & Native.NativeMethods.MOD_WIN) != 0) parts.Add("Win");

            string keyName;
            switch (hk.VirtualKey)
            {
                case 0x26: keyName = "Up"; break;
                case 0x28: keyName = "Down"; break;
                case 0x25: keyName = "Left"; break;
                case 0x27: keyName = "Right"; break;
                default:
                    if (hk.VirtualKey >= 0x30 && hk.VirtualKey <= 0x5A)
                        keyName = ((char)hk.VirtualKey).ToString();
                    else
                        keyName = string.Format("0x{0:X2}", hk.VirtualKey);
                    break;
            }
            parts.Add(keyName);
            return string.Join("+", parts.ToArray());
        }
    }
}
