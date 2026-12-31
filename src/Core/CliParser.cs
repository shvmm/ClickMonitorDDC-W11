using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace ClickMonitorDDCW11.Core
{
    /// <summary>
    /// ClickMonitorDDC-compatible CLI parser & executor with single-instance Named Pipe IPC.
    /// Supported syntax:
    ///   b 50 | b +10 | b - 10          Brightness (absolute or relative)
    ///   c 75 | c +5                    Contrast
    ///   r 100 | g 95 | bl 90           Red / Green / Blue hardware gain
    ///   sat 50                         Saturation (VCP 0x8A)
    ///   v 40                           Monitor speaker volume (VCP 0x62)
    ///   cp sRGB | cp 6500K | cp 11     Color Preset (VCP 0x14)
    ///   s HDMI1 | s DP1 | s 17         Input Source (VCP 0x60)
    ///   dim 20 | warm 30               Software Dim / Warmth overlay (works in HDR/ACM)
    ///   p Night                        Apply saved profile
    ///   m 1 | "LG ULTRAGEAR"           Target specific monitor (1-based index or name substring)
    ///   t b 20 c 50 t b 80 c 75        ClickMonitorDDC toggle between command groups
    ///   vcp 0x10 50 | vcp 0x10         Raw VCP set or get
    ///   off | standby                  Turn monitor off/standby (VCP 0xD6 = 4)
    ///   --list | -l                    Print monitor table + HDR/ACM + VCP details
    ///   --help | -h                    Show usage help
    /// </summary>
    public sealed class CliExecutor
    {
        public const string PipeName = "ClickMonitorDDC_W11_IPC_v1";

        private readonly DdcMonitorController _controller;
        private readonly Func<AppSettings> _settingsGetter;
        private readonly Dictionary<string, int> _toggleStates = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private int _profileCycleIndex;

        public CliExecutor(DdcMonitorController controller, Func<AppSettings> settingsGetter)
        {
            _controller = controller;
            _settingsGetter = settingsGetter;
        }

        public static List<string> Tokenize(string commandLine)
        {
            List<string> tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(commandLine)) return tokens;

            StringBuilder current = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < commandLine.Length; i++)
            {
                char ch = commandLine[i];
                if (ch == '"')
                {
                    inQuotes = !inQuotes;
                }
                else if (char.IsWhiteSpace(ch) && !inQuotes)
                {
                    if (current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                    }
                }
                else
                {
                    current.Append(ch);
                }
            }
            if (current.Length > 0)
                tokens.Add(current.ToString());

            return tokens;
        }

        public string Execute(string[] args)
        {
            if (args == null || args.Length == 0)
                return string.Empty;

            List<string> tokens = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (!string.IsNullOrWhiteSpace(args[i]))
                    tokens.Add(args[i].Trim());
            }
            if (tokens.Count == 0) return string.Empty;

            string first = tokens[0].ToLowerInvariant();
            if (first == "--help" || first == "-h" || first == "/?")
                return GetHelpText();

            if (first == "--list" || first == "-l")
                return FormatMonitorList();

            if (first == "cycle")
                return CycleProfile();

            // ClickMonitorDDC Toggle syntax: t <group1> t <group2> [t <group3> ...]
            if (first == "t")
            {
                List<List<string>> groups = SplitToggleGroups(tokens);
                if (groups.Count > 0)
                {
                    string key = string.Join(" ", tokens.ToArray());
                    int idx;
                    if (!_toggleStates.TryGetValue(key, out idx))
                        idx = 0;
                    List<string> chosen = groups[idx % groups.Count];
                    _toggleStates[key] = (idx + 1) % groups.Count;
                    return ExecuteTokens(chosen);
                }
            }

            return ExecuteTokens(tokens);
        }

        public static List<List<string>> SplitToggleGroups(List<string> tokens)
        {
            List<List<string>> groups = new List<List<string>>();
            List<string> current = null;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Equals("t", StringComparison.OrdinalIgnoreCase))
                {
                    if (current != null && current.Count > 0)
                        groups.Add(current);
                    current = new List<string>();
                }
                else
                {
                    if (current == null) current = new List<string>();
                    current.Add(tokens[i]);
                }
            }
            if (current != null && current.Count > 0)
                groups.Add(current);
            return groups;
        }

        private string ExecuteTokens(List<string> tokens)
        {
            List<MonitorState> monitors = _controller.GetMonitors();
            if (monitors.Count == 0)
                return "No active monitors detected.";

            StringBuilder output = new StringBuilder();
            List<int> targets = AllMonitorIndices(monitors.Count);

            int i = 0;
            while (i < tokens.Count)
            {
                string tok = tokens[i];
                string low = tok.ToLowerInvariant();

                // Monitor selector by index: m 1 (or m all)
                if (low == "m" || low == "-m" || low == "--monitor")
                {
                    if (i + 1 < tokens.Count)
                    {
                        i++;
                        targets = ResolveTargets(monitors, tokens[i]);
                    }
                    i++;
                    continue;
                }

                // Brightness: b 50 | b +10 | b + 10
                if (low == "b" || low == "brightness")
                {
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            if (isDelta) _controller.AdjustBrightness(targets[t], val);
                            else _controller.SetBrightness(targets[t], val);
                        }
                        output.AppendLine(string.Format("Brightness {0}{1} applied to {2} monitor(s).", isDelta && val >= 0 ? "+" : "", val, targets.Count));
                    }
                    continue;
                }

                // Contrast: c 70 | c -5
                if (low == "c" || low == "contrast")
                {
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            if (isDelta) _controller.AdjustContrast(targets[t], val);
                            else _controller.SetContrast(targets[t], val);
                        }
                        output.AppendLine(string.Format("Contrast {0}{1} applied to {2} monitor(s).", isDelta && val >= 0 ? "+" : "", val, targets.Count));
                    }
                    continue;
                }

                // RGB Gains: r / g / bl (or blue)
                if (low == "r" || low == "red" || low == "g" || low == "green" || low == "bl" || low == "blue")
                {
                    byte vcp = (low == "r" || low == "red") ? VcpCodes.RedGain :
                               (low == "g" || low == "green") ? VcpCodes.GreenGain : VcpCodes.BlueGain;
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            MonitorState st = monitors[targets[t]];
                            int cur = vcp == VcpCodes.RedGain ? st.RedGain.Percent :
                                      vcp == VcpCodes.GreenGain ? st.GreenGain.Percent : st.BlueGain.Percent;
                            int next = isDelta ? cur + val : val;
                            _controller.SetRgbGain(targets[t], vcp, next);
                        }
                        output.AppendLine(string.Format("RGB channel 0x{0:X2} updated on {1} monitor(s).", vcp, targets.Count));
                    }
                    continue;
                }

                // Saturation: sat 50 (uses DDC 0x8A if supported, otherwise falls back to NVIDIA Digital Vibrance)
                if (low == "sat" || low == "saturation")
                {
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            MonitorState st = monitors[targets[t]];
                            if (st.Saturation.Supported)
                            {
                                int next = isDelta ? st.Saturation.Percent + val : val;
                                _controller.SetSaturation(targets[t], next);
                            }
                            else if (st.DigitalVibranceSupported)
                            {
                                if (isDelta) _controller.AdjustDigitalVibrance(targets[t], val);
                                else _controller.SetDigitalVibrance(targets[t], val);
                            }
                        }
                        output.AppendLine("Saturation updated.");
                    }
                    continue;
                }

                // NVIDIA Digital Vibrance: dv 75 | dv +10 | dv reset
                if (low == "dv" || low == "vibrance" || low == "dvc")
                {
                    if (i + 1 < tokens.Count && tokens[i + 1].Equals("reset", StringComparison.OrdinalIgnoreCase))
                    {
                        for (int t = 0; t < targets.Count; t++)
                            _controller.ResetDigitalVibrance(targets[t]);
                        output.AppendLine(string.Format("NVIDIA Digital Vibrance reset to default on {0} monitor(s).", targets.Count));
                        i += 2;
                        continue;
                    }

                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            if (isDelta) _controller.AdjustDigitalVibrance(targets[t], val);
                            else _controller.SetDigitalVibrance(targets[t], val);
                        }
                        output.AppendLine(string.Format("NVIDIA Digital Vibrance {0}{1}% applied to {2} monitor(s).", isDelta && val >= 0 ? "+" : "", val, targets.Count));
                    }
                    continue;
                }

                // Volume: v 40
                if (low == "v" || low == "vol" || low == "volume")
                {
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            int next = isDelta ? monitors[targets[t]].Volume.Percent + val : val;
                            _controller.SetVolume(targets[t], next);
                        }
                        output.AppendLine("Monitor speaker volume updated.");
                    }
                    continue;
                }

                // Software Dim: dim 25
                if (low == "dim")
                {
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            int next = isDelta ? monitors[targets[t]].SoftwareDimPercent + val : val;
                            _controller.SetSoftwareDim(targets[t], next);
                        }
                        output.AppendLine("Software dimming updated.");
                    }
                    continue;
                }

                // Software Warmth: warm 30
                if (low == "warm" || low == "warmth")
                {
                    int val; bool isDelta;
                    if (TryReadValueOrDelta(tokens, ref i, out val, out isDelta))
                    {
                        for (int t = 0; t < targets.Count; t++)
                        {
                            int next = isDelta ? monitors[targets[t]].SoftwareWarmthPercent + val : val;
                            _controller.SetSoftwareWarmth(targets[t], next);
                        }
                        output.AppendLine("Software warmth updated.");
                    }
                    continue;
                }

                // Color Preset: cp sRGB | cp 6500K | cp 0x05 | cp 5
                if (low == "cp" || low == "preset")
                {
                    if (i + 1 < tokens.Count)
                    {
                        i++;
                        uint presetCode;
                        if (TryParseColorPreset(tokens[i], out presetCode))
                        {
                            for (int t = 0; t < targets.Count; t++)
                                _controller.SetColorPreset(targets[t], presetCode);
                            output.AppendLine(string.Format("Color preset set to {0} (0x{1:X2}).", VcpCodes.GetColorPresetName(presetCode), presetCode));
                        }
                    }
                    i++;
                    continue;
                }

                // Input Source: s HDMI1 | s DP1 | s 17 | s 0x11
                if (low == "s" || low == "input" || low == "source")
                {
                    if (i + 1 < tokens.Count)
                    {
                        i++;
                        uint srcCode;
                        if (TryParseInputSource(tokens[i], out srcCode))
                        {
                            for (int t = 0; t < targets.Count; t++)
                                _controller.SetInputSource(targets[t], srcCode);
                            output.AppendLine(string.Format("Input source switched to {0} (0x{1:X2}).", VcpCodes.GetInputSourceName(srcCode), srcCode));
                        }
                    }
                    i++;
                    continue;
                }

                // Profile: p Night
                if (low == "p" || low == "profile")
                {
                    if (i + 1 < tokens.Count)
                    {
                        i++;
                        string pName = tokens[i];
                        MonitorProfile prof = FindProfile(pName);
                        if (prof != null)
                        {
                            if (targets.Count == monitors.Count)
                                _controller.ApplyProfile(prof, null);
                            else
                            {
                                for (int t = 0; t < targets.Count; t++)
                                    _controller.ApplyProfile(prof, targets[t]);
                            }
                            output.AppendLine(string.Format("Applied profile '{0}'.", prof.Name));
                        }
                        else
                        {
                            output.AppendLine(string.Format("Profile '{0}' not found.", pName));
                        }
                    }
                    i++;
                    continue;
                }

                // Power off / standby
                if (low == "off" || low == "standby")
                {
                    for (int t = 0; t < targets.Count; t++)
                        _controller.SetPowerMode(targets[t], 4);
                    output.AppendLine("Sent power standby command.");
                    i++;
                    continue;
                }

                // Raw VCP: vcp 0x10 [value]
                if (low == "vcp")
                {
                    if (i + 1 < tokens.Count)
                    {
                        i++;
                        uint codeUint;
                        if (TryParseNumber(tokens[i], out codeUint) && codeUint <= 0xFF)
                        {
                            byte code = (byte)codeUint;
                            uint newVal;
                            if (i + 1 < tokens.Count && TryParseNumber(tokens[i + 1], out newVal))
                            {
                                i++;
                                for (int t = 0; t < targets.Count; t++)
                                    _controller.SetRawVcp(targets[t], code, newVal);
                                output.AppendLine(string.Format("Set raw VCP 0x{0:X2} = {1}.", code, newVal));
                            }
                            else
                            {
                                for (int t = 0; t < targets.Count; t++)
                                {
                                    uint cur, max;
                                    if (_controller.TryGetRawVcp(targets[t], code, out cur, out max))
                                        output.AppendLine(string.Format("[{0}] VCP 0x{1:X2}: current={2}, max={3}", monitors[targets[t]].FriendlyName, code, cur, max));
                                    else
                                        output.AppendLine(string.Format("[{0}] VCP 0x{1:X2}: unsupported/read failed", monitors[targets[t]].FriendlyName, code));
                                }
                            }
                        }
                    }
                    i++;
                    continue;
                }

                // ClickMonitorDDC style: bare monitor name substring (e.g. "LG" b 50)
                List<int> nameMatch = ResolveTargets(monitors, tok);
                if (nameMatch.Count > 0)
                {
                    targets = nameMatch;
                }
                i++;
            }

            return output.ToString().Trim();
        }

        private string CycleProfile()
        {
            AppSettings settings = _settingsGetter != null ? _settingsGetter() : null;
            if (settings == null || settings.Profiles == null || settings.Profiles.Count == 0)
                return "No profiles configured.";
            MonitorProfile prof = settings.Profiles[_profileCycleIndex % settings.Profiles.Count];
            _profileCycleIndex = (_profileCycleIndex + 1) % settings.Profiles.Count;
            _controller.ApplyProfile(prof, null);
            return string.Format("Switched to profile '{0}'.", prof.Name);
        }

        private MonitorProfile FindProfile(string name)
        {
            AppSettings settings = _settingsGetter != null ? _settingsGetter() : null;
            if (settings == null || settings.Profiles == null) return null;
            for (int i = 0; i < settings.Profiles.Count; i++)
            {
                if (settings.Profiles[i].Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return settings.Profiles[i];
            }
            return null;
        }

        private static List<int> AllMonitorIndices(int count)
        {
            List<int> list = new List<int>(count);
            for (int i = 0; i < count; i++) list.Add(i);
            return list;
        }

        private static List<int> ResolveTargets(List<MonitorState> monitors, string selector)
        {
            List<int> result = new List<int>();
            if (string.IsNullOrWhiteSpace(selector) || selector.Equals("all", StringComparison.OrdinalIgnoreCase))
                return AllMonitorIndices(monitors.Count);

            int idx;
            if (int.TryParse(selector, out idx))
            {
                // 1-based user index (ClickMonitorDDC convention)
                if (idx >= 1 && idx <= monitors.Count)
                {
                    result.Add(idx - 1);
                    return result;
                }
            }

            for (int i = 0; i < monitors.Count; i++)
            {
                if (monitors[i].FriendlyName.IndexOf(selector, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    monitors[i].DeviceName.IndexOf(selector, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    monitors[i].ConnectionType.IndexOf(selector, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    result.Add(i);
                }
            }
            return result;
        }

        public static bool TryReadValueOrDelta(List<string> tokens, ref int index, out int value, out bool isDelta)
        {
            value = 0;
            isDelta = false;
            if (index + 1 >= tokens.Count)
            {
                index++;
                return false;
            }

            string next = tokens[index + 1];
            // Support ClickMonitorDDC spaced operator: "b + 10" or "b - 10"
            if ((next == "+" || next == "-") && index + 2 < tokens.Count)
            {
                int mag;
                if (int.TryParse(tokens[index + 2], out mag))
                {
                    isDelta = true;
                    value = next == "-" ? -mag : mag;
                    index += 3;
                    return true;
                }
            }

            if (next.StartsWith("+") || next.StartsWith("-"))
            {
                int delta;
                if (int.TryParse(next, out delta))
                {
                    isDelta = true;
                    value = delta;
                    index += 2;
                    return true;
                }
            }

            int abs;
            if (int.TryParse(next, out abs))
            {
                isDelta = false;
                value = abs;
                index += 2;
                return true;
            }

            index++;
            return false;
        }

        public static bool TryParseNumber(string text, out uint val)
        {
            val = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return uint.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out val);
            return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out val);
        }

        public static bool TryParseColorPreset(string text, out uint code)
        {
            if (TryParseNumber(text, out code)) return true;
            string norm = text.Replace(" ", "").ToLowerInvariant();
            foreach (KeyValuePair<uint, string> kv in VcpCodes.KnownColorPresets)
            {
                if (kv.Value.Replace(" ", "").ToLowerInvariant() == norm)
                {
                    code = kv.Key;
                    return true;
                }
            }
            code = 0;
            return false;
        }

        public static bool TryParseInputSource(string text, out uint code)
        {
            if (TryParseNumber(text, out code)) return true;
            string norm = text.Replace(" ", "").Replace("-", "").ToLowerInvariant();
            if (norm == "dp1" || norm == "displayport1") { code = 0x0F; return true; }
            if (norm == "dp2" || norm == "displayport2") { code = 0x10; return true; }
            if (norm == "hdmi1") { code = 0x11; return true; }
            if (norm == "hdmi2") { code = 0x12; return true; }
            if (norm == "hdmi3") { code = 0x13; return true; }
            if (norm == "hdmi4") { code = 0x14; return true; }
            if (norm == "usbc" || norm == "usbc1") { code = 0x1A; return true; }

            foreach (KeyValuePair<uint, string> kv in VcpCodes.KnownInputSources)
            {
                if (kv.Value.Replace(" ", "").Replace("-", "").ToLowerInvariant() == norm)
                {
                    code = kv.Key;
                    return true;
                }
            }
            code = 0;
            return false;
        }

        public string FormatMonitorList()
        {
            List<MonitorState> list = _controller.GetMonitors();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format("Detected {0} active display(s):", list.Count));
            for (int i = 0; i < list.Count; i++)
            {
                MonitorState m = list[i];
                string colorMode = m.HdrActive ? string.Format("HDR ({0} nits SDR)", m.SdrWhiteLevelNits) :
                                   m.AcmActive ? "ACM (Auto Color Mgmt)" : "SDR";
                sb.AppendLine(string.Format("  [{0}] {1} ({2}) | {3} | {4} | {5} | {6}x{7}",
                    i + 1, m.FriendlyName, m.DeviceName, m.ConnectionType, m.Backend, colorMode, m.BoundsWidth, m.BoundsHeight));
                sb.AppendLine(string.Format("      Brightness: {0} | Contrast: {1} | RGB: {2}/{3}/{4} | Preset: {5} | Input: {6} | NV Vibrance: {7}",
                    m.Brightness.Supported ? m.Brightness.Percent + "%" : "N/A",
                    m.Contrast.Supported ? m.Contrast.Percent + "%" : "N/A",
                    m.RedGain.Supported ? m.RedGain.Percent.ToString() : "-",
                    m.GreenGain.Supported ? m.GreenGain.Percent.ToString() : "-",
                    m.BlueGain.Supported ? m.BlueGain.Percent.ToString() : "-",
                    m.ColorPresetSupported ? VcpCodes.GetColorPresetName(m.CurrentColorPreset) : "N/A",
                    m.InputSourceSupported ? VcpCodes.GetInputSourceName(m.CurrentInputSource) : "N/A",
                    m.DigitalVibranceSupported ? m.DigitalVibrancePercent + "%" : "N/A"));
            }
            return sb.ToString();
        }

        public static string GetHelpText()
        {
            return
                "ClickMonitorDDC W11 - Modern Windows 11 HDMI/DDC-CI Monitor Controller\r\n" +
                "Usage: ClickMonitorDDC-W11.exe [monitor] [commands...]\r\n\r\n" +
                "Commands:\r\n" +
                "  --list, -l                List displays, HDR/ACM status, and current values\r\n" +
                "  m <index|name|all>        Target monitor (1-based index or name substring)\r\n" +
                "  b <0-100 | +N | -N>       Set or adjust Brightness\r\n" +
                "  c <0-100 | +N | -N>       Set or adjust Contrast\r\n" +
                "  r / g / bl <0-100|+N|-N>  Set Red, Green, or Blue hardware gain\r\n" +
                "  cp <sRGB|6500K|User1|id>  Set Color Preset (VCP 0x14)\r\n" +
                "  sat <0-100 | +N | -N>     Set Saturation (DDC 0x8A or NVIDIA Vibrance)\r\n" +
                "  dv <0-100|+N|-N|reset>    Set NVIDIA Digital Vibrance via NVAPI\r\n" +
                "  v <0-100 | +N | -N>       Set Monitor Speaker Volume (VCP 0x62)\r\n" +
                "  s <HDMI1|HDMI2|DP1|id>    Switch Input Source (VCP 0x60)\r\n" +
                "  dim <0-85> | warm <0-100> Software dim/warmth overlay (HDR/ACM safe)\r\n" +
                "  p <ProfileName>           Apply saved profile\r\n" +
                "  t <cmd1> t <cmd2>         Toggle between command groups\r\n" +
                "  vcp <0xCode> [value]      Read or write raw MCCS VCP code\r\n" +
                "  off | standby             Put targeted monitor(s) into standby\r\n" +
                "  --selftest                Run built-in unit/parser diagnostics\r\n";
        }

        // --- Single-Instance Named Pipe IPC ---

        public static bool TrySendToRunningInstance(string[] args, out string response)
        {
            response = string.Empty;
            try
            {
                using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut))
                {
                    client.Connect(350);
                    string payload = EncodeArgs(args);
                    using (StreamWriter writer = new StreamWriter(client, Encoding.UTF8, 1024, true))
                    using (StreamReader reader = new StreamReader(client, Encoding.UTF8, true, 1024, true))
                    {
                        writer.WriteLine(payload);
                        writer.Flush();
                        response = reader.ReadToEnd();
                    }
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static Thread StartIpcServer(Func<string[], string> handler, CancellationToken token)
        {
            Thread t = new Thread(delegate()
            {
                while (!token.IsCancellationRequested)
                {
                    NamedPipeServerStream server = null;
                    try
                    {
                        server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        IAsyncResult ar = server.BeginWaitForConnection(null, null);
                        WaitHandle[] handles = new WaitHandle[] { ar.AsyncWaitHandle, token.WaitHandle };
                        int signaled = WaitHandle.WaitAny(handles);
                        if (signaled == 1 || token.IsCancellationRequested)
                        {
                            server.Dispose();
                            break;
                        }
                        server.EndWaitForConnection(ar);

                        using (StreamReader reader = new StreamReader(server, Encoding.UTF8, true, 1024, true))
                        using (StreamWriter writer = new StreamWriter(server, Encoding.UTF8, 1024, true))
                        {
                            string line = reader.ReadLine();
                            string[] parsedArgs = DecodeArgs(line);
                            string resp = handler != null ? handler(parsedArgs) : string.Empty;
                            writer.Write(resp ?? string.Empty);
                            writer.Flush();
                        }
                        server.Dispose();
                    }
                    catch
                    {
                        if (server != null)
                        {
                            try { server.Dispose(); }
                            catch { }
                        }
                        Thread.Sleep(100);
                    }
                }
            });
            t.IsBackground = true;
            t.Name = "ClickMonitorDDC-IPC";
            t.Start();
            return t;
        }

        private static string EncodeArgs(string[] args)
        {
            if (args == null || args.Length == 0) return "__SHOW__";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < args.Length; i++)
            {
                if (i > 0) sb.Append('\t');
                sb.Append((args[i] ?? string.Empty).Replace("\r", "").Replace("\n", "").Replace("\t", " "));
            }
            return sb.ToString();
        }

        private static string[] DecodeArgs(string payload)
        {
            if (string.IsNullOrEmpty(payload) || payload == "__SHOW__")
                return new string[0];
            return payload.Split('\t');
        }
    }
}
