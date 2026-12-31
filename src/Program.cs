using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using ClickMonitorDDCW11.Core;
using ClickMonitorDDCW11.Native;
using ClickMonitorDDCW11.UI;
using WpfApp = System.Windows.Application;

namespace ClickMonitorDDCW11
{
    public static class Program
    {
        private const string SingleInstanceMutexName = @"Local\ClickMonitorDDC_W11_SingleInstance";

        [STAThread]
        public static int Main(string[] args)
        {
            // 1. Built-in self-test suite (--selftest)
            if (args != null && args.Length > 0 && args[0].Equals("--selftest", StringComparison.OrdinalIgnoreCase))
            {
                return RunSelfTests();
            }

            // 1b. Low-level DXVA2/HDMI diagnostic probe (--diag)
            if (args != null && args.Length > 0 && args[0].Equals("--diag", StringComparison.OrdinalIgnoreCase))
            {
                WriteCliOutput(RunDdcDiagnostics());
                return 0;
            }

            // 2. Quick help text (--help / -h)
            if (args != null && args.Length > 0 &&
                (args[0].Equals("--help", StringComparison.OrdinalIgnoreCase) ||
                 args[0].Equals("-h", StringComparison.OrdinalIgnoreCase) ||
                 args[0] == "/?"))
            {
                WriteCliOutput(CliExecutor.GetHelpText());
                return 0;
            }

            // 3. Single-instance detection + instant Named Pipe IPC forwarding
            bool createdNew;
            using (Mutex mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    string ipcResponse;
                    if (CliExecutor.TrySendToRunningInstance(args, out ipcResponse))
                    {
                        if (!string.IsNullOrWhiteSpace(ipcResponse))
                            WriteCliOutput(ipcResponse);
                        return 0;
                    }
                    // Running instance wasn't accepting IPC; fall through for one-shot CLI
                    if (args != null && args.Length > 0)
                        return RunOneShotCli(args);
                    return 0;
                }

                // If invoked purely as a CLI command while tray app isn't running, run one-shot and exit cleanly
                if (args != null && args.Length > 0 && !args[0].Equals("--tray", StringComparison.OrdinalIgnoreCase))
                {
                    return RunOneShotCli(args);
                }

                // Launch full Windows 11 tray application
                return RunTrayApplication();
            }
        }

        private static int RunOneShotCli(string[] args)
        {
            AppSettings settings = SettingsStore.Load();
            using (DdcMonitorController controller = new DdcMonitorController())
            {
                controller.AutoSwitchToUserPresetForRgb = settings.AutoSwitchToUserPresetForRgb;
                controller.RefreshMonitors();
                CliExecutor cli = new CliExecutor(controller, delegate { return settings; });
                string result = cli.Execute(args);
                controller.WaitForPendingWrites(3000);
                if (!string.IsNullOrWhiteSpace(result))
                    WriteCliOutput(result);
            }
            return 0;
        }

        private static int RunTrayApplication()
        {
            WpfApp app = new WpfApp();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            TrayAppHost host = null;
            app.Startup += delegate
            {
                host = new TrayAppHost(app);
                host.Start();
            };
            app.Exit += delegate
            {
                if (host != null) host.Dispose();
            };

            return app.Run();
        }

        private static void WriteCliOutput(string text)
        {
            bool attached = false;
            try
            {
                // Attach to parent console when invoked from cmd/PowerShell even though output is WinExe
                if (!Console.IsOutputRedirected)
                    attached = NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
            }
            catch { }

            try
            {
                Console.WriteLine(text);
            }
            catch { }

            if (attached)
            {
                try { NativeMethods.FreeConsole(); }
                catch { }
            }
        }

        // --- Built-in Verification & Self-Test Suite ---

        private static int RunSelfTests()
        {
            List<string> failures = new List<string>();

            // Test 1: MCCS Capabilities Parser
            string sampleCaps = "(prot(monitor)type(LCD)model(LG ULTRAGEAR 27GP850)cmds(01 02 03 07 0C E3 F3)vcp(02 04 10 12 14(01 05 08 0B) 16 18 1A 60(0F 11 12) 62 8A D6(01 04))mccs_ver(2.2))";
            ParsedCapabilities parsed = CapabilitiesParser.Parse(sampleCaps);
            Assert(parsed.Model == "LG ULTRAGEAR 27GP850", "Model parse mismatch: " + parsed.Model, failures);
            Assert(parsed.MccsVersion == "2.2", "MCCS version mismatch: " + parsed.MccsVersion, failures);
            Assert(parsed.HasFeature(VcpCodes.Brightness), "Missing VCP 0x10", failures);
            Assert(parsed.HasFeature(VcpCodes.Contrast), "Missing VCP 0x12", failures);
            Assert(parsed.HasFeature(VcpCodes.ColorSaturation), "Missing VCP 0x8A", failures);
            List<uint> presets = parsed.GetAllowedValues(VcpCodes.ColorPreset);
            Assert(presets.Count == 4 && presets.Contains(0x0B), "ColorPreset 0x14 values mismatch", failures);
            List<uint> inputs = parsed.GetAllowedValues(VcpCodes.InputSource);
            Assert(inputs.Count == 3 && inputs.Contains(0x11) && inputs.Contains(0x12), "InputSource 0x60 values mismatch", failures);

            // Test 2: Truncated/Malformed Capabilities resilience
            ParsedCapabilities broken = CapabilitiesParser.Parse("model(GenericHDMI)vcp(10 12 60(11 12");
            Assert(broken.Model == "GenericHDMI", "Truncated model failed", failures);
            Assert(broken.HasFeature(0x10) && broken.HasFeature(0x60), "Truncated VCP parse failed", failures);

            // Test 3: VcpRangeValue non-100 max scaling (e.g. 0-255 and 0-65535 RGB gains)
            VcpRangeValue rgb255 = new VcpRangeValue { Supported = true, RawMax = 255, RawCurrent = 128 };
            Assert(rgb255.Percent == 50, "255-scale percent expected 50, got " + rgb255.Percent, failures);
            Assert(rgb255.PercentToRaw(100) == 255, "255-scale 100% expected 255", failures);
            VcpRangeValue rgb65k = new VcpRangeValue { Supported = true, RawMax = 65535, RawCurrent = 32768 };
            Assert(rgb65k.Percent == 50, "65535-scale percent expected 50, got " + rgb65k.Percent, failures);

            // Test 3b: NVIDIA Digital Vibrance range normalization (modern 0-100 and legacy 0-63)
            Assert(MonitorState.RawToVibrancePercent(50, 0, 100) == 50, "NV DVC 0-100 percent mismatch", failures);
            Assert(MonitorState.VibrancePercentToRaw(75, 0, 100) == 75, "NV DVC 0-100 raw mismatch", failures);
            Assert(MonitorState.RawToVibrancePercent(63, 0, 63) == 100, "NV DVC 0-63 max mismatch", failures);
            Assert(MonitorState.VibrancePercentToRaw(50, 0, 63) == 32, "NV DVC 0-63 mid raw mismatch", failures);

            // Test 4: CLI Tokenizer, Toggle Splitting & Value/Delta Parser
            List<string> toks = CliExecutor.Tokenize("\"LG ULTRAGEAR\" b + 10 c 75 s HDMI1");
            Assert(toks.Count == 8 && toks[0] == "LG ULTRAGEAR", "CLI Tokenizer failed", failures);
            int idx = 1;
            int val; bool isDelta;
            Assert(CliExecutor.TryReadValueOrDelta(toks, ref idx, out val, out isDelta) && isDelta && val == 10 && idx == 4, "Spaced delta 'b + 10' parse failed", failures);

            List<List<string>> toggleGroups = CliExecutor.SplitToggleGroups(CliExecutor.Tokenize("t b 0 c 0 t b 100 c 75"));
            Assert(toggleGroups.Count == 2 && toggleGroups[0].Count == 4 && toggleGroups[1][1] == "100", "Toggle group split failed", failures);

            uint srcCode;
            Assert(CliExecutor.TryParseInputSource("HDMI2", out srcCode) && srcCode == 0x12, "Input source HDMI2 parse failed", failures);
            uint presetCode;
            Assert(CliExecutor.TryParseColorPreset("sRGB", out presetCode) && presetCode == 0x01, "Color preset sRGB parse failed", failures);

            // Test 5: Default Settings ThemeMode == Light (Global UI Rule)
            AppSettings defSettings = SettingsStore.CreateDefaultSettings();
            Assert(defSettings.ThemeMode == "Light", "Default theme must be Light", failures);
            Assert(defSettings.Profiles.Count >= 5, "Default profiles missing", failures);
            Assert(defSettings.Hotkeys.Count >= 5, "Default hotkeys missing", failures);

            // Test 6: Live Win32 Display Enumeration + QueryDisplayConfig smoke test
            try
            {
                using (DdcMonitorController ctrl = new DdcMonitorController())
                {
                    ctrl.RefreshMonitors();
                    List<MonitorState> mons = ctrl.GetMonitors();
                    CliExecutor cli = new CliExecutor(ctrl, delegate { return defSettings; });
                    string summary = cli.FormatMonitorList();
                    WriteCliOutput("Live Display Probe:\r\n" + summary);
                }
            }
            catch (Exception ex)
            {
                failures.Add("Live Display Probe threw: " + ex.Message);
            }

            // Test 7: Tray Icon Renderer + WPF Fluent Slider XAML Template smoke test
            try
            {
                using (Icon ic1 = TrayIconRenderer.CreateNumericIcon(75, null, true, true))
                using (Icon ic2 = TrayIconRenderer.CreateNumericIcon(80, 65, false, true))
                using (Icon ic3 = TrayIconRenderer.CreateNumericIcon(50, null, true, false))
                {
                    Assert(ic1.Width >= 16 && ic2.Width >= 16 && ic3.Width >= 16, "TrayIconRenderer generated invalid icon", failures);
                }

                ThemePalette light = UiTheme.Resolve("Light");
                ThemePalette dark = UiTheme.Resolve("Dark");
                Assert(!light.IsDark && dark.IsDark, "Theme resolution failed", failures);
                System.Windows.Controls.Slider s1 = UiTheme.CreateFluentSlider(0, 100, 50, light.Accent, light);
                System.Windows.Controls.Slider s2 = UiTheme.CreateFluentSlider(0, 100, 50, dark.Accent, dark);
                Assert(s1.Template != null && s2.Template != null, "Fluent slider XAML template parse failed", failures);
            }
            catch (Exception ex)
            {
                failures.Add("UI smoke test threw: " + ex.Message);
            }

            if (failures.Count == 0)
            {
                WriteCliOutput("ALL SELF-TESTS PASSED (7/7 suites).");
                return 0;
            }
            else
            {
                WriteCliOutput("SELF-TESTS FAILED (" + failures.Count + " failure(s)):");
                for (int i = 0; i < failures.Count; i++)
                    WriteCliOutput("  - " + failures[i]);
                return 1;
            }
        }

        private static void Assert(bool condition, string message, List<string> failures)
        {
            if (!condition) failures.Add(message);
        }

        private static string RunDdcDiagnostics()
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            sb.AppendLine("=== Low-Level Win32 DXVA2 / DDC-CI Diagnostics ===");
            NativeMethods.MonitorEnumProc cb = delegate(IntPtr hMon, IntPtr hdc, ref NativeMethods.RECT rc, IntPtr data)
            {
                NativeMethods.MONITORINFOEX mi = new NativeMethods.MONITORINFOEX();
                mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                NativeMethods.GetMonitorInfo(hMon, ref mi);
                sb.AppendLine(string.Format("HMONITOR 0x{0:X} | Device={1} | Rect={2},{3},{4},{5}",
                    hMon.ToInt64(), mi.szDevice, rc.Left, rc.Top, rc.Right, rc.Bottom));

                uint count;
                bool okCount = NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out count);
                int errCount = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                sb.AppendLine(string.Format("  GetNumberOfPhysicalMonitorsFromHMONITOR: ok={0}, count={1}, err=0x{2:X8}", okCount, count, errCount));

                if (okCount && count > 0)
                {
                    NativeMethods.PHYSICAL_MONITOR[] arr = new NativeMethods.PHYSICAL_MONITOR[count];
                    bool okPhys = NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMon, count, arr);
                    int errPhys = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    sb.AppendLine(string.Format("  GetPhysicalMonitorsFromHMONITOR: ok={0}, err=0x{1:X8}", okPhys, errPhys));

                    if (okPhys)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            IntPtr ph = arr[i].hPhysicalMonitor;
                            sb.AppendLine(string.Format("  Physical[{0}]: Handle=0x{1:X}, Desc='{2}'", i, ph.ToInt64(), arr[i].szPhysicalMonitorDescription));

                            uint vct, cur, max;
                            bool ok10 = NativeMethods.GetVCPFeatureAndVCPFeatureReply(ph, VcpCodes.Brightness, out vct, out cur, out max);
                            int err10 = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                            sb.AppendLine(string.Format("    VCP 0x10 (Brightness): ok={0}, cur={1}, max={2}, err=0x{3:X8}", ok10, cur, max, err10));

                            Thread.Sleep(50);
                            uint capLen;
                            bool okCapLen = NativeMethods.GetCapabilitiesStringLength(ph, out capLen);
                            int errCap = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                            sb.AppendLine(string.Format("    GetCapabilitiesStringLength: ok={0}, len={1}, err=0x{2:X8}", okCapLen, capLen, errCap));

                            NativeMethods.DestroyPhysicalMonitor(ph);
                        }
                    }
                }
                return true;
            };
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);

            sb.AppendLine();
            sb.AppendLine("=== NVIDIA NVAPI Digital Vibrance Diagnostics ===");
            using (NvApiController nv = new NvApiController())
            {
                sb.AppendLine("  Status: " + nv.InitMessage);
                NativeMethods.MonitorEnumProc nvCb = delegate(IntPtr hMon, IntPtr hdc, ref NativeMethods.RECT rc, IntPtr data)
                {
                    NativeMethods.MONITORINFOEX mi = new NativeMethods.MONITORINFOEX();
                    mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                    if (NativeMethods.GetMonitorInfo(hMon, ref mi))
                    {
                        sb.AppendLine("  " + mi.szDevice + ": " + nv.GetDiagnosticReport(mi.szDevice));
                    }
                    return true;
                };
                NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, nvCb, IntPtr.Zero);
            }
            return sb.ToString();
        }
    }

    internal sealed class TrayAppHost : IDisposable
    {
        private readonly WpfApp _app;
        private readonly AppSettings _settings;
        private readonly DdcMonitorController _controller;
        private readonly CliExecutor _cli;
        private readonly AutomationService _automation;
        private readonly DimOverlayManager _dimManager;

        private NotifyIcon _notifyIcon;
        private TrayWheelWatcher _wheelWatcher;
        private FlyoutWindow _flyout;
        private SettingsWindow _settingsWindow;
        private HwndSource _messageWindow;
        private IntPtr _powerNotifyHandle = IntPtr.Zero;
        private CancellationTokenSource _ipcCts;
        private System.Threading.Timer _displayRefreshDebounce;
        private Icon _currentTrayIcon;
        private bool _disposed;

        public TrayAppHost(WpfApp app)
        {
            _app = app;
            _settings = SettingsStore.Load();
            _controller = new DdcMonitorController();
            _controller.AutoSwitchToUserPresetForRgb = _settings.AutoSwitchToUserPresetForRgb;
            _cli = new CliExecutor(_controller, delegate { return _settings; });
            _automation = new AutomationService(_controller, _cli, _settings);
            _dimManager = new DimOverlayManager();
        }

        public void Start()
        {
            CreateMessageWindow();
            CreateTrayIcon();

            _controller.MonitorsChanged += OnMonitorsChanged;
            _controller.MonitorStateUpdated += OnMonitorStateUpdated;

            _flyout = new FlyoutWindow(
                _controller,
                _settings,
                OpenSettingsWindow,
                OnSettingsUpdated,
                delegate { ThreadPool.QueueUserWorkItem(delegate { _controller.RefreshMonitors(); }); });

            _automation.Initialize(_messageWindow.Handle);

            _ipcCts = new CancellationTokenSource();
            CliExecutor.StartIpcServer(HandleIpcArgs, _ipcCts.Token);

            UpdateTrayIconVisual();

            // Perform initial HDMI/DDC/WMI hardware scan off the UI thread so tray icon appears instantaneously
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { _controller.RefreshMonitors(); }
                catch { }
            });
        }

        private void CreateMessageWindow()
        {
            HwndSourceParameters p = new HwndSourceParameters("ClickMonitorDDCW11_MsgSink");
            p.Width = 0;
            p.Height = 0;
            p.WindowStyle = 0;
            _messageWindow = new HwndSource(p);
            _messageWindow.AddHook(WndProc);

            Guid displayStateGuid = NativeMethods.GUID_CONSOLE_DISPLAY_STATE;
            _powerNotifyHandle = NativeMethods.RegisterPowerSettingNotification(_messageWindow.Handle, ref displayStateGuid, 0);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY)
            {
                _automation.HandleHotkeyMessage(wParam.ToInt32());
                handled = true;
            }
            else if (msg == NativeMethods.WM_DISPLAYCHANGE)
            {
                ScheduleDebouncedMonitorRefresh(900);
            }
            else if (msg == NativeMethods.WM_POWERBROADCAST)
            {
                int wp = wParam.ToInt32();
                if (wp == NativeMethods.PBT_APMRESUMEAUTOMATIC || wp == NativeMethods.PBT_APMRESUMESUSPEND)
                {
                    ScheduleDebouncedMonitorRefresh(1800);
                }
                else if (wp == NativeMethods.PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero)
                {
                    NativeMethods.POWERBROADCAST_SETTING ps = (NativeMethods.POWERBROADCAST_SETTING)
                        System.Runtime.InteropServices.Marshal.PtrToStructure(lParam, typeof(NativeMethods.POWERBROADCAST_SETTING));
                    // Data == 1 means monitor powered back ON
                    if (ps.PowerSetting == NativeMethods.GUID_CONSOLE_DISPLAY_STATE && ps.Data == 1)
                    {
                        ScheduleDebouncedMonitorRefresh(1500);
                    }
                }
            }
            else if (msg == NativeMethods.WM_SETTINGCHANGE)
            {
                // Taskbar / Windows theme or DPI changed — refresh tray icon ink & flyout chrome
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    UpdateTrayIconVisual();
                    if (_flyout != null && _settings.ThemeMode.Equals("System", StringComparison.OrdinalIgnoreCase))
                        _flyout.ApplyThemeAndChrome();
                }));
            }
            return IntPtr.Zero;
        }

        private void ScheduleDebouncedMonitorRefresh(int delayMs)
        {
            if (_disposed) return;
            if (_displayRefreshDebounce != null)
                _displayRefreshDebounce.Dispose();
            _displayRefreshDebounce = new System.Threading.Timer(delegate
            {
                if (_disposed) return;
                _controller.RefreshMonitors();
            }, null, delayMs, Timeout.Infinite);
        }

        private void CreateTrayIcon()
        {
            _notifyIcon = new NotifyIcon();
            _notifyIcon.Visible = true;
            _notifyIcon.Text = "ClickMonitorDDC W11";
            _notifyIcon.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    _app.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (_flyout != null) _flyout.ToggleNearTray();
                    }));
                }
            };

            RebuildContextMenu();

            _wheelWatcher = new TrayWheelWatcher(_notifyIcon, OnTrayMouseWheel);
            _wheelWatcher.Enabled = _settings.EnableTrayMouseWheel;
        }

        private void RebuildContextMenu()
        {
            if (_notifyIcon == null) return;
            ContextMenuStrip menu = new ContextMenuStrip();

            ToolStripMenuItem openItem = new ToolStripMenuItem("Open Control Flyout");
            openItem.Font = new Font(openItem.Font, System.Drawing.FontStyle.Bold);
            openItem.Click += delegate { _app.Dispatcher.BeginInvoke(new Action(delegate { if (_flyout != null) _flyout.ShowNearTray(); })); };
            menu.Items.Add(openItem);

            // Profiles submenu
            if (_settings.Profiles != null && _settings.Profiles.Count > 0)
            {
                ToolStripMenuItem profMenu = new ToolStripMenuItem("Profiles");
                for (int i = 0; i < _settings.Profiles.Count; i++)
                {
                    MonitorProfile prof = _settings.Profiles[i];
                    ToolStripMenuItem item = new ToolStripMenuItem(prof.Name);
                    item.Click += delegate { _controller.ApplyProfile(prof, null); };
                    profMenu.DropDownItems.Add(item);
                }
                menu.Items.Add(profMenu);
            }

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem refreshItem = new ToolStripMenuItem("Refresh HDMI / DDC Monitors");
            refreshItem.Click += delegate { ThreadPool.QueueUserWorkItem(delegate { _controller.RefreshMonitors(); }); };
            menu.Items.Add(refreshItem);

            ToolStripMenuItem settingsItem = new ToolStripMenuItem("Settings, Hotkeys & CLI...");
            settingsItem.Click += delegate { _app.Dispatcher.BeginInvoke(new Action(OpenSettingsWindow)); };
            menu.Items.Add(settingsItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += delegate { _app.Dispatcher.BeginInvoke(new Action(delegate { _app.Shutdown(); })); };
            menu.Items.Add(exitItem);

            ContextMenuStrip oldMenu = _notifyIcon.ContextMenuStrip;
            _notifyIcon.ContextMenuStrip = menu;
            if (oldMenu != null) oldMenu.Dispose();
        }

        private void OnTrayMouseWheel(int direction, bool ctrlHeld, bool shiftHeld)
        {
            int delta = direction * _settings.ScrollStep;
            List<MonitorState> mons = _controller.GetMonitors();
            if (mons.Count == 0) return;

            bool all = _settings.SyncMonitors || shiftHeld;
            int count = all ? mons.Count : 1;
            for (int i = 0; i < count; i++)
            {
                if (ctrlHeld)
                    _controller.AdjustContrast(i, delta);
                else
                    _controller.AdjustBrightness(i, delta);
            }
        }

        private void OnMonitorsChanged()
        {
            _app.Dispatcher.BeginInvoke(new Action(delegate
            {
                UpdateTrayIconVisual();
                _dimManager.SyncAll(_controller.GetMonitors());
                if (_flyout != null && _flyout.IsVisible)
                    _flyout.RebuildUi();
            }));
        }

        private void OnMonitorStateUpdated(MonitorState state)
        {
            _app.Dispatcher.BeginInvoke(new Action(delegate
            {
                UpdateTrayIconVisual();
                _dimManager.UpdateMonitor(state);
            }));
        }

        private void UpdateTrayIconVisual()
        {
            if (_notifyIcon == null || _disposed) return;

            List<MonitorState> mons = _controller.GetMonitors();
            int b = 0;
            int? c = null;
            string tooltip = "ClickMonitorDDC W11";

            if (mons.Count > 0)
            {
                MonitorState primary = mons[0];
                b = primary.Brightness.Supported ? primary.Brightness.Percent : 0;
                if (_settings.TrayShowContrastSplit && primary.Contrast.Supported)
                    c = primary.Contrast.Percent;

                string status = string.Format("{0}\nB: {1}%",
                    primary.FriendlyName.Length > 28 ? primary.FriendlyName.Substring(0, 28) : primary.FriendlyName, b);
                if (primary.Contrast.Supported)
                    status += string.Format("  C: {0}%", primary.Contrast.Percent);
                if (primary.HdrActive)
                    status += " [HDR]";
                else if (primary.AcmActive)
                    status += " [ACM]";

                // NotifyIcon.Text limit is 63 chars on WinForms
                tooltip = status.Length > 63 ? status.Substring(0, 63) : status;
            }

            bool taskbarLight = UiTheme.IsWindowsTaskbarLightTheme();
            Icon nextIcon = TrayIconRenderer.CreateNumericIcon(b, c, taskbarLight, _settings.ShowNumericTrayIcon);
            Icon prev = _currentTrayIcon;
            _currentTrayIcon = nextIcon;
            _notifyIcon.Icon = nextIcon;
            _notifyIcon.Text = tooltip;
            if (prev != null) prev.Dispose();
        }

        private string HandleIpcArgs(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                _app.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (_flyout != null) _flyout.ShowNearTray();
                }));
                return string.Empty;
            }

            string result = _cli.Execute(args);
            _app.Dispatcher.BeginInvoke(new Action(delegate
            {
                UpdateTrayIconVisual();
                _dimManager.SyncAll(_controller.GetMonitors());
                if (_flyout != null && _flyout.IsVisible)
                    _flyout.RebuildUi();
            }));
            return result;
        }

        private void OpenSettingsWindow()
        {
            if (_settingsWindow != null && _settingsWindow.IsLoaded)
            {
                _settingsWindow.Activate();
                return;
            }

            _settingsWindow = new SettingsWindow(_controller, _cli, _settings, OnSettingsUpdated);
            _settingsWindow.Closed += delegate { _settingsWindow = null; };
            _settingsWindow.Show();
            _settingsWindow.Activate();
        }

        private void OnSettingsUpdated()
        {
            _controller.AutoSwitchToUserPresetForRgb = _settings.AutoSwitchToUserPresetForRgb;
            if (_wheelWatcher != null)
                _wheelWatcher.Enabled = _settings.EnableTrayMouseWheel;
            _automation.ReloadSettings(_settings);
            RebuildContextMenu();
            UpdateTrayIconVisual();
            if (_flyout != null)
                _flyout.ApplyThemeAndChrome();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_ipcCts != null)
            {
                _ipcCts.Cancel();
                _ipcCts.Dispose();
            }
            if (_displayRefreshDebounce != null)
                _displayRefreshDebounce.Dispose();
            if (_powerNotifyHandle != IntPtr.Zero)
            {
                NativeMethods.UnregisterPowerSettingNotification(_powerNotifyHandle);
                _powerNotifyHandle = IntPtr.Zero;
            }
            if (_wheelWatcher != null) _wheelWatcher.Dispose();
            if (_automation != null) _automation.Dispose();
            if (_dimManager != null) _dimManager.Dispose();
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
            }
            if (_currentTrayIcon != null) _currentTrayIcon.Dispose();
            if (_messageWindow != null) _messageWindow.Dispose();
            if (_controller != null) _controller.Dispose();
        }
    }
}
