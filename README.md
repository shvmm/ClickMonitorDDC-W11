# ClickMonitorDDC W11

A modern, zero-dependency, clean-room Windows 11 successor to the abandoned **ClickMonitorDDC 7.2** utility. Compiles to a single standalone 64-bit native `.exe` (~100 KB) with no runtime installs or admin rights required.

## What's Improved & Optimized for Windows 11

| Legacy ClickMonitorDDC 7.2 Issue on W11 | ClickMonitorDDC W11 Optimization |
| :--- | :--- |
| Tray icon fails to refresh, looks blurry, or vanishes on W11 22H2–24H2 | DPI-aware Per-Monitor V2 live numeric tray icon adapting automatically to Windows 11 Light/Dark taskbar (`SystemUsesLightTheme`) + clean GDI handle disposal |
| Brightness stuck at `0` / unresponsive after sleep or updates | Async per-monitor coalescing DDC/CI worker queues with VESA 45 ms I²C pacing, 3× retry backoff, and automatic stale `HPHYSICALMONITOR` recovery |
| Clashes with Windows 11 HDR & 24H2 Auto Color Management (ACM) | Native `DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2` (24H2+) & `SDR_WHITE_LEVEL` detection, clear HDR/ACM badges, and HDR-safe click-through Dim/Warmth overlay |
| Background DDC polling causes gaming micro-stutters | 100% event-driven (`WM_DISPLAYCHANGE`, `GUID_CONSOLE_DISPLAY_STATE`, `SetWinEventHook`) — zero background polling |
| Shows `"Generic PnP Monitor"` for HDMI screens | Uses `QueryDisplayConfig` to display real EDID names, HDMI/DP/eDP connector badges, bit depth, and MCCS capabilities |
| Outdated Win32 popup UI | Native Windows 11 DWM rounded-corner Fluent flyout (**Light Mode default**, with Dark & Follow-Windows options) |

## Features

- **Hardware HDMI / DP / DVI Control (DDC/CI):** Brightness (`0x10`), Contrast (`0x12`), Color Preset (`0x14`), Red/Green/Blue Gains (`0x16`/`0x18`/`0x1A` with automatic `rawMax` scaling & optional auto-switch to User 1), Saturation (`0x8A`), Input Source (`0x60`), Monitor Speaker Volume (`0x62`), and Standby (`0xD6`).
- **NVIDIA Digital Vibrance (NVAPI):** Zero-dependency `nvapi64.dll` GPU saturation slider (`0–100%` with one-click reset to driver default `50%`), saved inside profiles and automatically restored by per-app/game rules. Safe no-op on non-NVIDIA systems.
- **Laptop Internal Panels:** Automatic WMI (`WmiMonitorBrightnessMethods`) support alongside external HDMI monitors.
- **HDR-Safe Software Warmth & Extra Dimming:** Click-through DWM overlay (zero resources when off) works even when HDR or 24H2 ACM blocks GPU gamma ramps.
- **Signature Tray UX:** Live numeric tray icon (optional Brightness/Contrast split) + **scroll wheel directly over the tray icon** (`Scroll` = Brightness, `Ctrl+Scroll` = Contrast, `Shift+Scroll` = All monitors).
- **Profiles, Global Hotkeys & Event-Driven Automation:** Saved profiles (`Day`, `Evening`, `Night`, `Reading`, `Gaming` + custom snapshots), fullscreen-compatible global hotkeys, time-of-day schedules, and per-app auto-profiles with restore on exit.
- **ClickMonitorDDC-Compatible CLI + Single-Instance Named Pipe IPC:** Commands forward instantaneously to the running tray instance.

## Build & Run

```powershell
# Compile with Windows 11's built-in 64-bit C# compiler (no SDK install needed):
.\build.ps1

# Launch the Windows 11 tray app:
.\dist\ClickMonitorDDC-W11.exe

# Run built-in diagnostics & list detected HDMI/DP/internal displays:
.\dist\ClickMonitorDDC-W11.exe --list
.\dist\ClickMonitorDDC-W11.exe --selftest
```

## CLI Examples (ClickMonitorDDC Compatible)

```powershell
# Set brightness to 70% and contrast to 65% on all monitors
.\dist\ClickMonitorDDC-W11.exe b 70 c 65

# Adjust brightness up by 10% on monitor 1 (or by EDID name substring)
.\dist\ClickMonitorDDC-W11.exe m 1 b +10
.\dist\ClickMonitorDDC-W11.exe "LG ULTRAGEAR" b + 10

# Adjust RGB hardware gain, NVIDIA Digital Vibrance & switch input to HDMI 2
.\dist\ClickMonitorDDC-W11.exe r 100 g 95 b 88
.\dist\ClickMonitorDDC-W11.exe dv 75
.\dist\ClickMonitorDDC-W11.exe t dv 50 t dv 80
.\dist\ClickMonitorDDC-W11.exe s HDMI2

# Toggle between Night and Day settings (classic ClickMonitorDDC 't' syntax)
.\dist\ClickMonitorDDC-W11.exe t b 15 c 50 t b 80 c 75

# Apply a saved profile or read/write raw VCP codes
.\dist\ClickMonitorDDC-W11.exe p Night
.\dist\ClickMonitorDDC-W11.exe vcp 0x10 60
```
