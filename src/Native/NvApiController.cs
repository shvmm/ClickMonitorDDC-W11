using System;
using System.Runtime.InteropServices;

namespace ClickMonitorDDCW11.Native
{
    /// <summary>
    /// Zero-dependency 64-bit NVIDIA NVAPI wrapper (nvapi64.dll) for per-display Digital Vibrance (Saturation).
    /// Safely no-ops on non-NVIDIA systems without throwing DllNotFoundException.
    /// </summary>
    public sealed class NvApiController : IDisposable
    {
        private const uint ID_Initialize = 0x0150E828;
        private const uint ID_Unload = 0xD22BDD7E;
        private const uint ID_GetAssociatedNvidiaDisplayHandle = 0x35C29134;
        private const uint ID_GetAssociatedDisplayOutputId = 0xD995937E;
        private const uint ID_GetDVCInfoEx = 0x0E45002D;
        private const uint ID_SetDVCLevelEx = 0x4A82C2B1;
        private const uint ID_GetDVCInfo = 0x4085DE45;
        private const uint ID_SetDVCLevel = 0x172409B4;

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        public struct NV_DISPLAY_DVC_INFO_EX
        {
            public uint version;
            public int currentLevel;
            public int minLevel;
            public int maxLevel;
            public int defaultLevel;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 8)]
        private struct NV_DISPLAY_DVC_INFO
        {
            public uint version;
            public int currentLevel;
            public int minLevel;
            public int maxLevel;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NvAPI_QueryInterface(uint id);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiInitializeDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiUnloadDelegate();

        // NVAPI display names are ANSI strings (e.g. "\\.\DISPLAY4")
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiGetDisplayHandleDelegate(
            [MarshalAs(UnmanagedType.LPStr)] string szDisplayName,
            out IntPtr pNvDispHandle);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiGetOutputIdDelegate(IntPtr hNvDisplay, out uint outputId);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiGetDvcInfoExDelegate(IntPtr hNvDisplay, uint outputId, ref NV_DISPLAY_DVC_INFO_EX pDvcInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiSetDvcLevelExDelegate(IntPtr hNvDisplay, uint outputId, ref NV_DISPLAY_DVC_INFO_EX pDvcInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiGetDvcInfoDelegate(IntPtr hNvDisplay, uint outputId, ref NV_DISPLAY_DVC_INFO pDvcInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NvApiSetDvcLevelDelegate(IntPtr hNvDisplay, uint outputId, int level);

        private readonly object _lock = new object();
        private readonly bool _available;
        private readonly string _initMessage;
        private readonly NvApiUnloadDelegate _unload;
        private readonly NvApiGetDisplayHandleDelegate _getDisplayHandle;
        private readonly NvApiGetOutputIdDelegate _getOutputId;
        private readonly NvApiGetDvcInfoExDelegate _getDvcInfoEx;
        private readonly NvApiSetDvcLevelExDelegate _setDvcLevelEx;
        private readonly NvApiGetDvcInfoDelegate _getDvcInfo;
        private readonly NvApiSetDvcLevelDelegate _setDvcLevel;
        private bool _disposed;

        public bool IsAvailable { get { return _available; } }
        public string InitMessage { get { return _initMessage; } }

        public NvApiController()
        {
            try
            {
                if (LoadLibrary("nvapi64.dll") == IntPtr.Zero)
                {
                    _initMessage = "nvapi64.dll not present (non-NVIDIA GPU or driver not installed)";
                    return;
                }

                NvApiInitializeDelegate init = Resolve<NvApiInitializeDelegate>(ID_Initialize);
                _unload = Resolve<NvApiUnloadDelegate>(ID_Unload);
                _getDisplayHandle = Resolve<NvApiGetDisplayHandleDelegate>(ID_GetAssociatedNvidiaDisplayHandle);
                _getOutputId = Resolve<NvApiGetOutputIdDelegate>(ID_GetAssociatedDisplayOutputId);
                _getDvcInfoEx = Resolve<NvApiGetDvcInfoExDelegate>(ID_GetDVCInfoEx);
                _setDvcLevelEx = Resolve<NvApiSetDvcLevelExDelegate>(ID_SetDVCLevelEx);
                _getDvcInfo = Resolve<NvApiGetDvcInfoDelegate>(ID_GetDVCInfo);
                _setDvcLevel = Resolve<NvApiSetDvcLevelDelegate>(ID_SetDVCLevel);

                if (init == null || _getDisplayHandle == null || (_getDvcInfoEx == null && _getDvcInfo == null))
                {
                    _initMessage = "nvapi64.dll loaded, but required DVC entry points were unavailable";
                    return;
                }

                int st = init();
                if (st == 0)
                {
                    _available = true;
                    _initMessage = "NVAPI initialized";
                }
                else
                {
                    _initMessage = string.Format("NvAPI_Initialize returned status {0}", st);
                }
            }
            catch (Exception ex)
            {
                _initMessage = "NVAPI init error: " + ex.Message;
            }
        }

        private static T Resolve<T>(uint id) where T : class
        {
            IntPtr ptr = NvAPI_QueryInterface(id);
            if (ptr == IntPtr.Zero) return null;
            return Marshal.GetDelegateForFunctionPointer(ptr, typeof(T)) as T;
        }

        private static NV_DISPLAY_DVC_INFO_EX CreateExStruct()
        {
            NV_DISPLAY_DVC_INFO_EX info = new NV_DISPLAY_DVC_INFO_EX();
            info.version = (uint)Marshal.SizeOf(typeof(NV_DISPLAY_DVC_INFO_EX)) | (1u << 16);
            return info;
        }

        private static NV_DISPLAY_DVC_INFO CreateLegacyStruct()
        {
            NV_DISPLAY_DVC_INFO info = new NV_DISPLAY_DVC_INFO();
            info.version = (uint)Marshal.SizeOf(typeof(NV_DISPLAY_DVC_INFO)) | (1u << 16);
            return info;
        }

        private bool TryResolveDisplay(string gdiDeviceName, out IntPtr hDisp, out uint outputId)
        {
            hDisp = IntPtr.Zero;
            outputId = 0;
            if (!_available || _disposed || string.IsNullOrWhiteSpace(gdiDeviceName))
                return false;

            if (_getDisplayHandle(gdiDeviceName, out hDisp) != 0)
                return false;

            if (_getOutputId != null)
            {
                uint oid;
                if (_getOutputId(hDisp, out oid) == 0)
                    outputId = oid;
            }
            return true;
        }

        public bool TryGetVibrance(string gdiDeviceName, out NV_DISPLAY_DVC_INFO_EX info)
        {
            info = CreateExStruct();
            lock (_lock)
            {
                IntPtr hDisp;
                uint outputId;
                if (!TryResolveDisplay(gdiDeviceName, out hDisp, out outputId))
                    return false;

                // Prefer DVCInfoEx (supports defaultLevel and modern 0-100 range)
                if (_getDvcInfoEx != null)
                {
                    if (_getDvcInfoEx(hDisp, outputId, ref info) == 0)
                        return true;
                    info = CreateExStruct();
                    if (outputId != 0 && _getDvcInfoEx(hDisp, 0, ref info) == 0)
                        return true;
                }

                // Fallback to legacy GetDVCInfo
                if (_getDvcInfo != null)
                {
                    NV_DISPLAY_DVC_INFO leg = CreateLegacyStruct();
                    if (_getDvcInfo(hDisp, outputId, ref leg) == 0 || (outputId != 0 && _getDvcInfo(hDisp, 0, ref leg) == 0))
                    {
                        info.currentLevel = leg.currentLevel;
                        info.minLevel = leg.minLevel;
                        info.maxLevel = leg.maxLevel;
                        info.defaultLevel = (leg.minLevel + leg.maxLevel) / 2;
                        return true;
                    }
                }
                return false;
            }
        }

        public bool TrySetVibrance(string gdiDeviceName, int rawLevel)
        {
            lock (_lock)
            {
                IntPtr hDisp;
                uint outputId;
                if (!TryResolveDisplay(gdiDeviceName, out hDisp, out outputId))
                    return false;

                if (_getDvcInfoEx != null && _setDvcLevelEx != null)
                {
                    NV_DISPLAY_DVC_INFO_EX info = CreateExStruct();
                    uint activeOutputId = outputId;
                    bool got = _getDvcInfoEx(hDisp, activeOutputId, ref info) == 0;
                    if (!got && outputId != 0)
                    {
                        activeOutputId = 0;
                        info = CreateExStruct();
                        got = _getDvcInfoEx(hDisp, 0, ref info) == 0;
                    }

                    if (got)
                    {
                        info.currentLevel = Math.Max(info.minLevel, Math.Min(info.maxLevel, rawLevel));
                        if (_setDvcLevelEx(hDisp, activeOutputId, ref info) == 0)
                            return true;
                    }
                }

                if (_setDvcLevel != null)
                {
                    if (_setDvcLevel(hDisp, outputId, rawLevel) == 0)
                        return true;
                    if (outputId != 0 && _setDvcLevel(hDisp, 0, rawLevel) == 0)
                        return true;
                }

                return false;
            }
        }

        public string GetDiagnosticReport(string gdiDeviceName)
        {
            if (!_available) return "NVAPI unavailable: " + _initMessage;
            NV_DISPLAY_DVC_INFO_EX info;
            if (TryGetVibrance(gdiDeviceName, out info))
            {
                return string.Format("NVAPI DVC OK: current={0}, min={1}, max={2}, default={3}",
                    info.currentLevel, info.minLevel, info.maxLevel, info.defaultLevel);
            }
            return "NVAPI active, but display '" + gdiDeviceName + "' did not expose Digital Vibrance";
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_available && _unload != null)
                {
                    try { _unload(); } catch { }
                }
            }
        }
    }
}
