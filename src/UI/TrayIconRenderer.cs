using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ClickMonitorDDCW11.Native;

namespace ClickMonitorDDCW11.UI
{
    /// <summary>
    /// Renders crisp, DPI-aware live numeric system tray icons (ClickMonitorDDC's hallmark feature)
    /// and enables mouse-wheel scrolling directly over the tray icon on Windows 11.
    /// </summary>
    public static class TrayIconRenderer
    {
        public static Icon CreateNumericIcon(int brightnessPercent, int? contrastPercent, bool taskbarIsLight, bool numericEnabled)
        {
            int size = 32;
            try
            {
                uint dpi = NativeMethods.GetDpiForSystem();
                if (dpi >= 144) size = 48;
                else if (dpi >= 120) size = 40;
                else size = 32;
            }
            catch { size = 32; }

            using (Bitmap bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                Color fgColor = taskbarIsLight ? Color.FromArgb(15, 23, 42) : Color.FromArgb(248, 250, 252);
                Color accentColor = taskbarIsLight ? Color.FromArgb(0, 103, 192) : Color.FromArgb(96, 205, 255);
                Color badgeBg = taskbarIsLight ? Color.FromArgb(24, 15, 23, 42) : Color.FromArgb(32, 255, 255, 255);

                // Subtle rounded tile border
                Rectangle tile = new Rectangle(1, 1, size - 2, size - 2);
                using (GraphicsPath path = RoundedRect(tile, size / 5))
                using (SolidBrush bg = new SolidBrush(badgeBg))
                using (Pen borderPen = new Pen(Color.FromArgb(110, accentColor), Math.Max(1.5f, size / 20f)))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(borderPen, path);
                }

                if (!numericEnabled)
                {
                    // Clean sun/monitor glyph when numeric mode is disabled
                    int r = size / 4;
                    int cx = size / 2;
                    int cy = size / 2;
                    using (SolidBrush b = new SolidBrush(accentColor))
                        g.FillEllipse(b, cx - r / 2, cy - r / 2, r, r);
                    using (Pen pen = new Pen(fgColor, Math.Max(1.8f, size / 16f)))
                    {
                        for (int a = 0; a < 8; a++)
                        {
                            double rad = a * Math.PI / 4.0;
                            float x1 = (float)(cx + Math.Cos(rad) * (r * 0.85));
                            float y1 = (float)(cy + Math.Sin(rad) * (r * 0.85));
                            float x2 = (float)(cx + Math.Cos(rad) * (r * 1.45));
                            float y2 = (float)(cy + Math.Sin(rad) * (r * 1.45));
                            g.DrawLine(pen, x1, y1, x2, y2);
                        }
                    }
                }
                else if (contrastPercent.HasValue)
                {
                    // Split view: top = brightness, bottom = contrast
                    string topText = ClampDisplayValue(brightnessPercent);
                    string botText = ClampDisplayValue(contrastPercent.Value);
                    float fontSize = size * 0.34f;
                    using (Font f = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush b1 = new SolidBrush(fgColor))
                    using (SolidBrush b2 = new SolidBrush(accentColor))
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString(topText, f, b1, new RectangleF(0, 1, size, size * 0.48f), sf);
                        g.DrawString(botText, f, b2, new RectangleF(0, size * 0.50f, size, size * 0.48f), sf);
                    }
                }
                else
                {
                    // Single large crisp Brightness number
                    string text = ClampDisplayValue(brightnessPercent);
                    float fontSize = text.Length >= 3 ? size * 0.42f : size * 0.54f;
                    using (Font f = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush brush = new SolidBrush(fgColor))
                    using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString(text, f, brush, new RectangleF(0, 0, size, size), sf);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        private static string ClampDisplayValue(int v)
        {
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            return v.ToString();
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath gp = new GraphicsPath();
            gp.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            gp.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            gp.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            gp.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            gp.CloseFigure();
            return gp;
        }
    }

    /// <summary>
    /// Low-overhead Windows 11 tray-icon mouse-wheel handler.
    /// Caches the NotifyIcon's screen RECT via Shell_NotifyIconGetRect so the WH_MOUSE_LL callback
    /// performs only an O(1) integer point-in-rect check (zero lag) and dispatches scroll events asynchronously.
    /// </summary>
    public sealed class TrayWheelWatcher : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly Action<int, bool, bool> _onWheel;
        private NativeMethods.LowLevelMouseProc _hookProc;
        private IntPtr _hookHandle = IntPtr.Zero;
        private NativeMethods.RECT _cachedRect;
        private DateTime _lastRectRefreshUtc = DateTime.MinValue;
        private bool _enabled = true;
        private bool _disposed;

        public bool Enabled
        {
            get { return _enabled; }
            set { _enabled = value; }
        }

        public TrayWheelWatcher(NotifyIcon notifyIcon, Action<int, bool, bool> onWheel)
        {
            _notifyIcon = notifyIcon;
            _onWheel = onWheel;
            _notifyIcon.MouseMove += OnTrayMouseMove;
            InstallHook();
        }

        private void OnTrayMouseMove(object sender, MouseEventArgs e)
        {
            if ((DateTime.UtcNow - _lastRectRefreshUtc).TotalMilliseconds > 400)
            {
                RefreshTrayRect();
            }
        }

        public void RefreshTrayRect()
        {
            try
            {
                NativeMethods.RECT rect;
                if (TryGetNotifyIconRect(_notifyIcon, out rect))
                {
                    _cachedRect = rect;
                    _lastRectRefreshUtc = DateTime.UtcNow;
                }
            }
            catch { }
        }

        private void InstallHook()
        {
            _hookProc = new NativeMethods.LowLevelMouseProc(MouseHookCallback);
            IntPtr hMod = NativeMethods.GetModuleHandle(null);
            _hookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _hookProc, hMod, 0);
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _enabled && wParam.ToInt32() == NativeMethods.WM_MOUSEWHEEL)
            {
                // Only act if we have a recently refreshed tray icon rect (prevents false hits)
                if ((DateTime.UtcNow - _lastRectRefreshUtc).TotalSeconds < 60 &&
                    _cachedRect.Right > _cachedRect.Left)
                {
                    NativeMethods.MSLLHOOKSTRUCT info = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                    if (_cachedRect.Contains(info.pt.X, info.pt.Y))
                    {
                        short wheelDelta = (short)((info.mouseData >> 16) & 0xFFFF);
                        int steps = wheelDelta >= 0 ? 1 : -1;
                        bool ctrl = (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0;
                        bool shift = (NativeMethods.GetAsyncKeyState(0x10) & 0x8000) != 0;

                        Action<int, bool, bool> cb = _onWheel;
                        if (cb != null)
                        {
                            System.Threading.ThreadPool.QueueUserWorkItem(delegate
                            {
                                try { cb(steps, ctrl, shift); }
                                catch { }
                            });
                        }
                        return new IntPtr(1); // Consume wheel event over tray icon
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
        }

        internal static bool TryGetNotifyIconRect(NotifyIcon notifyIcon, out NativeMethods.RECT rect)
        {
            rect = new NativeMethods.RECT();
            if (notifyIcon == null) return false;
            try
            {
                Type t = typeof(NotifyIcon);
                FieldInfo idField = t.GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo windowField = t.GetField("window", BindingFlags.NonPublic | BindingFlags.Instance);
                if (idField == null || windowField == null) return false;

                int id = (int)idField.GetValue(notifyIcon);
                NativeWindow nw = windowField.GetValue(notifyIcon) as NativeWindow;
                if (nw == null || nw.Handle == IntPtr.Zero) return false;

                NativeMethods.NOTIFYICONIDENTIFIER ident = new NativeMethods.NOTIFYICONIDENTIFIER();
                ident.cbSize = (uint)Marshal.SizeOf(typeof(NativeMethods.NOTIFYICONIDENTIFIER));
                ident.hWnd = nw.Handle;
                ident.uID = (uint)id;
                ident.guidItem = Guid.Empty;

                int hr = NativeMethods.Shell_NotifyIconGetRect(ref ident, out rect);
                return hr == 0 && rect.Right > rect.Left;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _notifyIcon.MouseMove -= OnTrayMouseMove;
            if (_hookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_hookHandle);
                _hookHandle = IntPtr.Zero;
            }
        }
    }
}
