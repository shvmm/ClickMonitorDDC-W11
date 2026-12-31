using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using ClickMonitorDDCW11.Native;
using Microsoft.Win32;

namespace ClickMonitorDDCW11.Core
{
    public static class SettingsStore
    {
        private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "ClickMonitorDDCW11";

        public static string SettingsDirectory
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(appData, "ClickMonitorDDC-W11");
            }
        }

        public static string SettingsFilePath
        {
            get { return Path.Combine(SettingsDirectory, "settings.json"); }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(SettingsFilePath))
                {
                    byte[] bytes = File.ReadAllBytes(SettingsFilePath);
                    using (MemoryStream ms = new MemoryStream(bytes))
                    {
                        DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(AppSettings));
                        AppSettings loaded = ser.ReadObject(ms) as AppSettings;
                        if (loaded != null)
                        {
                            EnsureDefaults(loaded);
                            loaded.StartWithWindows = IsStartupEnabled();
                            return loaded;
                        }
                    }
                }
            }
            catch { }

            AppSettings fresh = CreateDefaultSettings();
            fresh.StartWithWindows = IsStartupEnabled();
            return fresh;
        }

        public static void Save(AppSettings settings)
        {
            if (settings == null) return;
            try
            {
                if (!Directory.Exists(SettingsDirectory))
                    Directory.CreateDirectory(SettingsDirectory);

                using (MemoryStream ms = new MemoryStream())
                {
                    DataContractJsonSerializer ser = new DataContractJsonSerializer(typeof(AppSettings));
                    ser.WriteObject(ms, settings);
                    File.WriteAllBytes(SettingsFilePath, ms.ToArray());
                }

                SetStartupEnabled(settings.StartWithWindows);
            }
            catch { }
        }

        public static AppSettings CreateDefaultSettings()
        {
            AppSettings s = new AppSettings();
            s.ThemeMode = "Light"; // Default Light Mode
            s.ScrollStep = 5;
            s.HotkeyStep = 10;
            s.ShowNumericTrayIcon = true;
            s.EnableTrayMouseWheel = true;
            s.AutoSwitchToUserPresetForRgb = true;

            s.Profiles = new List<MonitorProfile>
            {
                new MonitorProfile { Name = "Day", Brightness = 80, Contrast = 75, RedGain = 100, GreenGain = 100, BlueGain = 100, DigitalVibrance = 50, SoftwareDimPercent = 0, SoftwareWarmthPercent = 0 },
                new MonitorProfile { Name = "Evening", Brightness = 45, Contrast = 65, RedGain = 100, GreenGain = 92, BlueGain = 82, DigitalVibrance = 50, SoftwareDimPercent = 0, SoftwareWarmthPercent = 15 },
                new MonitorProfile { Name = "Night", Brightness = 15, Contrast = 50, RedGain = 100, GreenGain = 85, BlueGain = 68, DigitalVibrance = 45, SoftwareDimPercent = 15, SoftwareWarmthPercent = 30 },
                new MonitorProfile { Name = "Reading", Brightness = 55, Contrast = 60, RedGain = 100, GreenGain = 96, BlueGain = 88, DigitalVibrance = 40, SoftwareDimPercent = 0, SoftwareWarmthPercent = 10 },
                new MonitorProfile { Name = "Gaming", Brightness = 95, Contrast = 80, RedGain = 100, GreenGain = 100, BlueGain = 100, DigitalVibrance = 75, SoftwareDimPercent = 0, SoftwareWarmthPercent = 0 }
            };

            // VK_UP=0x26, VK_DOWN=0x28, VK_LEFT=0x25, VK_RIGHT=0x27, VK_P=0x50
            s.Hotkeys = new List<HotkeyBinding>
            {
                new HotkeyBinding
                {
                    Action = "BrightnessUp",
                    DisplayName = "Brightness +10%",
                    Modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    VirtualKey = 0x26,
                    Command = "b +10",
                    Enabled = true
                },
                new HotkeyBinding
                {
                    Action = "BrightnessDown",
                    DisplayName = "Brightness -10%",
                    Modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    VirtualKey = 0x28,
                    Command = "b -10",
                    Enabled = true
                },
                new HotkeyBinding
                {
                    Action = "ContrastUp",
                    DisplayName = "Contrast +10%",
                    Modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    VirtualKey = 0x27,
                    Command = "c +10",
                    Enabled = true
                },
                new HotkeyBinding
                {
                    Action = "ContrastDown",
                    DisplayName = "Contrast -10%",
                    Modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    VirtualKey = 0x25,
                    Command = "c -10",
                    Enabled = true
                },
                new HotkeyBinding
                {
                    Action = "CycleProfile",
                    DisplayName = "Cycle Profiles",
                    Modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT,
                    VirtualKey = 0x50,
                    Command = "cycle",
                    Enabled = true
                }
            };

            s.Schedules = new List<ScheduleRule>
            {
                new ScheduleRule { Enabled = false, Hour = 7, Minute = 30, ProfileName = "Day" },
                new ScheduleRule { Enabled = false, Hour = 19, Minute = 0, ProfileName = "Evening" },
                new ScheduleRule { Enabled = false, Hour = 22, Minute = 30, ProfileName = "Night" }
            };

            s.AppRules = new List<AppProfileRule>
            {
                new AppProfileRule { Enabled = false, ProcessName = "vlc.exe", ProfileName = "Gaming", RestoreOnExit = true }
            };

            return s;
        }

        private static void EnsureDefaults(AppSettings s)
        {
            if (string.IsNullOrWhiteSpace(s.ThemeMode)) s.ThemeMode = "Light";
            if (s.ScrollStep <= 0 || s.ScrollStep > 50) s.ScrollStep = 5;
            if (s.HotkeyStep <= 0 || s.HotkeyStep > 50) s.HotkeyStep = 10;
            if (s.Profiles == null) s.Profiles = CreateDefaultSettings().Profiles;
            if (s.Hotkeys == null) s.Hotkeys = CreateDefaultSettings().Hotkeys;
            if (s.Schedules == null) s.Schedules = new List<ScheduleRule>();
            if (s.AppRules == null) s.AppRules = new List<AppProfileRule>();
        }

        public static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetStartupEnabled(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        key.SetValue(RunValueName, "\"" + exePath + "\"");
                    }
                    else
                    {
                        if (key.GetValue(RunValueName) != null)
                            key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch { }
        }
    }
}
