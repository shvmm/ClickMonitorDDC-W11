using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ClickMonitorDDCW11.Core;
using ClickMonitorDDCW11.Native;

namespace ClickMonitorDDCW11.UI
{
    public sealed class FlyoutWindow : Window
    {
        private readonly DdcMonitorController _controller;
        private readonly AppSettings _settings;
        private readonly Action _onOpenSettings;
        private readonly Action _onSettingsChanged;
        private readonly Action _onRequestRefresh;

        private ThemePalette _palette;
        private int _selectedMonitorIndex;
        private bool _isUpdatingUi;
        private bool _suppressAutoHide;
        private bool _colorExpanded = true;

        private Grid _rootGrid;
        private StackPanel _contentStack;

        public FlyoutWindow(
            DdcMonitorController controller,
            AppSettings settings,
            Action onOpenSettings,
            Action onSettingsChanged,
            Action onRequestRefresh)
        {
            _controller = controller;
            _settings = settings;
            _onOpenSettings = onOpenSettings;
            _onSettingsChanged = onSettingsChanged;
            _onRequestRefresh = onRequestRefresh;

            _palette = UiTheme.Resolve(_settings.ThemeMode);

            WindowStyle = WindowStyle.None;
            AllowsTransparency = false; // Enables native Windows 11 DWM rounded corners + hardware shadow
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 396;
            MaxHeight = 720;
            SizeToContent = SizeToContent.Height;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");

            _rootGrid = new Grid();
            ScrollViewer sv = new ScrollViewer();
            sv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sv.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            sv.Padding = new Thickness(14, 12, 14, 12);

            _contentStack = new StackPanel();
            sv.Content = _contentStack;
            _rootGrid.Children.Add(sv);
            Content = _rootGrid;

            SourceInitialized += delegate
            {
                ApplyThemeAndChrome();
            };

            Deactivated += delegate
            {
                if (!_suppressAutoHide && IsVisible)
                    Hide();
            };

            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    Hide();
                    e.Handled = true;
                }
            };
        }

        public void ApplyThemeAndChrome()
        {
            _palette = UiTheme.Resolve(_settings.ThemeMode);
            Background = _palette.WindowBg;
            Foreground = _palette.TextPrimary;
            UiTheme.ApplyWindows11WindowChrome(this, _palette);
            RebuildUi();
        }

        public void ToggleNearTray()
        {
            if (IsVisible)
            {
                Hide();
                return;
            }
            ShowNearTray();
        }

        public void ShowNearTray()
        {
            ApplyThemeAndChrome();
            UpdateLayout();
            PositionAboveTaskbar();
            Show();
            Activate();
            Focus();
        }

        private void PositionAboveTaskbar()
        {
            try
            {
                Rect workArea = SystemParameters.WorkArea;
                // Keep flyout nicely anchored near bottom-right system tray (respecting taskbar edge)
                double margin = 12;
                double left = workArea.Right - Width - margin;
                double heightEst = ActualHeight > 50 ? ActualHeight : Math.Min(MaxHeight, 560);
                double top = workArea.Bottom - heightEst - margin;

                if (top < workArea.Top + margin)
                    top = workArea.Top + margin;
                if (left < workArea.Left + margin)
                    left = workArea.Left + margin;

                Left = left;
                Top = top;
            }
            catch { }
        }

        public void RebuildUi()
        {
            _isUpdatingUi = true;
            try
            {
                _contentStack.Children.Clear();
                List<MonitorState> monitors = _controller.GetMonitors();

                if (_selectedMonitorIndex >= monitors.Count)
                    _selectedMonitorIndex = 0;

                // 1. Header bar
                _contentStack.Children.Add(BuildHeader(monitors));

                if (monitors.Count == 0)
                {
                    TextBlock empty = new TextBlock();
                    empty.Text = "No active monitors detected. Click Refresh to scan again.";
                    empty.Foreground = _palette.TextSecondary;
                    empty.TextWrapping = TextWrapping.Wrap;
                    empty.Margin = new Thickness(4, 12, 4, 12);
                    _contentStack.Children.Add(UiTheme.CreateCard(_palette, empty));
                    return;
                }

                // 2. Multi-monitor tab selector
                if (monitors.Count > 1)
                {
                    _contentStack.Children.Add(BuildMonitorTabs(monitors));
                }

                MonitorState active = monitors[_selectedMonitorIndex];

                // 3. Monitor summary & Win11 HDR/ACM status card
                _contentStack.Children.Add(BuildMonitorInfoCard(active));

                // 4. Brightness control card
                if (active.Brightness.Supported)
                {
                    _contentStack.Children.Add(BuildSliderCard(
                        "Brightness",
                        active.Brightness.Percent,
                        _palette.Accent,
                        true,
                        delegate(int val) { ApplyBrightness(val); }));
                }

                // 5. Contrast control card
                if (active.Contrast.Supported)
                {
                    _contentStack.Children.Add(BuildSliderCard(
                        "Contrast",
                        active.Contrast.Percent,
                        _palette.Accent,
                        true,
                        delegate(int val) { ApplyContrast(val); }));
                }

                // 6. Color, RGB Gain, Saturation & Software Dim/Warmth card
                _contentStack.Children.Add(BuildColorCard(active));

                // 7. Input Source, Speaker Volume & Standby card
                if (active.InputSourceSupported || active.Volume.Supported || active.Backend == MonitorControlBackend.DdcCi)
                {
                    _contentStack.Children.Add(BuildDeviceControlsCard(active));
                }

                // 8. Quick Profiles strip
                if (_settings.Profiles != null && _settings.Profiles.Count > 0)
                {
                    _contentStack.Children.Add(BuildProfilesCard());
                }

                // Footer tip
                TextBlock tip = new TextBlock();
                tip.Text = "Tip: Scroll wheel over the tray icon adjusts Brightness (Ctrl+Scroll = Contrast)";
                tip.FontSize = 10.5;
                tip.Foreground = _palette.TextSecondary;
                tip.HorizontalAlignment = HorizontalAlignment.Center;
                tip.Margin = new Thickness(0, 2, 0, 0);
                _contentStack.Children.Add(tip);
            }
            finally
            {
                _isUpdatingUi = false;
            }
        }

        private UIElement BuildHeader(List<MonitorState> monitors)
        {
            DockPanel header = new DockPanel();
            header.Margin = new Thickness(0, 0, 0, 10);

            StackPanel rightBtns = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(rightBtns, Dock.Right);

            if (monitors.Count > 1)
            {
                Button syncBtn = UiTheme.CreatePillButton(_settings.SyncMonitors ? "Sync: On" : "Sync: Off", _palette, _settings.SyncMonitors);
                syncBtn.ToolTip = "Apply slider changes to all monitors simultaneously";
                syncBtn.Margin = new Thickness(0, 0, 6, 0);
                syncBtn.Click += delegate
                {
                    _settings.SyncMonitors = !_settings.SyncMonitors;
                    if (_onSettingsChanged != null) _onSettingsChanged();
                    RebuildUi();
                };
                rightBtns.Children.Add(syncBtn);
            }

            Button themeBtn = UiTheme.CreateIconButton(_palette.IsDark ? "Light" : "Dark", "Switch Light / Dark theme", _palette);
            themeBtn.Margin = new Thickness(0, 0, 6, 0);
            themeBtn.Click += delegate
            {
                _settings.ThemeMode = _palette.IsDark ? "Light" : "Dark";
                if (_onSettingsChanged != null) _onSettingsChanged();
                ApplyThemeAndChrome();
            };
            rightBtns.Children.Add(themeBtn);

            Button refreshBtn = UiTheme.CreateIconButton("↻", "Re-scan HDMI/DDC monitors", _palette);
            refreshBtn.Margin = new Thickness(0, 0, 6, 0);
            refreshBtn.Click += delegate
            {
                if (_onRequestRefresh != null) _onRequestRefresh();
            };
            rightBtns.Children.Add(refreshBtn);

            Button settingsBtn = UiTheme.CreateIconButton("⚙", "Settings, Hotkeys & Profiles", _palette);
            settingsBtn.Click += delegate
            {
                Hide();
                if (_onOpenSettings != null) _onOpenSettings();
            };
            rightBtns.Children.Add(settingsBtn);

            header.Children.Add(rightBtns);

            StackPanel titleStack = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            TextBlock title = new TextBlock();
            title.Text = "ClickMonitorDDC";
            title.FontSize = 15;
            title.FontWeight = FontWeights.SemiBold;
            title.Foreground = _palette.TextPrimary;

            TextBlock sub = new TextBlock();
            sub.Text = "Windows 11 Edition";
            sub.FontSize = 10.5;
            sub.Foreground = _palette.TextSecondary;

            titleStack.Children.Add(title);
            titleStack.Children.Add(sub);
            header.Children.Add(titleStack);

            return header;
        }

        private UIElement BuildMonitorTabs(List<MonitorState> monitors)
        {
            WrapPanel tabs = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            for (int i = 0; i < monitors.Count; i++)
            {
                int idx = i;
                bool isSel = (idx == _selectedMonitorIndex);
                string label = string.Format("{0}. {1}", idx + 1, Truncate(monitors[idx].FriendlyName, 18));
                Button tabBtn = UiTheme.CreatePillButton(label, _palette, isSel);
                tabBtn.Margin = new Thickness(0, 0, 6, 4);
                tabBtn.Click += delegate
                {
                    _selectedMonitorIndex = idx;
                    RebuildUi();
                };
                tabs.Children.Add(tabBtn);
            }
            return tabs;
        }

        private UIElement BuildMonitorInfoCard(MonitorState m)
        {
            StackPanel stack = new StackPanel();

            DockPanel top = new DockPanel();
            StackPanel badges = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(badges, Dock.Right);

            badges.Children.Add(UiTheme.CreateBadge(m.ConnectionType, _palette.BadgeBg, _palette.BadgeText));
            string backendLabel = m.Backend == MonitorControlBackend.DdcCi ? "DDC/CI" :
                                  m.Backend == MonitorControlBackend.WmiInternal ? "WMI" : "Overlay";
            badges.Children.Add(UiTheme.CreateBadge(backendLabel, _palette.SubtleBg, _palette.TextSecondary));

            if (m.HdrActive)
            {
                badges.Children.Add(UiTheme.CreateBadge("HDR", _palette.WarningBg, _palette.WarningText));
            }
            else if (m.AcmActive)
            {
                badges.Children.Add(UiTheme.CreateBadge("ACM", _palette.BadgeBg, _palette.BadgeText));
            }
            if (m.DigitalVibranceSupported)
            {
                Brush nvBg = new SolidColorBrush(_palette.IsDark ? Color.FromRgb(27, 58, 28) : Color.FromRgb(220, 252, 231));
                Brush nvFg = new SolidColorBrush(_palette.IsDark ? Color.FromRgb(134, 239, 172) : Color.FromRgb(21, 128, 61));
                badges.Children.Add(UiTheme.CreateBadge("NV DVC", nvBg, nvFg));
            }

            top.Children.Add(badges);

            TextBlock name = new TextBlock();
            name.Text = m.FriendlyName;
            name.FontSize = 13.5;
            name.FontWeight = FontWeights.SemiBold;
            name.Foreground = _palette.TextPrimary;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(name);

            stack.Children.Add(top);

            string details = string.Format("{0}×{1}", m.BoundsWidth, m.BoundsHeight);
            if (m.BitsPerColorChannel > 0)
                details += string.Format(" • {0}-bit", m.BitsPerColorChannel);
            if (m.HdrActive && m.SdrWhiteLevelNits > 0)
                details += string.Format(" • SDR White: {0} nits", m.SdrWhiteLevelNits);
            if (!string.IsNullOrWhiteSpace(m.Capabilities.MccsVersion))
                details += string.Format(" • MCCS {0}", m.Capabilities.MccsVersion);

            TextBlock detailText = new TextBlock();
            detailText.Text = details;
            detailText.FontSize = 11;
            detailText.Foreground = _palette.TextSecondary;
            detailText.Margin = new Thickness(0, 3, 0, 0);
            stack.Children.Add(detailText);

            if (m.HdrActive)
            {
                Border warn = new Border();
                warn.Background = _palette.WarningBg;
                warn.BorderBrush = _palette.WarningBorder;
                warn.BorderThickness = new Thickness(1);
                warn.CornerRadius = new CornerRadius(6);
                warn.Padding = new Thickness(8, 5, 8, 5);
                warn.Margin = new Thickness(0, 7, 0, 0);

                TextBlock wt = new TextBlock();
                wt.Text = "Windows HDR is active. Some HDMI monitors lock Contrast/RGB OSD controls in HDR; Software Dim & Warmth still work.";
                wt.FontSize = 10.5;
                wt.Foreground = _palette.WarningText;
                wt.TextWrapping = TextWrapping.Wrap;
                warn.Child = wt;
                stack.Children.Add(warn);
            }
            else if (m.Backend == MonitorControlBackend.None)
            {
                Border warn = new Border();
                warn.Background = _palette.WarningBg;
                warn.BorderBrush = _palette.WarningBorder;
                warn.BorderThickness = new Thickness(1);
                warn.CornerRadius = new CornerRadius(6);
                warn.Padding = new Thickness(8, 5, 8, 5);
                warn.Margin = new Thickness(0, 7, 0, 0);

                TextBlock wt = new TextBlock();
                wt.Text = "DDC/CI did not respond on this display. Check that DDC/CI is enabled in your monitor's OSD menu (Software Dim/Warmth remains active).";
                wt.FontSize = 10.5;
                wt.Foreground = _palette.WarningText;
                wt.TextWrapping = TextWrapping.Wrap;
                warn.Child = wt;
                stack.Children.Add(warn);
            }

            return UiTheme.CreateCard(_palette, stack);
        }

        private UIElement BuildSliderCard(string title, int currentValue, Brush accent, bool showQuickButtons, Action<int> onChanged)
        {
            StackPanel sp = new StackPanel();

            DockPanel top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            TextBlock valText = new TextBlock();
            valText.Text = currentValue + "%";
            valText.FontSize = 12.5;
            valText.FontWeight = FontWeights.SemiBold;
            valText.Foreground = _palette.Accent;
            DockPanel.SetDock(valText, Dock.Right);
            top.Children.Add(valText);

            TextBlock lbl = new TextBlock();
            lbl.Text = title;
            lbl.FontSize = 12.5;
            lbl.FontWeight = FontWeights.SemiBold;
            lbl.Foreground = _palette.TextPrimary;
            top.Children.Add(lbl);
            sp.Children.Add(top);

            Slider slider = UiTheme.CreateFluentSlider(0, 100, currentValue, accent, _palette);
            slider.ValueChanged += delegate(object s, RoutedPropertyChangedEventArgs<double> e)
            {
                int v = (int)Math.Round(e.NewValue);
                valText.Text = v + "%";
                if (!_isUpdatingUi && onChanged != null)
                    onChanged(v);
            };
            sp.Children.Add(slider);

            if (showQuickButtons)
            {
                UniformGridStylePresetRow(sp, new int[] { 0, 25, 50, 75, 100 }, delegate(int preset)
                {
                    slider.Value = preset;
                });
            }

            return UiTheme.CreateCard(_palette, sp);
        }

        private void UniformGridStylePresetRow(StackPanel parent, int[] values, Action<int> onPick)
        {
            Grid g = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            for (int i = 0; i < values.Length; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                int preset = values[i];
                Button b = UiTheme.CreatePillButton(preset.ToString(), _palette, false);
                b.FontSize = 10.5;
                b.Padding = new Thickness(4, 2, 4, 2);
                b.Margin = new Thickness(i == 0 ? 0 : 3, 0, i == values.Length - 1 ? 0 : 3, 0);
                b.Click += delegate { onPick(preset); };
                Grid.SetColumn(b, i);
                g.Children.Add(b);
            }
            parent.Children.Add(g);
        }

        private UIElement BuildColorCard(MonitorState m)
        {
            StackPanel sp = new StackPanel();

            DockPanel header = new DockPanel { Margin = new Thickness(0, 0, 0, _colorExpanded ? 8 : 0) };
            Button toggleBtn = UiTheme.CreatePillButton(_colorExpanded ? "Hide" : "Show", _palette, false);
            toggleBtn.FontSize = 10.5;
            toggleBtn.Padding = new Thickness(8, 2, 8, 2);
            toggleBtn.Click += delegate
            {
                _colorExpanded = !_colorExpanded;
                RebuildUi();
            };
            DockPanel.SetDock(toggleBtn, Dock.Right);
            header.Children.Add(toggleBtn);

            TextBlock title = new TextBlock();
            title.Text = "Color, RGB & Warmth";
            title.FontSize = 12.5;
            title.FontWeight = FontWeights.SemiBold;
            title.Foreground = _palette.TextPrimary;
            title.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(title);
            sp.Children.Add(header);

            if (!_colorExpanded)
                return UiTheme.CreateCard(_palette, sp);

            // Hardware Color Preset (VCP 0x14)
            if (m.ColorPresetSupported && m.AvailableColorPresets.Count > 0)
            {
                DockPanel row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                TextBlock lbl = new TextBlock
                {
                    Text = "Color Preset",
                    FontSize = 11.5,
                    Foreground = _palette.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = 90
                };
                DockPanel.SetDock(lbl, Dock.Left);
                row.Children.Add(lbl);

                ComboBox cb = new ComboBox { Height = 26, FontSize = 11.5 };
                int selIdx = 0;
                for (int i = 0; i < m.AvailableColorPresets.Count; i++)
                {
                    uint code = m.AvailableColorPresets[i];
                    cb.Items.Add(new ComboBoxItem { Content = VcpCodes.GetColorPresetName(code), Tag = code });
                    if (code == m.CurrentColorPreset) selIdx = i;
                }
                cb.SelectedIndex = selIdx;
                cb.DropDownOpened += delegate { _suppressAutoHide = true; };
                cb.DropDownClosed += delegate { _suppressAutoHide = false; };
                cb.SelectionChanged += delegate
                {
                    if (_isUpdatingUi) return;
                    ComboBoxItem item = cb.SelectedItem as ComboBoxItem;
                    if (item != null && item.Tag is uint)
                        ApplyColorPreset((uint)item.Tag);
                };
                row.Children.Add(cb);
                sp.Children.Add(row);
            }

            // Hardware RGB Gains (0x16, 0x18, 0x1A)
            if (m.RedGain.Supported || m.GreenGain.Supported || m.BlueGain.Supported)
            {
                Brush redBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                Brush greenBrush = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                Brush blueBrush = new SolidColorBrush(Color.FromRgb(37, 99, 235));

                Slider rSlider = null, gSlider = null, bSlider = null;

                if (m.RedGain.Supported)
                    rSlider = AddMiniSlider(sp, "Red Gain", m.RedGain.Percent, 0, 100, redBrush, delegate(int v) { ApplyRgb(VcpCodes.RedGain, v); });
                if (m.GreenGain.Supported)
                    gSlider = AddMiniSlider(sp, "Green Gain", m.GreenGain.Percent, 0, 100, greenBrush, delegate(int v) { ApplyRgb(VcpCodes.GreenGain, v); });
                if (m.BlueGain.Supported)
                    bSlider = AddMiniSlider(sp, "Blue Gain", m.BlueGain.Percent, 0, 100, blueBrush, delegate(int v) { ApplyRgb(VcpCodes.BlueGain, v); });

                Button resetRgb = UiTheme.CreatePillButton("Reset RGB (100%)", _palette, false);
                resetRgb.FontSize = 10.5;
                resetRgb.HorizontalAlignment = HorizontalAlignment.Right;
                resetRgb.Margin = new Thickness(0, 2, 0, 6);
                resetRgb.Click += delegate
                {
                    if (rSlider != null) rSlider.Value = 100;
                    if (gSlider != null) gSlider.Value = 100;
                    if (bSlider != null) bSlider.Value = 100;
                };
                sp.Children.Add(resetRgb);
            }

            // Hardware Saturation (0x8A)
            if (m.Saturation.Supported)
            {
                AddMiniSlider(sp, "Saturation", m.Saturation.Percent, 0, 100,
                    new SolidColorBrush(Color.FromRgb(147, 51, 234)),
                    delegate(int v) { ApplySaturation(v); });
            }

            // NVIDIA Digital Vibrance (NVAPI GPU saturation)
            if (m.DigitalVibranceSupported)
            {
                Brush nvBrush = new SolidColorBrush(Color.FromRgb(101, 163, 13)); // Crisp NVIDIA green
                Slider dvSlider = AddMiniSlider(sp, "Digital Vibrance", m.DigitalVibrancePercent, 0, 100,
                    nvBrush,
                    delegate(int v) { ApplyDigitalVibrance(v); });

                int defPct = m.DigitalVibranceDefaultPercent;
                Button resetDv = UiTheme.CreatePillButton(string.Format("Reset Vibrance ({0}%)", defPct), _palette, false);
                resetDv.FontSize = 10.5;
                resetDv.HorizontalAlignment = HorizontalAlignment.Right;
                resetDv.Margin = new Thickness(0, 2, 0, 6);
                resetDv.Click += delegate
                {
                    dvSlider.Value = defPct;
                };
                sp.Children.Add(resetDv);
            }

            // Software Night Warmth & Extra Dimming (HDR/ACM safe!)
            Border sep = new Border { Height = 1, Background = _palette.CardBorder, Margin = new Thickness(0, 4, 0, 6) };
            sp.Children.Add(sep);

            AddMiniSlider(sp, "Warmth (HDR-Safe)", m.SoftwareWarmthPercent, 0, 100,
                new SolidColorBrush(Color.FromRgb(234, 88, 12)),
                delegate(int v) { ApplySoftwareWarmth(v); });

            AddMiniSlider(sp, "Extra Dimming", m.SoftwareDimPercent, 0, 85,
                _palette.TextSecondary,
                delegate(int v) { ApplySoftwareDim(v); });

            return UiTheme.CreateCard(_palette, sp);
        }

        private Slider AddMiniSlider(StackPanel parent, string label, int value, double min, double max, Brush accent, Action<int> onChanged)
        {
            Grid g = new Grid { Margin = new Thickness(0, 1, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            TextBlock lbl = new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = _palette.TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lbl, 0);
            g.Children.Add(lbl);

            TextBlock val = new TextBlock
            {
                Text = value + "%",
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.TextPrimary,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(val, 2);
            g.Children.Add(val);

            Slider sl = UiTheme.CreateFluentSlider(min, max, value, accent, _palette);
            sl.ValueChanged += delegate(object s, RoutedPropertyChangedEventArgs<double> e)
            {
                int iv = (int)Math.Round(e.NewValue);
                val.Text = iv + "%";
                if (!_isUpdatingUi && onChanged != null)
                    onChanged(iv);
            };
            Grid.SetColumn(sl, 1);
            g.Children.Add(sl);

            parent.Children.Add(g);
            return sl;
        }

        private UIElement BuildDeviceControlsCard(MonitorState m)
        {
            StackPanel sp = new StackPanel();

            if (m.Volume.Supported)
            {
                AddMiniSlider(sp, "Monitor Volume", m.Volume.Percent, 0, 100, _palette.Accent, delegate(int v)
                {
                    ApplyVolume(v);
                });
            }

            DockPanel row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };

            Button standbyBtn = UiTheme.CreatePillButton("Standby", _palette, false);
            standbyBtn.ToolTip = "Put this monitor into hardware standby (VCP 0xD6)";
            standbyBtn.Click += delegate
            {
                _controller.SetPowerMode(_selectedMonitorIndex, 4);
                Hide();
            };
            DockPanel.SetDock(standbyBtn, Dock.Right);
            row.Children.Add(standbyBtn);

            if (m.InputSourceSupported && m.AvailableInputSources.Count > 0)
            {
                TextBlock lbl = new TextBlock
                {
                    Text = "Input:",
                    FontSize = 11.5,
                    Foreground = _palette.TextSecondary,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                DockPanel.SetDock(lbl, Dock.Left);
                row.Children.Add(lbl);

                ComboBox cb = new ComboBox { Height = 26, FontSize = 11.5, Margin = new Thickness(0, 0, 8, 0) };
                int selIdx = 0;
                for (int i = 0; i < m.AvailableInputSources.Count; i++)
                {
                    uint code = m.AvailableInputSources[i];
                    cb.Items.Add(new ComboBoxItem { Content = VcpCodes.GetInputSourceName(code), Tag = code });
                    if (code == m.CurrentInputSource) selIdx = i;
                }
                cb.SelectedIndex = selIdx;
                cb.DropDownOpened += delegate { _suppressAutoHide = true; };
                cb.DropDownClosed += delegate { _suppressAutoHide = false; };
                cb.SelectionChanged += delegate
                {
                    if (_isUpdatingUi) return;
                    ComboBoxItem item = cb.SelectedItem as ComboBoxItem;
                    if (item != null && item.Tag is uint)
                        _controller.SetInputSource(_selectedMonitorIndex, (uint)item.Tag);
                };
                row.Children.Add(cb);
            }

            sp.Children.Add(row);
            return UiTheme.CreateCard(_palette, sp);
        }

        private UIElement BuildProfilesCard()
        {
            StackPanel sp = new StackPanel();
            TextBlock lbl = new TextBlock
            {
                Text = "Quick Profiles",
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = _palette.TextSecondary,
                Margin = new Thickness(0, 0, 0, 6)
            };
            sp.Children.Add(lbl);

            WrapPanel wp = new WrapPanel();
            for (int i = 0; i < _settings.Profiles.Count; i++)
            {
                MonitorProfile prof = _settings.Profiles[i];
                Button btn = UiTheme.CreatePillButton(prof.Name, _palette, false);
                btn.Margin = new Thickness(0, 0, 6, 4);
                btn.Click += delegate
                {
                    _controller.ApplyProfile(prof, _settings.SyncMonitors ? (int?)null : _selectedMonitorIndex);
                    RebuildUi();
                };
                wp.Children.Add(btn);
            }
            sp.Children.Add(wp);

            return UiTheme.CreateCard(_palette, sp);
        }

        // --- Sync-aware control dispatchers ---

        private void ForEachTarget(Action<int> action)
        {
            List<MonitorState> monitors = _controller.GetMonitors();
            if (_settings.SyncMonitors)
            {
                for (int i = 0; i < monitors.Count; i++)
                    action(i);
            }
            else if (_selectedMonitorIndex >= 0 && _selectedMonitorIndex < monitors.Count)
            {
                action(_selectedMonitorIndex);
            }
        }

        private void ApplyBrightness(int v) { ForEachTarget(delegate(int idx) { _controller.SetBrightness(idx, v); }); }
        private void ApplyContrast(int v) { ForEachTarget(delegate(int idx) { _controller.SetContrast(idx, v); }); }
        private void ApplyRgb(byte code, int v) { ForEachTarget(delegate(int idx) { _controller.SetRgbGain(idx, code, v); }); }
        private void ApplyColorPreset(uint preset) { ForEachTarget(delegate(int idx) { _controller.SetColorPreset(idx, preset); }); }
        private void ApplySaturation(int v) { ForEachTarget(delegate(int idx) { _controller.SetSaturation(idx, v); }); }
        private void ApplyDigitalVibrance(int v) { ForEachTarget(delegate(int idx) { _controller.SetDigitalVibrance(idx, v); }); }
        private void ApplyVolume(int v) { ForEachTarget(delegate(int idx) { _controller.SetVolume(idx, v); }); }
        private void ApplySoftwareDim(int v) { ForEachTarget(delegate(int idx) { _controller.SetSoftwareDim(idx, v); }); }
        private void ApplySoftwareWarmth(int v) { ForEachTarget(delegate(int idx) { _controller.SetSoftwareWarmth(idx, v); }); }

        private static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? string.Empty;
            return s.Substring(0, max - 1) + "…";
        }
    }
}
