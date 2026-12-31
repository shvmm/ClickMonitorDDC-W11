using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace ClickMonitorDDCW11.Core
{
    public static class VcpCodes
    {
        public const byte Brightness = 0x10;
        public const byte Contrast = 0x12;
        public const byte ColorPreset = 0x14;
        public const byte RedGain = 0x16;
        public const byte GreenGain = 0x18;
        public const byte BlueGain = 0x1A;
        public const byte InputSource = 0x60;
        public const byte AudioSpeakerVolume = 0x62;
        public const byte RedBlackLevel = 0x6C;
        public const byte GreenBlackLevel = 0x6E;
        public const byte BlueBlackLevel = 0x70;
        public const byte ColorSaturation = 0x8A;
        public const byte AudioMute = 0x8D;
        public const byte Hue = 0x90;
        public const byte PowerMode = 0xD6;

        public static readonly Dictionary<uint, string> KnownColorPresets = new Dictionary<uint, string>
        {
            { 0x01, "sRGB" },
            { 0x02, "Display Native" },
            { 0x03, "4000K" },
            { 0x04, "5000K" },
            { 0x05, "6500K" },
            { 0x06, "7500K" },
            { 0x07, "8200K" },
            { 0x08, "9300K" },
            { 0x09, "10000K" },
            { 0x0A, "11500K" },
            { 0x0B, "User 1" },
            { 0x0C, "User 2" },
            { 0x0D, "User 3" }
        };

        public static readonly Dictionary<uint, string> KnownInputSources = new Dictionary<uint, string>
        {
            { 0x01, "VGA 1" },
            { 0x02, "VGA 2" },
            { 0x03, "DVI 1" },
            { 0x04, "DVI 2" },
            { 0x05, "Composite 1" },
            { 0x06, "Composite 2" },
            { 0x07, "S-Video 1" },
            { 0x08, "S-Video 2" },
            { 0x09, "Tuner 1" },
            { 0x0A, "Tuner 2" },
            { 0x0B, "Tuner 3" },
            { 0x0C, "Component 1" },
            { 0x0D, "Component 2" },
            { 0x0E, "Component 3" },
            { 0x0F, "DisplayPort 1" },
            { 0x10, "DisplayPort 2" },
            { 0x11, "HDMI 1" },
            { 0x12, "HDMI 2" },
            { 0x13, "HDMI 3" },
            { 0x14, "HDMI 4" },
            { 0x1A, "USB-C / Alt 1" },
            { 0x1B, "USB-C / Alt 2" }
        };

        public static string GetColorPresetName(uint code)
        {
            string name;
            if (KnownColorPresets.TryGetValue(code, out name))
                return name;
            return string.Format("Preset 0x{0:X2}", code);
        }

        public static string GetInputSourceName(uint code)
        {
            string name;
            if (KnownInputSources.TryGetValue(code, out name))
                return name;
            return string.Format("Input 0x{0:X2}", code);
        }
    }

    public enum MonitorControlBackend
    {
        None = 0,
        DdcCi = 1,
        WmiInternal = 2
    }

    public enum WindowsColorMode
    {
        Sdr = 0,
        AutoColorManagement = 1,
        Hdr = 2
    }

    public class VcpRangeValue
    {
        public bool Supported { get; set; }
        public uint RawCurrent { get; set; }
        public uint RawMax { get; set; }

        public int Percent
        {
            get
            {
                if (RawMax == 0) return 0;
                int pct = (int)Math.Round((RawCurrent * 100.0) / RawMax);
                if (pct < 0) pct = 0;
                if (pct > 100) pct = 100;
                return pct;
            }
        }

        public uint PercentToRaw(int percent)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            uint max = RawMax > 0 ? RawMax : 100u;
            return (uint)Math.Round((percent * (double)max) / 100.0);
        }
    }

    public class ParsedCapabilities
    {
        public string RawString { get; set; }
        public string Model { get; set; }
        public string MccsVersion { get; set; }
        public Dictionary<byte, List<uint>> VcpFeatures { get; private set; }

        public ParsedCapabilities()
        {
            RawString = string.Empty;
            Model = string.Empty;
            MccsVersion = string.Empty;
            VcpFeatures = new Dictionary<byte, List<uint>>();
        }

        public bool HasFeature(byte code)
        {
            return VcpFeatures.ContainsKey(code);
        }

        public List<uint> GetAllowedValues(byte code)
        {
            List<uint> vals;
            if (VcpFeatures.TryGetValue(code, out vals))
                return vals;
            return new List<uint>();
        }
    }

    public class MonitorState
    {
        public int Index { get; set; }
        public string Id { get; set; }
        public string DeviceName { get; set; }
        public string FriendlyName { get; set; }
        public string ConnectionType { get; set; }
        public bool IsPrimary { get; set; }
        public bool IsInternal { get; set; }
        public MonitorControlBackend Backend { get; set; }

        // Windows 11 HDR / ACM info
        public WindowsColorMode ColorMode { get; set; }
        public bool HdrSupported { get; set; }
        public bool HdrActive { get; set; }
        public bool AcmActive { get; set; }
        public int SdrWhiteLevelNits { get; set; }
        public uint BitsPerColorChannel { get; set; }

        // Monitor bounds in virtual screen pixels
        public int BoundsLeft { get; set; }
        public int BoundsTop { get; set; }
        public int BoundsWidth { get; set; }
        public int BoundsHeight { get; set; }

        // Hardware control states
        public VcpRangeValue Brightness { get; set; }
        public VcpRangeValue Contrast { get; set; }
        public VcpRangeValue RedGain { get; set; }
        public VcpRangeValue GreenGain { get; set; }
        public VcpRangeValue BlueGain { get; set; }
        public VcpRangeValue Saturation { get; set; }
        public VcpRangeValue Volume { get; set; }

        public bool ColorPresetSupported { get; set; }
        public uint CurrentColorPreset { get; set; }
        public List<uint> AvailableColorPresets { get; set; }

        public bool InputSourceSupported { get; set; }
        public uint CurrentInputSource { get; set; }
        public List<uint> AvailableInputSources { get; set; }

        // Software overlay state (works even on HDR/ACM or non-DDC screens)
        public int SoftwareDimPercent { get; set; }
        public int SoftwareWarmthPercent { get; set; }

        // NVIDIA Digital Vibrance (GPU saturation via nvapi64.dll)
        public bool DigitalVibranceSupported { get; set; }
        public int DigitalVibranceCurrent { get; set; }
        public int DigitalVibranceMin { get; set; }
        public int DigitalVibranceMax { get; set; }
        public int DigitalVibranceDefault { get; set; }

        public int DigitalVibrancePercent
        {
            get { return RawToVibrancePercent(DigitalVibranceCurrent, DigitalVibranceMin, DigitalVibranceMax); }
        }

        public int DigitalVibranceDefaultPercent
        {
            get { return RawToVibrancePercent(DigitalVibranceDefault, DigitalVibranceMin, DigitalVibranceMax); }
        }

        public static int RawToVibrancePercent(int raw, int min, int max)
        {
            if (max <= min) return 50;
            int pct = (int)Math.Round(((raw - min) * 100.0) / (max - min));
            if (pct < 0) pct = 0;
            if (pct > 100) pct = 100;
            return pct;
        }

        public static int VibrancePercentToRaw(int percent, int min, int max)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            if (max <= min) return percent;
            return min + (int)Math.Round((percent * (double)(max - min)) / 100.0);
        }

        public ParsedCapabilities Capabilities { get; set; }
        public string LastError { get; set; }

        public MonitorState()
        {
            Id = string.Empty;
            DeviceName = string.Empty;
            FriendlyName = "Monitor";
            ConnectionType = "Display";
            Brightness = new VcpRangeValue();
            Contrast = new VcpRangeValue();
            RedGain = new VcpRangeValue();
            GreenGain = new VcpRangeValue();
            BlueGain = new VcpRangeValue();
            Saturation = new VcpRangeValue();
            Volume = new VcpRangeValue();
            AvailableColorPresets = new List<uint>();
            AvailableInputSources = new List<uint>();
            Capabilities = new ParsedCapabilities();
            LastError = string.Empty;
        }

        public string DisplayLabel
        {
            get
            {
                return string.Format("{0}. {1}", Index + 1, FriendlyName);
            }
        }
    }

    [DataContract]
    public class MonitorProfile
    {
        [DataMember] public string Name { get; set; }
        [DataMember] public int? Brightness { get; set; }
        [DataMember] public int? Contrast { get; set; }
        [DataMember] public int? RedGain { get; set; }
        [DataMember] public int? GreenGain { get; set; }
        [DataMember] public int? BlueGain { get; set; }
        [DataMember] public int? Saturation { get; set; }
        [DataMember] public int? DigitalVibrance { get; set; }
        [DataMember] public uint? ColorPreset { get; set; }
        [DataMember] public int SoftwareDimPercent { get; set; }
        [DataMember] public int SoftwareWarmthPercent { get; set; }
        [DataMember] public string TargetMonitorFilter { get; set; }

        public MonitorProfile()
        {
            Name = "Custom";
            TargetMonitorFilter = string.Empty;
        }
    }

    [DataContract]
    public class HotkeyBinding
    {
        [DataMember] public string Action { get; set; }
        [DataMember] public string DisplayName { get; set; }
        [DataMember] public uint Modifiers { get; set; }
        [DataMember] public uint VirtualKey { get; set; }
        [DataMember] public string Command { get; set; }
        [DataMember] public bool Enabled { get; set; }

        public HotkeyBinding()
        {
            Action = string.Empty;
            DisplayName = string.Empty;
            Command = string.Empty;
            Enabled = true;
        }
    }

    [DataContract]
    public class ScheduleRule
    {
        [DataMember] public bool Enabled { get; set; }
        [DataMember] public int Hour { get; set; }
        [DataMember] public int Minute { get; set; }
        [DataMember] public string ProfileName { get; set; }

        public ScheduleRule()
        {
            ProfileName = string.Empty;
            Enabled = false;
        }

        public string TimeFormatted
        {
            get { return string.Format("{0:D2}:{1:D2}", Hour, Minute); }
        }
    }

    [DataContract]
    public class AppProfileRule
    {
        [DataMember] public bool Enabled { get; set; }
        [DataMember] public string ProcessName { get; set; }
        [DataMember] public string ProfileName { get; set; }
        [DataMember] public bool RestoreOnExit { get; set; }

        public AppProfileRule()
        {
            ProcessName = string.Empty;
            ProfileName = string.Empty;
            Enabled = true;
            RestoreOnExit = true;
        }
    }

    [DataContract]
    public class AppSettings
    {
        // Default to Light Mode per user UI preference; user can switch to Dark or System
        [DataMember] public string ThemeMode { get; set; }
        [DataMember] public bool SyncMonitors { get; set; }
        [DataMember] public int ScrollStep { get; set; }
        [DataMember] public int HotkeyStep { get; set; }
        [DataMember] public bool ShowNumericTrayIcon { get; set; }
        [DataMember] public bool TrayShowContrastSplit { get; set; }
        [DataMember] public bool EnableTrayMouseWheel { get; set; }
        [DataMember] public bool AutoSwitchToUserPresetForRgb { get; set; }
        [DataMember] public bool StartWithWindows { get; set; }
        [DataMember] public bool EnableSchedules { get; set; }
        [DataMember] public bool EnableAppRules { get; set; }
        [DataMember] public List<MonitorProfile> Profiles { get; set; }
        [DataMember] public List<HotkeyBinding> Hotkeys { get; set; }
        [DataMember] public List<ScheduleRule> Schedules { get; set; }
        [DataMember] public List<AppProfileRule> AppRules { get; set; }

        public AppSettings()
        {
            ThemeMode = "Light";
            SyncMonitors = false;
            ScrollStep = 5;
            HotkeyStep = 10;
            ShowNumericTrayIcon = true;
            TrayShowContrastSplit = false;
            EnableTrayMouseWheel = true;
            AutoSwitchToUserPresetForRgb = true;
            StartWithWindows = false;
            EnableSchedules = false;
            EnableAppRules = false;
            Profiles = new List<MonitorProfile>();
            Hotkeys = new List<HotkeyBinding>();
            Schedules = new List<ScheduleRule>();
            AppRules = new List<AppProfileRule>();
        }
    }
}
