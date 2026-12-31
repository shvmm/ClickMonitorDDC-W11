using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using ClickMonitorDDCW11.Native;
using Microsoft.Win32;

namespace ClickMonitorDDCW11.UI
{
    public sealed class ThemePalette
    {
        public bool IsDark;
        public Brush WindowBg;
        public Brush CardBg;
        public Brush CardBorder;
        public Brush SubtleBg;
        public Brush HoverBg;
        public Brush TextPrimary;
        public Brush TextSecondary;
        public Brush Accent;
        public Brush AccentText;
        public Brush TrackBg;
        public Brush BadgeBg;
        public Brush BadgeText;
        public Brush WarningBg;
        public Brush WarningBorder;
        public Brush WarningText;
        public Color BorderColorRaw;

        public static ThemePalette CreateLight()
        {
            ThemePalette p = new ThemePalette();
            p.IsDark = false;
            p.WindowBg = Freeze(new SolidColorBrush(Color.FromRgb(245, 247, 251)));      // #F5F7FB
            p.CardBg = Freeze(new SolidColorBrush(Color.FromRgb(255, 255, 255)));        // #FFFFFF
            p.CardBorder = Freeze(new SolidColorBrush(Color.FromRgb(226, 232, 240)));    // #E2E8F0
            p.SubtleBg = Freeze(new SolidColorBrush(Color.FromRgb(241, 245, 249)));      // #F1F5F9
            p.HoverBg = Freeze(new SolidColorBrush(Color.FromRgb(226, 232, 240)));       // #E2E8F0
            p.TextPrimary = Freeze(new SolidColorBrush(Color.FromRgb(15, 23, 42)));      // #0F172A
            p.TextSecondary = Freeze(new SolidColorBrush(Color.FromRgb(71, 85, 105)));   // #475569
            p.Accent = Freeze(new SolidColorBrush(Color.FromRgb(0, 103, 192)));          // #0067C0 (Win11 Fluent Blue)
            p.AccentText = Freeze(new SolidColorBrush(Colors.White));
            p.TrackBg = Freeze(new SolidColorBrush(Color.FromRgb(203, 213, 225)));       // #CBD5E1
            p.BadgeBg = Freeze(new SolidColorBrush(Color.FromRgb(224, 242, 254)));       // #E0F2FE
            p.BadgeText = Freeze(new SolidColorBrush(Color.FromRgb(3, 105, 161)));       // #0369A1
            p.WarningBg = Freeze(new SolidColorBrush(Color.FromRgb(254, 243, 199)));     // #FEF3C7
            p.WarningBorder = Freeze(new SolidColorBrush(Color.FromRgb(252, 211, 77)));  // #FCD34D
            p.WarningText = Freeze(new SolidColorBrush(Color.FromRgb(146, 64, 14)));     // #92400E
            p.BorderColorRaw = Color.FromRgb(203, 213, 225);
            return p;
        }

        public static ThemePalette CreateDark()
        {
            ThemePalette p = new ThemePalette();
            p.IsDark = true;
            p.WindowBg = Freeze(new SolidColorBrush(Color.FromRgb(28, 30, 34)));         // #1C1E22
            p.CardBg = Freeze(new SolidColorBrush(Color.FromRgb(39, 42, 48)));           // #272A30
            p.CardBorder = Freeze(new SolidColorBrush(Color.FromRgb(60, 65, 74)));       // #3C414A
            p.SubtleBg = Freeze(new SolidColorBrush(Color.FromRgb(49, 53, 61)));         // #31353D
            p.HoverBg = Freeze(new SolidColorBrush(Color.FromRgb(64, 70, 80)));          // #404650
            p.TextPrimary = Freeze(new SolidColorBrush(Color.FromRgb(241, 245, 249)));   // #F1F5F9
            p.TextSecondary = Freeze(new SolidColorBrush(Color.FromRgb(156, 163, 175))); // #9CA3AF
            p.Accent = Freeze(new SolidColorBrush(Color.FromRgb(96, 205, 255)));         // #60CDFF (Win11 Dark Accent)
            p.AccentText = Freeze(new SolidColorBrush(Color.FromRgb(15, 23, 42)));
            p.TrackBg = Freeze(new SolidColorBrush(Color.FromRgb(75, 85, 99)));          // #4B5563
            p.BadgeBg = Freeze(new SolidColorBrush(Color.FromRgb(30, 58, 95)));          // #1E3A5F
            p.BadgeText = Freeze(new SolidColorBrush(Color.FromRgb(147, 197, 253)));     // #93C5FD
            p.WarningBg = Freeze(new SolidColorBrush(Color.FromRgb(69, 47, 16)));
            p.WarningBorder = Freeze(new SolidColorBrush(Color.FromRgb(146, 102, 24)));
            p.WarningText = Freeze(new SolidColorBrush(Color.FromRgb(253, 224, 71)));
            p.BorderColorRaw = Color.FromRgb(75, 85, 99);
            return p;
        }

        private static SolidColorBrush Freeze(SolidColorBrush b)
        {
            b.Freeze();
            return b;
        }
    }

    public static class UiTheme
    {
        public static ThemePalette Resolve(string themeMode)
        {
            if (string.Equals(themeMode, "Dark", StringComparison.OrdinalIgnoreCase))
                return ThemePalette.CreateDark();
            if (string.Equals(themeMode, "System", StringComparison.OrdinalIgnoreCase))
                return IsWindowsAppsLightTheme() ? ThemePalette.CreateLight() : ThemePalette.CreateDark();
            // Default to Light Mode
            return ThemePalette.CreateLight();
        }

        public static bool IsWindowsAppsLightTheme()
        {
            return ReadPersonalizeFlag("AppsUseLightTheme", true);
        }

        public static bool IsWindowsTaskbarLightTheme()
        {
            return ReadPersonalizeFlag("SystemUsesLightTheme", true);
        }

        private static bool ReadPersonalizeFlag(string valueName, bool fallback)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue(valueName);
                        if (val != null) return Convert.ToInt32(val) != 0;
                    }
                }
            }
            catch { }
            return fallback;
        }

        /// <summary>
        /// Applies Windows 11 DWM rounded corners, subtle border color, and light/dark caption mode.
        /// Safely ignored on older Windows builds.
        /// </summary>
        public static void ApplyWindows11WindowChrome(Window window, ThemePalette palette)
        {
            try
            {
                WindowInteropHelper helper = new WindowInteropHelper(window);
                IntPtr hwnd = helper.Handle;
                if (hwnd == IntPtr.Zero) return;

                int roundPref = NativeMethods.DWMWCP_ROUND;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref roundPref, sizeof(int));

                int darkMode = palette.IsDark ? 1 : 0;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

                // COLORREF format: 0x00BBGGRR
                Color c = palette.BorderColorRaw;
                int borderColorRef = (c.B << 16) | (c.G << 8) | c.R;
                NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
            }
            catch { }
        }

        public static Border CreateCard(ThemePalette p, UIElement child, Thickness? padding = null)
        {
            Border b = new Border();
            b.Background = p.CardBg;
            b.BorderBrush = p.CardBorder;
            b.BorderThickness = new Thickness(1);
            b.CornerRadius = new CornerRadius(8);
            b.Padding = padding.HasValue ? padding.Value : new Thickness(12, 10, 12, 10);
            b.Margin = new Thickness(0, 0, 0, 8);
            b.Child = child;
            return b;
        }

        public static Border CreateBadge(string text, Brush bg, Brush fg)
        {
            Border b = new Border();
            b.Background = bg;
            b.CornerRadius = new CornerRadius(4);
            b.Padding = new Thickness(6, 2, 6, 2);
            b.Margin = new Thickness(4, 0, 0, 0);
            b.VerticalAlignment = VerticalAlignment.Center;

            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontSize = 10.5;
            tb.FontWeight = FontWeights.SemiBold;
            tb.Foreground = fg;
            b.Child = tb;
            return b;
        }

        public static Button CreatePillButton(string text, ThemePalette p, bool active)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.FontSize = 11.5;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            btn.Foreground = active ? p.AccentText : p.TextPrimary;
            btn.Background = active ? p.Accent : p.SubtleBg;
            btn.BorderBrush = active ? p.Accent : p.CardBorder;
            btn.BorderThickness = new Thickness(1);
            btn.Padding = new Thickness(9, 4, 9, 4);
            btn.Cursor = System.Windows.Input.Cursors.Hand;
            btn.Template = BuildRoundedButtonTemplate(6, active ? p.Accent : p.HoverBg);
            return btn;
        }

        public static Button CreateIconButton(string text, string tooltip, ThemePalette p)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.ToolTip = tooltip;
            btn.FontSize = 12;
            btn.Foreground = p.TextPrimary;
            btn.Background = p.SubtleBg;
            btn.BorderBrush = p.CardBorder;
            btn.BorderThickness = new Thickness(1);
            btn.Padding = new Thickness(8, 4, 8, 4);
            btn.Cursor = System.Windows.Input.Cursors.Hand;
            btn.Template = BuildRoundedButtonTemplate(6, p.HoverBg);
            return btn;
        }

        public static ControlTemplate BuildRoundedButtonTemplate(double radius, Brush hoverBg)
        {
            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.Name = "bd";
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            tpl.VisualTree = border;

            Trigger hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
            tpl.Triggers.Add(hover);

            Trigger disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45));
            tpl.Triggers.Add(disabled);

            return tpl;
        }

        public static Slider CreateFluentSlider(double min, double max, double value, Brush accentBrush, ThemePalette p)
        {
            Slider s = new Slider();
            s.Minimum = min;
            s.Maximum = max;
            s.Value = Math.Max(min, Math.Min(max, value));
            s.IsSnapToTickEnabled = true;
            s.TickFrequency = 1;
            s.IsMoveToPointEnabled = true;
            s.Height = 24;
            s.VerticalAlignment = VerticalAlignment.Center;
            s.Template = BuildFluentSliderTemplate(accentBrush ?? p.Accent, p.TrackBg, p.CardBg);
            return s;
        }

        private static ControlTemplate BuildFluentSliderTemplate(Brush fillBrush, Brush trackBg, Brush thumbInner)
        {
            string fillHex = BrushToHex(fillBrush, "#0067C0");
            string trackHex = BrushToHex(trackBg, "#CBD5E1");
            string innerHex = BrushToHex(thumbInner, "#FFFFFF");

            string xaml =
                "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>" +
                "<Grid VerticalAlignment='Center'>" +
                "  <Border Height='5' CornerRadius='2.5' Background='" + trackHex + "' VerticalAlignment='Center'/>" +
                "  <Track x:Name='PART_Track'>" +
                "    <Track.DecreaseRepeatButton>" +
                "      <RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>" +
                "        <RepeatButton.Template>" +
                "          <ControlTemplate TargetType='RepeatButton'>" +
                "            <Border Height='5' CornerRadius='2.5' Background='" + fillHex + "' VerticalAlignment='Center'/>" +
                "          </ControlTemplate>" +
                "        </RepeatButton.Template>" +
                "      </RepeatButton>" +
                "    </Track.DecreaseRepeatButton>" +
                "    <Track.IncreaseRepeatButton>" +
                "      <RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>" +
                "        <RepeatButton.Template>" +
                "          <ControlTemplate TargetType='RepeatButton'>" +
                "            <Border Height='5' Background='Transparent' VerticalAlignment='Center'/>" +
                "          </ControlTemplate>" +
                "        </RepeatButton.Template>" +
                "      </RepeatButton>" +
                "    </Track.IncreaseRepeatButton>" +
                "    <Track.Thumb>" +
                "      <Thumb Width='16' Height='16' Cursor='Hand'>" +
                "        <Thumb.Template>" +
                "          <ControlTemplate TargetType='Thumb'>" +
                "            <Border x:Name='outer' CornerRadius='8' Background='" + innerHex + "' BorderBrush='" + fillHex + "' BorderThickness='3.5'/>" +
                "            <ControlTemplate.Triggers>" +
                "              <Trigger Property='IsMouseOver' Value='True'>" +
                "                <Setter TargetName='outer' Property='BorderThickness' Value='4.5'/>" +
                "              </Trigger>" +
                "              <Trigger Property='IsDragging' Value='True'>" +
                "                <Setter TargetName='outer' Property='BorderThickness' Value='5'/>" +
                "              </Trigger>" +
                "            </ControlTemplate.Triggers>" +
                "          </ControlTemplate>" +
                "        </Thumb.Template>" +
                "      </Thumb>" +
                "    </Track.Thumb>" +
                "  </Track>" +
                "</Grid>" +
                "</ControlTemplate>";

            return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
        }

        private static string BrushToHex(Brush b, string fallback)
        {
            SolidColorBrush sb = b as SolidColorBrush;
            if (sb == null) return fallback;
            Color c = sb.Color;
            return string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", c.A, c.R, c.G, c.B);
        }
    }
}
