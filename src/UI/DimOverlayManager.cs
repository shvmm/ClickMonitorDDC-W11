using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ClickMonitorDDCW11.Core;
using ClickMonitorDDCW11.Native;

namespace ClickMonitorDDCW11.UI
{
    /// <summary>
    /// Per-monitor click-through DWM overlay providing sub-0% software dimming and warm night tint.
    /// Works reliably even when Windows 11 HDR or 24H2 Auto Color Management (ACM) blocks SetDeviceGammaRamp.
    /// Uses zero resources when Dim == 0 and Warmth == 0.
    /// </summary>
    public sealed class DimOverlayManager : IDisposable
    {
        private readonly Dictionary<string, Window> _overlays = new Dictionary<string, Window>(StringComparer.OrdinalIgnoreCase);

        public void UpdateMonitor(MonitorState monitor)
        {
            if (monitor == null) return;

            bool needed = monitor.SoftwareDimPercent > 0 || monitor.SoftwareWarmthPercent > 0;
            Window win;
            _overlays.TryGetValue(monitor.Id, out win);

            if (!needed)
            {
                if (win != null)
                {
                    try { win.Close(); }
                    catch { }
                    _overlays.Remove(monitor.Id);
                }
                return;
            }

            if (win == null)
            {
                win = CreateOverlayWindow();
                _overlays[monitor.Id] = win;
            }

            // Position overlay in WPF DIPs using monitor DPI scale
            PresentationSource src = PresentationSource.FromVisual(win);
            double dpiX = 1.0, dpiY = 1.0;
            if (src != null && src.CompositionTarget != null)
            {
                dpiX = src.CompositionTarget.TransformToDevice.M11;
                dpiY = src.CompositionTarget.TransformToDevice.M22;
            }
            else
            {
                uint sysDpi = 96;
                try { sysDpi = NativeMethods.GetDpiForSystem(); } catch { }
                dpiX = sysDpi / 96.0;
                dpiY = sysDpi / 96.0;
            }

            win.Left = monitor.BoundsLeft / dpiX;
            win.Top = monitor.BoundsTop / dpiY;
            win.Width = monitor.BoundsWidth / dpiX;
            win.Height = monitor.BoundsHeight / dpiY;

            // Blend black dimming + warm amber tint
            double dimAlpha = (monitor.SoftwareDimPercent / 100.0) * 0.85;
            double warmAlpha = (monitor.SoftwareWarmthPercent / 100.0) * 0.35;
            double totalAlpha = Math.Min(0.88, dimAlpha + warmAlpha * (1.0 - dimAlpha));

            byte r = 0, g = 0, b = 0;
            if (totalAlpha > 0.001 && warmAlpha > 0.001)
            {
                double warmShare = (warmAlpha * (1.0 - dimAlpha)) / totalAlpha;
                r = (byte)Math.Round(255 * warmShare);
                g = (byte)Math.Round(135 * warmShare);
                b = (byte)Math.Round(20 * warmShare);
            }

            byte a = (byte)Math.Round(totalAlpha * 255);
            win.Background = new SolidColorBrush(Color.FromArgb(a, r, g, b));

            if (!win.IsVisible)
            {
                win.Show();
                MakeClickThrough(win);
            }
        }

        public void SyncAll(List<MonitorState> monitors)
        {
            HashSet<string> activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < monitors.Count; i++)
            {
                activeIds.Add(monitors[i].Id);
                UpdateMonitor(monitors[i]);
            }

            List<string> stale = new List<string>();
            foreach (string id in _overlays.Keys)
            {
                if (!activeIds.Contains(id))
                    stale.Add(id);
            }
            for (int i = 0; i < stale.Count; i++)
            {
                try { _overlays[stale[i]].Close(); } catch { }
                _overlays.Remove(stale[i]);
            }
        }

        private static Window CreateOverlayWindow()
        {
            Window w = new Window();
            w.WindowStyle = WindowStyle.None;
            w.AllowsTransparency = true;
            w.Topmost = true;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            w.Focusable = false;
            w.IsHitTestVisible = false;
            w.ResizeMode = ResizeMode.NoResize;
            w.Background = Brushes.Transparent;
            return w;
        }

        private static void MakeClickThrough(Window win)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                if (hwnd == IntPtr.Zero) return;
                int exStyle = NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE);
                exStyle |= NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
                NativeMethods.SetWindowLong(hwnd, NativeMethods.GWL_EXSTYLE, exStyle);
            }
            catch { }
        }

        public void Dispose()
        {
            foreach (Window w in _overlays.Values)
            {
                try { w.Close(); }
                catch { }
            }
            _overlays.Clear();
        }
    }
}
