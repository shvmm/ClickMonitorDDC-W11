using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using ClickMonitorDDCW11.Native;

namespace ClickMonitorDDCW11.Core
{
    /// <summary>
    /// Event-driven Windows 11 automation engine:
    /// - Global hotkeys via RegisterHotKey (works in fullscreen games, zero CPU polling)
    /// - Per-app auto-profiles via SetWinEventHook(EVENT_SYSTEM_FOREGROUND) (zero polling!)
    /// - Time-of-day profile scheduler
    /// </summary>
    public sealed class AutomationService : IDisposable
    {
        private readonly DdcMonitorController _controller;
        private readonly CliExecutor _cli;
        private AppSettings _settings;

        private IntPtr _hotkeyHwnd = IntPtr.Zero;
        private readonly Dictionary<int, HotkeyBinding> _registeredHotkeys = new Dictionary<int, HotkeyBinding>();

        private IntPtr _winEventHook = IntPtr.Zero;
        private NativeMethods.WinEventDelegate _winEventDelegate;
        private string _activeAppRuleProcess;
        private Dictionary<int, MonitorProfile> _savedBeforeAppRule;

        private Timer _scheduleTimer;
        private string _lastTriggeredScheduleKey = string.Empty;
        private bool _disposed;

        public AutomationService(DdcMonitorController controller, CliExecutor cli, AppSettings settings)
        {
            _controller = controller;
            _cli = cli;
            _settings = settings;
        }

        public void Initialize(IntPtr messageWindowHwnd)
        {
            _hotkeyHwnd = messageWindowHwnd;
            ReloadSettings(_settings);
        }

        public void ReloadSettings(AppSettings settings)
        {
            _settings = settings;
            RegisterConfiguredHotkeys();
            UpdateForegroundAppHook();
            UpdateScheduleTimer();
        }

        // --- Global Hotkeys ---

        private void RegisterConfiguredHotkeys()
        {
            UnregisterAllHotkeys();
            if (_hotkeyHwnd == IntPtr.Zero || _settings == null || _settings.Hotkeys == null)
                return;

            int nextId = 1000;
            for (int i = 0; i < _settings.Hotkeys.Count; i++)
            {
                HotkeyBinding hk = _settings.Hotkeys[i];
                if (!hk.Enabled || hk.VirtualKey == 0) continue;

                int id = nextId++;
                if (NativeMethods.RegisterHotKey(_hotkeyHwnd, id, hk.Modifiers, hk.VirtualKey))
                {
                    _registeredHotkeys[id] = hk;
                }
            }
        }

        private void UnregisterAllHotkeys()
        {
            if (_hotkeyHwnd != IntPtr.Zero)
            {
                foreach (int id in _registeredHotkeys.Keys)
                {
                    try { NativeMethods.UnregisterHotKey(_hotkeyHwnd, id); }
                    catch { }
                }
            }
            _registeredHotkeys.Clear();
        }

        public void HandleHotkeyMessage(int hotkeyId)
        {
            HotkeyBinding hk;
            if (!_registeredHotkeys.TryGetValue(hotkeyId, out hk) || hk == null)
                return;

            if (!string.IsNullOrWhiteSpace(hk.Command))
            {
                List<string> toks = CliExecutor.Tokenize(hk.Command);
                _cli.Execute(toks.ToArray());
            }
        }

        // --- Event-Driven Per-App Auto-Profiles (Zero Polling) ---

        private void UpdateForegroundAppHook()
        {
            if (_winEventHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_winEventHook);
                _winEventHook = IntPtr.Zero;
            }

            if (_settings != null && _settings.EnableAppRules && _settings.AppRules != null && _settings.AppRules.Count > 0)
            {
                _winEventDelegate = new NativeMethods.WinEventDelegate(OnForegroundWindowChanged);
                _winEventHook = NativeMethods.SetWinEventHook(
                    NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    NativeMethods.EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _winEventDelegate,
                    0,
                    0,
                    NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
            }
        }

        private void OnForegroundWindowChanged(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_disposed || _settings == null || !_settings.EnableAppRules || hwnd == IntPtr.Zero)
                return;

            string procName = TryGetProcessFileName(hwnd);
            if (string.IsNullOrEmpty(procName)) return;

            AppProfileRule matched = null;
            for (int i = 0; i < _settings.AppRules.Count; i++)
            {
                AppProfileRule rule = _settings.AppRules[i];
                if (rule.Enabled && !string.IsNullOrWhiteSpace(rule.ProcessName) &&
                    procName.Equals(rule.ProcessName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    matched = rule;
                    break;
                }
            }

            if (matched != null)
            {
                if (string.Equals(_activeAppRuleProcess, procName, StringComparison.OrdinalIgnoreCase))
                    return;

                // Snapshot current monitor settings once before applying app profile
                if (_savedBeforeAppRule == null && matched.RestoreOnExit)
                    _savedBeforeAppRule = CaptureCurrentSnapshot();

                _activeAppRuleProcess = procName;
                MonitorProfile prof = FindProfile(matched.ProfileName);
                if (prof != null)
                    _controller.ApplyProfile(prof, null);
            }
            else if (!string.IsNullOrEmpty(_activeAppRuleProcess))
            {
                _activeAppRuleProcess = null;
                if (_savedBeforeAppRule != null)
                {
                    Dictionary<int, MonitorProfile> snap = _savedBeforeAppRule;
                    _savedBeforeAppRule = null;
                    foreach (KeyValuePair<int, MonitorProfile> kv in snap)
                        _controller.ApplyProfile(kv.Value, kv.Key);
                }
            }
        }

        private Dictionary<int, MonitorProfile> CaptureCurrentSnapshot()
        {
            Dictionary<int, MonitorProfile> snap = new Dictionary<int, MonitorProfile>();
            List<MonitorState> mons = _controller.GetMonitors();
            for (int i = 0; i < mons.Count; i++)
            {
                MonitorState m = mons[i];
                MonitorProfile p = new MonitorProfile();
                p.Name = "_Snapshot";
                if (m.Brightness.Supported) p.Brightness = m.Brightness.Percent;
                if (m.Contrast.Supported) p.Contrast = m.Contrast.Percent;
                if (m.RedGain.Supported) p.RedGain = m.RedGain.Percent;
                if (m.GreenGain.Supported) p.GreenGain = m.GreenGain.Percent;
                if (m.BlueGain.Supported) p.BlueGain = m.BlueGain.Percent;
                if (m.DigitalVibranceSupported) p.DigitalVibrance = m.DigitalVibrancePercent;
                p.SoftwareDimPercent = m.SoftwareDimPercent;
                p.SoftwareWarmthPercent = m.SoftwareWarmthPercent;
                snap[i] = p;
            }
            return snap;
        }

        private static string TryGetProcessFileName(IntPtr hwnd)
        {
            try
            {
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0) return string.Empty;
                using (Process p = Process.GetProcessById((int)pid))
                {
                    return p.ProcessName + ".exe";
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        // --- Time-Based Scheduler ---

        private void UpdateScheduleTimer()
        {
            if (_scheduleTimer != null)
            {
                _scheduleTimer.Dispose();
                _scheduleTimer = null;
            }

            if (_settings != null && _settings.EnableSchedules && _settings.Schedules != null && _settings.Schedules.Count > 0)
            {
                _scheduleTimer = new Timer(OnScheduleTick, null, 5000, 30000);
            }
        }

        private void OnScheduleTick(object state)
        {
            if (_disposed || _settings == null || !_settings.EnableSchedules || _settings.Schedules == null)
                return;

            DateTime now = DateTime.Now;
            for (int i = 0; i < _settings.Schedules.Count; i++)
            {
                ScheduleRule rule = _settings.Schedules[i];
                if (!rule.Enabled) continue;

                if (rule.Hour == now.Hour && rule.Minute == now.Minute)
                {
                    string key = string.Format("{0:yyyyMMdd}_{1:D2}{2:D2}_{3}", now, rule.Hour, rule.Minute, rule.ProfileName);
                    if (_lastTriggeredScheduleKey != key)
                    {
                        _lastTriggeredScheduleKey = key;
                        MonitorProfile prof = FindProfile(rule.ProfileName);
                        if (prof != null)
                            _controller.ApplyProfile(prof, null);
                    }
                }
            }
        }

        private MonitorProfile FindProfile(string name)
        {
            if (_settings == null || _settings.Profiles == null || string.IsNullOrWhiteSpace(name))
                return null;
            for (int i = 0; i < _settings.Profiles.Count; i++)
            {
                if (_settings.Profiles[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return _settings.Profiles[i];
            }
            return null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            UnregisterAllHotkeys();
            if (_winEventHook != IntPtr.Zero)
            {
                NativeMethods.UnhookWinEvent(_winEventHook);
                _winEventHook = IntPtr.Zero;
            }
            if (_scheduleTimer != null)
            {
                _scheduleTimer.Dispose();
                _scheduleTimer = null;
            }
        }
    }
}
