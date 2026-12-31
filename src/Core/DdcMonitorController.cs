using System;
using System.Collections.Generic;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClickMonitorDDCW11.Native;

namespace ClickMonitorDDCW11.Core
{
    public sealed class DdcMonitorController : IDisposable
    {
        private const int MinI2cDelayMs = 45;
        private const int MaxRetries = 3;
        private const int RetryBackoffMs = 55;

        private sealed class DisplayPathMetadata
        {
            public string GdiDeviceName;
            public string FriendlyName;
            public string DevicePath;
            public string ConnectionType;
            public bool IsInternal;
            public WindowsColorMode ColorMode;
            public bool HdrSupported;
            public bool HdrActive;
            public bool AcmActive;
            public int SdrWhiteLevelNits;
            public uint BitsPerColorChannel;
        }

        private static readonly IntPtr InvalidPhysicalHandle = new IntPtr(-1);

        private sealed class MonitorSlot : IDisposable
        {
            public MonitorState State;
            public IntPtr HMonitor;
            public IntPtr PhysicalHandle;
            public bool HasPhysicalHandle;
            public bool AutoSwitchUserPresetForRgb;

            private readonly object _queueLock = new object();
            private readonly Dictionary<byte, uint> _pendingVcp = new Dictionary<byte, uint>();
            private readonly List<byte> _pendingOrder = new List<byte>();
            private int? _pendingWmiBrightness;
            private readonly AutoResetEvent _signal = new AutoResetEvent(false);
            private readonly ManualResetEventSlim _idle = new ManualResetEventSlim(true);
            private readonly Thread _workerThread;
            private volatile bool _disposed;
            private DateTime _lastI2cUtc = DateTime.MinValue;
            private int _consecutiveFailures;
            private readonly Func<MonitorSlot, bool> _reacquireCallback;

            public MonitorSlot(MonitorState state, IntPtr hMonitor, IntPtr physicalHandle, bool hasPhysicalHandle, Func<MonitorSlot, bool> reacquireCallback)
            {
                State = state;
                HMonitor = hMonitor;
                PhysicalHandle = physicalHandle;
                HasPhysicalHandle = hasPhysicalHandle;
                _reacquireCallback = reacquireCallback;
                _workerThread = new Thread(WorkerLoop);
                _workerThread.IsBackground = true;
                _workerThread.Name = "DDC-Worker-" + state.Index;
                _workerThread.Start();
            }

            public void EnqueueVcp(byte vcpCode, uint rawValue)
            {
                if (_disposed) return;
                lock (_queueLock)
                {
                    if (!_pendingVcp.ContainsKey(vcpCode))
                        _pendingOrder.Add(vcpCode);
                    _pendingVcp[vcpCode] = rawValue;
                    _idle.Reset();
                }
                _signal.Set();
            }

            public void EnqueueWmiBrightness(int percent)
            {
                if (_disposed) return;
                lock (_queueLock)
                {
                    _pendingWmiBrightness = percent;
                    _idle.Reset();
                }
                _signal.Set();
            }

            public void WaitIdle(int timeoutMs)
            {
                if (_disposed) return;
                _idle.Wait(timeoutMs);
            }

            private void WorkerLoop()
            {
                while (!_disposed)
                {
                    _signal.WaitOne(250);
                    if (_disposed) break;

                    while (!_disposed)
                    {
                        byte code = 0;
                        uint val = 0;
                        bool hasVcp = false;
                        int? wmiVal = null;

                        lock (_queueLock)
                        {
                            if (_pendingWmiBrightness.HasValue)
                            {
                                wmiVal = _pendingWmiBrightness;
                                _pendingWmiBrightness = null;
                            }
                            else if (_pendingOrder.Count > 0)
                            {
                                code = _pendingOrder[0];
                                _pendingOrder.RemoveAt(0);
                                val = _pendingVcp[code];
                                _pendingVcp.Remove(code);
                                hasVcp = true;
                            }
                            else
                            {
                                _idle.Set();
                                break;
                            }
                        }

                        if (wmiVal.HasValue)
                        {
                            TrySetWmiBrightness(wmiVal.Value);
                        }
                        else if (hasVcp)
                        {
                            ExecuteDdcWrite(code, val);
                        }
                    }
                }
            }

            private void ExecuteDdcWrite(byte vcpCode, uint rawValue)
            {
                if (!HasPhysicalHandle)
                    return;

                // Enforce VESA DDC/CI pacing (~45ms between I2C commands)
                double elapsedMs = (DateTime.UtcNow - _lastI2cUtc).TotalMilliseconds;
                if (elapsedMs < MinI2cDelayMs)
                {
                    int sleep = (int)Math.Ceiling(MinI2cDelayMs - elapsedMs);
                    if (sleep > 0 && sleep <= 200)
                        Thread.Sleep(sleep);
                }

                bool ok = false;
                for (int attempt = 0; attempt < MaxRetries; attempt++)
                {
                    if (_disposed) return;
                    if (!HasPhysicalHandle) break;

                    ok = NativeMethods.SetVCPFeature(PhysicalHandle, vcpCode, rawValue);
                    _lastI2cUtc = DateTime.UtcNow;
                    if (ok)
                    {
                        _consecutiveFailures = 0;
                        State.LastError = string.Empty;
                        return;
                    }
                    Thread.Sleep(RetryBackoffMs * (attempt + 1));
                }

                _consecutiveFailures++;
                int err = Marshal.GetLastWin32Error();
                State.LastError = string.Format("DDC write 0x{0:X2} failed (Win32 0x{1:X8})", vcpCode, err);

                // Automatic stale-handle recovery (e.g. after monitor sleep/wake)
                if (_consecutiveFailures >= 2 && _reacquireCallback != null)
                {
                    if (_reacquireCallback(this) && HasPhysicalHandle)
                    {
                        Thread.Sleep(MinI2cDelayMs);
                        if (NativeMethods.SetVCPFeature(PhysicalHandle, vcpCode, rawValue))
                        {
                            _lastI2cUtc = DateTime.UtcNow;
                            _consecutiveFailures = 0;
                            State.LastError = string.Empty;
                        }
                    }
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _signal.Set();
                try
                {
                    if (_workerThread.IsAlive)
                        _workerThread.Join(500);
                }
                catch { }

                if (HasPhysicalHandle)
                {
                    try { NativeMethods.DestroyPhysicalMonitor(PhysicalHandle); }
                    catch { }
                    HasPhysicalHandle = false;
                    PhysicalHandle = InvalidPhysicalHandle;
                }
                _signal.Dispose();
                _idle.Dispose();
            }
        }

        private readonly object _slotsLock = new object();
        private readonly object _refreshLock = new object();
        private readonly object _softLock = new object();
        private readonly List<MonitorSlot> _slots = new List<MonitorSlot>();
        private readonly Dictionary<string, int> _savedSoftDim = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _savedSoftWarmth = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ParsedCapabilities> _capabilitiesCache = new Dictionary<string, ParsedCapabilities>(StringComparer.OrdinalIgnoreCase);
        private readonly NvApiController _nvApi = new NvApiController();
        private bool _autoSwitchUserPreset = true;
        private bool _disposed;

        public bool IsNvidiaVibranceAvailable { get { return _nvApi.IsAvailable; } }
        public string NvidiaStatusMessage { get { return _nvApi.InitMessage; } }

        public event Action MonitorsChanged;
        public event Action<MonitorState> MonitorStateUpdated;

        public bool AutoSwitchToUserPresetForRgb
        {
            get { return _autoSwitchUserPreset; }
            set { _autoSwitchUserPreset = value; }
        }

        public List<MonitorState> GetMonitors()
        {
            lock (_slotsLock)
            {
                List<MonitorState> copy = new List<MonitorState>(_slots.Count);
                for (int i = 0; i < _slots.Count; i++)
                    copy.Add(_slots[i].State);
                return copy;
            }
        }

        private sealed class RawMonitorEntry
        {
            public int Index;
            public string GdiName;
            public NativeMethods.MONITORINFOEX MonitorInfo;
            public DisplayPathMetadata Meta;
            public IntPtr HMonitor;
            public IntPtr PhysHandle;
            public bool HasPhysHandle;
            public string DxvaDesc;
        }

        public void RefreshMonitors()
        {
            lock (_refreshLock)
            {
                if (_disposed) return;
                RefreshMonitorsInternal();
            }
        }

        private void RefreshMonitorsInternal()
        {
            Dictionary<string, DisplayPathMetadata> pathMeta = QueryDisplayConfigMetadata();
            List<RawMonitorEntry> rawEntries = new List<RawMonitorEntry>();
            int monitorIndex = 0;

            NativeMethods.MonitorEnumProc callback = delegate(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData)
            {
                NativeMethods.MONITORINFOEX mi = new NativeMethods.MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                if (!NativeMethods.GetMonitorInfo(hMonitor, ref mi))
                    return true;

                string gdiName = mi.szDevice ?? string.Empty;
                DisplayPathMetadata meta;
                pathMeta.TryGetValue(gdiName, out meta);

                uint physCount = 0;
                NativeMethods.PHYSICAL_MONITOR[] physMonitors = null;
                bool hasPhys = NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out physCount) && physCount > 0;
                if (hasPhys)
                {
                    physMonitors = new NativeMethods.PHYSICAL_MONITOR[physCount];
                    if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, physCount, physMonitors))
                    {
                        physMonitors = null;
                        physCount = 0;
                    }
                }

                if (physMonitors != null && physCount > 0)
                {
                    for (int p = 0; p < physCount; p++)
                    {
                        // Note: dxva2 physical monitor handles are 0-based indices, so IntPtr.Zero (0) IS valid!
                        rawEntries.Add(new RawMonitorEntry
                        {
                            Index = monitorIndex++,
                            GdiName = gdiName,
                            MonitorInfo = mi,
                            Meta = meta,
                            HMonitor = hMonitor,
                            PhysHandle = physMonitors[p].hPhysicalMonitor,
                            HasPhysHandle = true,
                            DxvaDesc = physMonitors[p].szPhysicalMonitorDescription
                        });
                    }
                }
                else
                {
                    rawEntries.Add(new RawMonitorEntry
                    {
                        Index = monitorIndex++,
                        GdiName = gdiName,
                        MonitorInfo = mi,
                        Meta = meta,
                        HMonitor = hMonitor,
                        PhysHandle = InvalidPhysicalHandle,
                        HasPhysHandle = false,
                        DxvaDesc = null
                    });
                }

                return true;
            };

            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);

            // Probe independent display I2C buses in parallel for fast multi-monitor discovery
            MonitorSlot[] builtSlots = new MonitorSlot[rawEntries.Count];
            if (rawEntries.Count == 1)
            {
                RawMonitorEntry e = rawEntries[0];
                MonitorState st = BuildMonitorState(e.Index, e.GdiName, e.MonitorInfo, e.Meta, e.DxvaDesc, e.PhysHandle, e.HasPhysHandle);
                RestoreSoftwareState(st);
                MonitorSlot slot = new MonitorSlot(st, e.HMonitor, e.PhysHandle, e.HasPhysHandle, ReacquireSlotHandle);
                slot.AutoSwitchUserPresetForRgb = _autoSwitchUserPreset;
                builtSlots[0] = slot;
            }
            else if (rawEntries.Count > 1)
            {
                Parallel.For(0, rawEntries.Count, delegate(int idx)
                {
                    RawMonitorEntry e = rawEntries[idx];
                    MonitorState st = BuildMonitorState(e.Index, e.GdiName, e.MonitorInfo, e.Meta, e.DxvaDesc, e.PhysHandle, e.HasPhysHandle);
                    RestoreSoftwareState(st);
                    MonitorSlot slot = new MonitorSlot(st, e.HMonitor, e.PhysHandle, e.HasPhysHandle, ReacquireSlotHandle);
                    slot.AutoSwitchUserPresetForRgb = _autoSwitchUserPreset;
                    builtSlots[idx] = slot;
                });
            }

            List<MonitorSlot> oldSlots;
            lock (_slotsLock)
            {
                oldSlots = new List<MonitorSlot>(_slots);
                _slots.Clear();
                for (int i = 0; i < builtSlots.Length; i++)
                {
                    if (builtSlots[i] != null)
                        _slots.Add(builtSlots[i]);
                }
            }

            for (int i = 0; i < oldSlots.Count; i++)
                oldSlots[i].Dispose();

            Action evt = MonitorsChanged;
            if (evt != null) evt();
        }

        private void RestoreSoftwareState(MonitorState st)
        {
            lock (_softLock)
            {
                int dim;
                if (_savedSoftDim.TryGetValue(st.Id, out dim))
                    st.SoftwareDimPercent = dim;
                int warmth;
                if (_savedSoftWarmth.TryGetValue(st.Id, out warmth))
                    st.SoftwareWarmthPercent = warmth;
            }
        }

        private bool ReacquireSlotHandle(MonitorSlot slot)
        {
            try
            {
                IntPtr foundHMon = IntPtr.Zero;
                NativeMethods.MonitorEnumProc finder = delegate(IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data)
                {
                    NativeMethods.MONITORINFOEX mi = new NativeMethods.MONITORINFOEX();
                    mi.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFOEX));
                    if (NativeMethods.GetMonitorInfo(hMonitor, ref mi) &&
                        string.Equals(mi.szDevice, slot.State.DeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        foundHMon = hMonitor;
                        return false;
                    }
                    return true;
                };
                NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, finder, IntPtr.Zero);
                if (foundHMon == IntPtr.Zero) return false;

                uint count;
                if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(foundHMon, out count) || count == 0)
                    return false;

                NativeMethods.PHYSICAL_MONITOR[] arr = new NativeMethods.PHYSICAL_MONITOR[count];
                if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(foundHMon, count, arr))
                    return false;

                bool hadOld = slot.HasPhysicalHandle;
                IntPtr oldHandle = slot.PhysicalHandle;
                slot.HMonitor = foundHMon;
                slot.PhysicalHandle = arr[0].hPhysicalMonitor;
                slot.HasPhysicalHandle = true;

                // Destroy any extra handles beyond index 0
                for (int i = 1; i < arr.Length; i++)
                {
                    NativeMethods.DestroyPhysicalMonitor(arr[i].hPhysicalMonitor);
                }
                if (hadOld)
                    NativeMethods.DestroyPhysicalMonitor(oldHandle);

                return true;
            }
            catch
            {
                return false;
            }
        }

        private MonitorState BuildMonitorState(
            int index,
            string gdiName,
            NativeMethods.MONITORINFOEX mi,
            DisplayPathMetadata meta,
            string dxvaDesc,
            IntPtr physHandle,
            bool hasPhysHandle)
        {
            MonitorState st = new MonitorState();
            st.Index = index;
            st.DeviceName = gdiName;
            st.IsPrimary = (mi.dwFlags & 1) != 0;
            st.BoundsLeft = mi.rcMonitor.Left;
            st.BoundsTop = mi.rcMonitor.Top;
            st.BoundsWidth = mi.rcMonitor.Right - mi.rcMonitor.Left;
            st.BoundsHeight = mi.rcMonitor.Bottom - mi.rcMonitor.Top;

            if (meta != null)
            {
                st.Id = !string.IsNullOrWhiteSpace(meta.DevicePath) ? meta.DevicePath : gdiName;
                st.ConnectionType = meta.ConnectionType;
                st.IsInternal = meta.IsInternal;
                st.ColorMode = meta.ColorMode;
                st.HdrSupported = meta.HdrSupported;
                st.HdrActive = meta.HdrActive;
                st.AcmActive = meta.AcmActive;
                st.SdrWhiteLevelNits = meta.SdrWhiteLevelNits;
                st.BitsPerColorChannel = meta.BitsPerColorChannel;

                if (!string.IsNullOrWhiteSpace(meta.FriendlyName))
                    st.FriendlyName = meta.FriendlyName.Trim();
            }
            else
            {
                st.Id = gdiName;
            }

            if (string.IsNullOrWhiteSpace(st.FriendlyName) || st.FriendlyName == "Monitor")
            {
                if (!string.IsNullOrWhiteSpace(dxvaDesc) &&
                    !dxvaDesc.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase))
                {
                    st.FriendlyName = dxvaDesc.Trim();
                }
                else
                {
                    st.FriendlyName = st.IsInternal ? "Built-in Display" : string.Format("Display {0}", index + 1);
                }
            }

            // Probe NVIDIA Digital Vibrance (works for any display connected to an NVIDIA GPU)
            ProbeNvidiaDigitalVibrance(st);

            // 1. Try WMI first for internal laptop screens
            if (st.IsInternal)
            {
                int wmiBright;
                if (TryGetWmiBrightness(out wmiBright))
                {
                    st.Backend = MonitorControlBackend.WmiInternal;
                    st.Brightness.Supported = true;
                    st.Brightness.RawCurrent = (uint)wmiBright;
                    st.Brightness.RawMax = 100;
                    return st;
                }
            }

            // 2. Try DDC/CI via dxva2.dll (0x0 is a valid dxva2 handle — always check hasPhysHandle!)
            if (hasPhysHandle)
            {
                ProbeDdcCapabilitiesAndValues(st, physHandle);
            }

            // 3. Fallback WMI check if internal detection wasn't explicit
            if (st.Backend == MonitorControlBackend.None)
            {
                int wmiBright;
                if (TryGetWmiBrightness(out wmiBright) && st.IsPrimary)
                {
                    st.Backend = MonitorControlBackend.WmiInternal;
                    st.IsInternal = true;
                    st.Brightness.Supported = true;
                    st.Brightness.RawCurrent = (uint)wmiBright;
                    st.Brightness.RawMax = 100;
                }
            }

            return st;
        }

        private void ProbeNvidiaDigitalVibrance(MonitorState st)
        {
            if (!_nvApi.IsAvailable || string.IsNullOrWhiteSpace(st.DeviceName))
                return;

            NvApiController.NV_DISPLAY_DVC_INFO_EX dvc;
            if (_nvApi.TryGetVibrance(st.DeviceName, out dvc))
            {
                st.DigitalVibranceSupported = true;
                st.DigitalVibranceCurrent = dvc.currentLevel;
                st.DigitalVibranceMin = dvc.minLevel;
                st.DigitalVibranceMax = dvc.maxLevel;
                st.DigitalVibranceDefault = dvc.defaultLevel;
            }
        }

        private void ProbeDdcCapabilitiesAndValues(MonitorState st, IntPtr physHandle)
        {
            // Reuse cached MCCS capabilities string per EDID device path (avoids slow 1.5s multi-packet I2C reads on wake/refresh)
            ParsedCapabilities cachedCaps = null;
            lock (_capabilitiesCache)
            {
                _capabilitiesCache.TryGetValue(st.Id, out cachedCaps);
            }

            if (cachedCaps != null)
            {
                st.Capabilities = cachedCaps;
            }
            else
            {
                string capRaw = TryReadCapabilitiesString(physHandle);
                if (!string.IsNullOrWhiteSpace(capRaw))
                {
                    st.Capabilities = CapabilitiesParser.Parse(capRaw);
                    lock (_capabilitiesCache)
                    {
                        _capabilitiesCache[st.Id] = st.Capabilities;
                    }
                    Thread.Sleep(30); // Let monitor I2C controller settle after multi-packet capabilities read
                }
            }

            if (!string.IsNullOrWhiteSpace(st.Capabilities.Model) &&
                (st.FriendlyName.StartsWith("Display ", StringComparison.OrdinalIgnoreCase) ||
                 st.FriendlyName.Equals("Generic PnP Monitor", StringComparison.OrdinalIgnoreCase)))
            {
                st.FriendlyName = st.Capabilities.Model;
            }

            bool anyDdc = false;

            // Core VCP codes — probe directly even if capability string was empty
            if (TryReadVcpRange(physHandle, VcpCodes.Brightness, st.Brightness)) anyDdc = true;
            if (TryReadVcpRange(physHandle, VcpCodes.Contrast, st.Contrast)) anyDdc = true;
            if (TryReadVcpRange(physHandle, VcpCodes.RedGain, st.RedGain)) anyDdc = true;
            if (TryReadVcpRange(physHandle, VcpCodes.GreenGain, st.GreenGain)) anyDdc = true;
            if (TryReadVcpRange(physHandle, VcpCodes.BlueGain, st.BlueGain)) anyDdc = true;

            // Saturation (only probe if in capabilities or if core DDC works)
            if (st.Capabilities.HasFeature(VcpCodes.ColorSaturation) ||
                (anyDdc && string.IsNullOrEmpty(st.Capabilities.RawString)))
            {
                TryReadVcpRange(physHandle, VcpCodes.ColorSaturation, st.Saturation);
            }

            // Speaker Volume
            if (st.Capabilities.HasFeature(VcpCodes.AudioSpeakerVolume) ||
                (anyDdc && string.IsNullOrEmpty(st.Capabilities.RawString)))
            {
                TryReadVcpRange(physHandle, VcpCodes.AudioSpeakerVolume, st.Volume);
            }

            // Color Preset (0x14)
            uint curPreset, maxPreset;
            if (TryGetVcpWithRetry(physHandle, VcpCodes.ColorPreset, out curPreset, out maxPreset))
            {
                anyDdc = true;
                st.ColorPresetSupported = true;
                st.CurrentColorPreset = curPreset;
                List<uint> capsPresets = st.Capabilities.GetAllowedValues(VcpCodes.ColorPreset);
                if (capsPresets.Count > 0)
                {
                    st.AvailableColorPresets.AddRange(capsPresets);
                }
                else
                {
                    // Sensible standard MCCS defaults when capability string omits 0x14 list
                    st.AvailableColorPresets.AddRange(new uint[] { 0x01, 0x04, 0x05, 0x06, 0x08, 0x0B });
                }
                if (!st.AvailableColorPresets.Contains(curPreset) && curPreset > 0)
                    st.AvailableColorPresets.Add(curPreset);
            }

            // Input Source (0x60)
            uint curInput, maxInput;
            if (TryGetVcpWithRetry(physHandle, VcpCodes.InputSource, out curInput, out maxInput))
            {
                anyDdc = true;
                st.InputSourceSupported = true;
                // Some monitors put extra high byte in 0x60 reply; low byte is standard MCCS source
                st.CurrentInputSource = curInput & 0xFF;
                List<uint> capsInputs = st.Capabilities.GetAllowedValues(VcpCodes.InputSource);
                if (capsInputs.Count > 0)
                {
                    st.AvailableInputSources.AddRange(capsInputs);
                }
                else
                {
                    st.AvailableInputSources.AddRange(new uint[] { 0x0F, 0x10, 0x11, 0x12 });
                }
                if (!st.AvailableInputSources.Contains(st.CurrentInputSource) && st.CurrentInputSource > 0)
                    st.AvailableInputSources.Add(st.CurrentInputSource);
            }

            if (anyDdc)
                st.Backend = MonitorControlBackend.DdcCi;
        }

        private static string TryReadCapabilitiesString(IntPtr physHandle)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint len;
                if (NativeMethods.GetCapabilitiesStringLength(physHandle, out len) && len > 2 && len < 8192)
                {
                    StringBuilder sb = new StringBuilder((int)len + 1);
                    if (NativeMethods.CapabilitiesRequestAndCapabilitiesReply(physHandle, sb, len))
                        return sb.ToString();
                }
                Thread.Sleep(45);
            }
            return string.Empty;
        }

        private static bool TryReadVcpRange(IntPtr physHandle, byte code, VcpRangeValue target)
        {
            uint cur, max;
            if (TryGetVcpWithRetry(physHandle, code, out cur, out max))
            {
                target.Supported = true;
                target.RawCurrent = cur;
                target.RawMax = max > 0 ? max : 100u;
                return true;
            }
            return false;
        }

        private static bool TryGetVcpWithRetry(IntPtr physHandle, byte code, out uint current, out uint max)
        {
            current = 0;
            max = 0;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint vct;
                if (NativeMethods.GetVCPFeatureAndVCPFeatureReply(physHandle, code, out vct, out current, out max))
                    return true;
                Thread.Sleep(35);
            }
            return false;
        }

        private static Dictionary<string, DisplayPathMetadata> QueryDisplayConfigMetadata()
        {
            Dictionary<string, DisplayPathMetadata> map = new Dictionary<string, DisplayPathMetadata>(StringComparer.OrdinalIgnoreCase);

            uint pathCount, modeCount;
            if (NativeMethods.GetDisplayConfigBufferSizes(NativeMethods.QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != 0)
                return map;

            if (pathCount == 0)
                return map;

            NativeMethods.DISPLAYCONFIG_PATH_INFO[] paths = new NativeMethods.DISPLAYCONFIG_PATH_INFO[pathCount];
            NativeMethods.DISPLAYCONFIG_MODE_INFO[] modes = new NativeMethods.DISPLAYCONFIG_MODE_INFO[modeCount];
            if (NativeMethods.QueryDisplayConfig(NativeMethods.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                return map;

            for (int i = 0; i < pathCount; i++)
            {
                NativeMethods.DISPLAYCONFIG_PATH_INFO path = paths[i];

                // Get GDI source name (\\.\DISPLAY1)
                NativeMethods.DISPLAYCONFIG_SOURCE_DEVICE_NAME srcName = new NativeMethods.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                srcName.header.type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                srcName.header.size = (uint)Marshal.SizeOf(typeof(NativeMethods.DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                srcName.header.adapterId = path.sourceInfo.adapterId;
                srcName.header.id = path.sourceInfo.id;

                if (NativeMethods.DisplayConfigGetDeviceInfo(ref srcName) != 0)
                    continue;

                string gdiName = srcName.viewGdiDeviceName;
                if (string.IsNullOrWhiteSpace(gdiName) || map.ContainsKey(gdiName))
                    continue;

                DisplayPathMetadata meta = new DisplayPathMetadata();
                meta.GdiDeviceName = gdiName;
                meta.ConnectionType = FormatOutputTechnology(path.targetInfo.outputTechnology);
                meta.IsInternal = IsInternalOutput(path.targetInfo.outputTechnology);

                // Get EDID friendly name & device path
                NativeMethods.DISPLAYCONFIG_TARGET_DEVICE_NAME tgtName = new NativeMethods.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                tgtName.header.type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                tgtName.header.size = (uint)Marshal.SizeOf(typeof(NativeMethods.DISPLAYCONFIG_TARGET_DEVICE_NAME));
                tgtName.header.adapterId = path.targetInfo.adapterId;
                tgtName.header.id = path.targetInfo.id;

                if (NativeMethods.DisplayConfigGetDeviceInfo(ref tgtName) == 0)
                {
                    meta.FriendlyName = tgtName.monitorFriendlyDeviceName;
                    meta.DevicePath = tgtName.monitorDevicePath;
                    meta.ConnectionType = FormatOutputTechnology(tgtName.outputTechnology);
                    meta.IsInternal = IsInternalOutput(tgtName.outputTechnology);
                }

                // Query Windows 11 24H2+ Advanced Color Info 2 (separates HDR vs ACM/WCG)
                QueryAdvancedColor(path.targetInfo.adapterId, path.targetInfo.id, meta);

                // Query SDR White Level in HDR mode
                NativeMethods.DISPLAYCONFIG_SDR_WHITE_LEVEL sdr = new NativeMethods.DISPLAYCONFIG_SDR_WHITE_LEVEL();
                sdr.header.type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL;
                sdr.header.size = (uint)Marshal.SizeOf(typeof(NativeMethods.DISPLAYCONFIG_SDR_WHITE_LEVEL));
                sdr.header.adapterId = path.targetInfo.adapterId;
                sdr.header.id = path.targetInfo.id;
                if (NativeMethods.DisplayConfigGetDeviceInfo(ref sdr) == 0 && sdr.SDRWhiteLevel > 0)
                {
                    meta.SdrWhiteLevelNits = (int)Math.Round(sdr.SDRWhiteLevel * 80.0 / 1000.0);
                }

                map[gdiName] = meta;
            }

            return map;
        }

        private static void QueryAdvancedColor(NativeMethods.LUID adapterId, uint targetId, DisplayPathMetadata meta)
        {
            // Try Win11 24H2+ API first
            NativeMethods.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2 info2 = new NativeMethods.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2();
            info2.header.type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2;
            info2.header.size = (uint)Marshal.SizeOf(typeof(NativeMethods.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2));
            info2.header.adapterId = adapterId;
            info2.header.id = targetId;

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref info2) == 0)
            {
                meta.BitsPerColorChannel = info2.bitsPerColorChannel;
                meta.HdrSupported = info2.HighDynamicRangeSupported;
                if (info2.activeColorMode == 2)
                {
                    meta.ColorMode = WindowsColorMode.Hdr;
                    meta.HdrActive = true;
                }
                else if (info2.activeColorMode == 1)
                {
                    meta.ColorMode = WindowsColorMode.AutoColorManagement;
                    meta.AcmActive = true;
                }
                else
                {
                    meta.ColorMode = WindowsColorMode.Sdr;
                }
                return;
            }

            // Fallback to Win10 / Win11 21H2-23H2 API
            NativeMethods.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO info1 = new NativeMethods.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO();
            info1.header.type = NativeMethods.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO;
            info1.header.size = (uint)Marshal.SizeOf(typeof(NativeMethods.DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO));
            info1.header.adapterId = adapterId;
            info1.header.id = targetId;

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref info1) == 0)
            {
                meta.BitsPerColorChannel = info1.bitsPerColorChannel;
                meta.HdrSupported = info1.AdvancedColorSupported;
                if (info1.AdvancedColorEnabled)
                {
                    if (info1.WideColorEnforced)
                    {
                        meta.ColorMode = WindowsColorMode.AutoColorManagement;
                        meta.AcmActive = true;
                    }
                    else
                    {
                        meta.ColorMode = WindowsColorMode.Hdr;
                        meta.HdrActive = true;
                    }
                }
            }
        }

        private static bool IsInternalOutput(NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY tech)
        {
            return tech == NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL ||
                   tech == NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED ||
                   tech == NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS ||
                   tech == NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_UDI_EMBEDDED;
        }

        private static string FormatOutputTechnology(NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY tech)
        {
            switch (tech)
            {
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI:
                    return "HDMI";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EXTERNAL:
                    return "DisplayPort";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_USB_TUNNEL:
                    return "USB-C DP";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED:
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL:
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS:
                    return "Internal eDP";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DVI:
                    return "DVI";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HD15:
                    return "VGA";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_MIRACAST:
                    return "Wireless";
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_WIRED:
                case NativeMethods.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL:
                    return "Virtual";
                default:
                    return "Display";
            }
        }

        // --- WMI Internal Panel Support ---
        private static bool TryGetWmiBrightness(out int percent)
        {
            percent = 0;
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\wmi", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        percent = Convert.ToInt32(obj["CurrentBrightness"]);
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool TrySetWmiBrightness(int percent)
        {
            percent = ClampPercent(percent);
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\wmi", "SELECT * FROM WmiMonitorBrightnessMethods"))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        obj.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // --- Public Control Methods ---

        public void SetBrightness(int monitorIndex, int percent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null) return;
            percent = ClampPercent(percent);

            if (slot.State.Backend == MonitorControlBackend.WmiInternal)
            {
                slot.State.Brightness.RawCurrent = (uint)percent;
                slot.State.Brightness.RawMax = 100;
                slot.EnqueueWmiBrightness(percent);
            }
            else if (slot.State.Backend == MonitorControlBackend.DdcCi && slot.State.Brightness.Supported)
            {
                uint raw = slot.State.Brightness.PercentToRaw(percent);
                slot.State.Brightness.RawCurrent = raw;
                slot.EnqueueVcp(VcpCodes.Brightness, raw);
            }
            NotifyStateUpdated(slot.State);
        }

        public void AdjustBrightness(int monitorIndex, int deltaPercent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.State.Brightness.Supported) return;
            SetBrightness(monitorIndex, ClampPercent(slot.State.Brightness.Percent + deltaPercent));
        }

        public void SetContrast(int monitorIndex, int percent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi || !slot.State.Contrast.Supported) return;
            percent = ClampPercent(percent);
            uint raw = slot.State.Contrast.PercentToRaw(percent);
            slot.State.Contrast.RawCurrent = raw;
            slot.EnqueueVcp(VcpCodes.Contrast, raw);
            NotifyStateUpdated(slot.State);
        }

        public void AdjustContrast(int monitorIndex, int deltaPercent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.State.Contrast.Supported) return;
            SetContrast(monitorIndex, ClampPercent(slot.State.Contrast.Percent + deltaPercent));
        }

        public void SetRgbGain(int monitorIndex, byte vcpCode, int percent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi) return;

            VcpRangeValue target = null;
            if (vcpCode == VcpCodes.RedGain) target = slot.State.RedGain;
            else if (vcpCode == VcpCodes.GreenGain) target = slot.State.GreenGain;
            else if (vcpCode == VcpCodes.BlueGain) target = slot.State.BlueGain;

            if (target == null || !target.Supported) return;

            // Many HDMI monitors require switching Color Preset (0x14) to User 1 (0x0B) before accepting RGB writes
            if (_autoSwitchUserPreset &&
                slot.State.ColorPresetSupported &&
                slot.State.CurrentColorPreset != 0x0B &&
                slot.State.CurrentColorPreset != 0x0C &&
                slot.State.CurrentColorPreset != 0x0D &&
                slot.State.AvailableColorPresets.Contains(0x0B))
            {
                slot.State.CurrentColorPreset = 0x0B;
                slot.EnqueueVcp(VcpCodes.ColorPreset, 0x0B);
            }

            percent = ClampPercent(percent);
            uint raw = target.PercentToRaw(percent);
            target.RawCurrent = raw;
            slot.EnqueueVcp(vcpCode, raw);
            NotifyStateUpdated(slot.State);
        }

        public void SetColorPreset(int monitorIndex, uint presetCode)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi || !slot.State.ColorPresetSupported) return;
            slot.State.CurrentColorPreset = presetCode;
            slot.EnqueueVcp(VcpCodes.ColorPreset, presetCode);
            NotifyStateUpdated(slot.State);
        }

        public void SetSaturation(int monitorIndex, int percent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi || !slot.State.Saturation.Supported) return;
            percent = ClampPercent(percent);
            uint raw = slot.State.Saturation.PercentToRaw(percent);
            slot.State.Saturation.RawCurrent = raw;
            slot.EnqueueVcp(VcpCodes.ColorSaturation, raw);
            NotifyStateUpdated(slot.State);
        }

        public void SetDigitalVibrance(int monitorIndex, int percent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.State.DigitalVibranceSupported) return;
            percent = ClampPercent(percent);
            int raw = MonitorState.VibrancePercentToRaw(percent, slot.State.DigitalVibranceMin, slot.State.DigitalVibranceMax);
            if (_nvApi.TrySetVibrance(slot.State.DeviceName, raw))
            {
                slot.State.DigitalVibranceCurrent = raw;
                NotifyStateUpdated(slot.State);
            }
        }

        public void AdjustDigitalVibrance(int monitorIndex, int deltaPercent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.State.DigitalVibranceSupported) return;
            SetDigitalVibrance(monitorIndex, ClampPercent(slot.State.DigitalVibrancePercent + deltaPercent));
        }

        public void ResetDigitalVibrance(int monitorIndex)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.State.DigitalVibranceSupported) return;
            if (_nvApi.TrySetVibrance(slot.State.DeviceName, slot.State.DigitalVibranceDefault))
            {
                slot.State.DigitalVibranceCurrent = slot.State.DigitalVibranceDefault;
                NotifyStateUpdated(slot.State);
            }
        }

        public void SetVolume(int monitorIndex, int percent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi || !slot.State.Volume.Supported) return;
            percent = ClampPercent(percent);
            uint raw = slot.State.Volume.PercentToRaw(percent);
            slot.State.Volume.RawCurrent = raw;
            slot.EnqueueVcp(VcpCodes.AudioSpeakerVolume, raw);
            NotifyStateUpdated(slot.State);
        }

        public void SetInputSource(int monitorIndex, uint sourceCode)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi || !slot.State.InputSourceSupported) return;
            slot.State.CurrentInputSource = sourceCode;
            slot.EnqueueVcp(VcpCodes.InputSource, sourceCode);
            NotifyStateUpdated(slot.State);
        }

        public void SetPowerMode(int monitorIndex, uint powerMode)
        {
            // MCCS 0xD6: 1=On, 2=Standby, 3=Suspend, 4=Off(DPM), 5=HardOff
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || slot.State.Backend != MonitorControlBackend.DdcCi) return;
            slot.EnqueueVcp(VcpCodes.PowerMode, powerMode);
        }

        public void SetSoftwareDim(int monitorIndex, int dimPercent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null) return;
            dimPercent = Math.Max(0, Math.Min(85, dimPercent));
            slot.State.SoftwareDimPercent = dimPercent;
            lock (_softLock) { _savedSoftDim[slot.State.Id] = dimPercent; }
            NotifyStateUpdated(slot.State);
        }

        public void SetSoftwareWarmth(int monitorIndex, int warmthPercent)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null) return;
            warmthPercent = Math.Max(0, Math.Min(100, warmthPercent));
            slot.State.SoftwareWarmthPercent = warmthPercent;
            lock (_softLock) { _savedSoftWarmth[slot.State.Id] = warmthPercent; }
            NotifyStateUpdated(slot.State);
        }

        public bool TryGetRawVcp(int monitorIndex, byte vcpCode, out uint current, out uint max)
        {
            current = 0;
            max = 0;
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.HasPhysicalHandle) return false;
            return TryGetVcpWithRetry(slot.PhysicalHandle, vcpCode, out current, out max);
        }

        public void SetRawVcp(int monitorIndex, byte vcpCode, uint rawValue)
        {
            MonitorSlot slot = GetSlot(monitorIndex);
            if (slot == null || !slot.HasPhysicalHandle) return;
            slot.EnqueueVcp(vcpCode, rawValue);
        }

        public void ApplyProfile(MonitorProfile profile, int? specificMonitorIndex)
        {
            if (profile == null) return;
            List<MonitorState> monitors = GetMonitors();
            for (int i = 0; i < monitors.Count; i++)
            {
                if (specificMonitorIndex.HasValue && specificMonitorIndex.Value != i)
                    continue;
                if (!specificMonitorIndex.HasValue &&
                    !string.IsNullOrWhiteSpace(profile.TargetMonitorFilter) &&
                    monitors[i].FriendlyName.IndexOf(profile.TargetMonitorFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;

                if (profile.Brightness.HasValue) SetBrightness(i, profile.Brightness.Value);
                if (profile.Contrast.HasValue) SetContrast(i, profile.Contrast.Value);
                if (profile.ColorPreset.HasValue) SetColorPreset(i, profile.ColorPreset.Value);
                if (profile.RedGain.HasValue) SetRgbGain(i, VcpCodes.RedGain, profile.RedGain.Value);
                if (profile.GreenGain.HasValue) SetRgbGain(i, VcpCodes.GreenGain, profile.GreenGain.Value);
                if (profile.BlueGain.HasValue) SetRgbGain(i, VcpCodes.BlueGain, profile.BlueGain.Value);
                if (profile.Saturation.HasValue) SetSaturation(i, profile.Saturation.Value);
                if (profile.DigitalVibrance.HasValue) SetDigitalVibrance(i, profile.DigitalVibrance.Value);
                SetSoftwareDim(i, profile.SoftwareDimPercent);
                SetSoftwareWarmth(i, profile.SoftwareWarmthPercent);
            }
        }

        public void WaitForPendingWrites(int timeoutMs)
        {
            List<MonitorSlot> copy;
            lock (_slotsLock)
            {
                copy = new List<MonitorSlot>(_slots);
            }
            for (int i = 0; i < copy.Count; i++)
                copy[i].WaitIdle(timeoutMs);
        }

        private MonitorSlot GetSlot(int index)
        {
            lock (_slotsLock)
            {
                if (index < 0 || index >= _slots.Count)
                    return null;
                return _slots[index];
            }
        }

        private void NotifyStateUpdated(MonitorState state)
        {
            Action<MonitorState> evt = MonitorStateUpdated;
            if (evt != null) evt(state);
        }

        private static int ClampPercent(int val)
        {
            if (val < 0) return 0;
            if (val > 100) return 100;
            return val;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_slotsLock)
            {
                for (int i = 0; i < _slots.Count; i++)
                    _slots[i].Dispose();
                _slots.Clear();
            }
            _nvApi.Dispose();
        }
    }
}
