# Bluetooth Controller Auto-Reconnect Utility

Standalone Windows 11 utility to automate the **Remove -> Discover -> Pair -> Verify** flow for your Bluetooth joystick controller (`Wireless Controller`, MAC `a6:6e:b6:05:06:07`, `VID_054C` / `PID_09CC`) when Windows hits the `Bluetooth HID Device` **Code 10 (`0xC0000018`)** driver error after toggling Bluetooth OFF/ON.

## Files
- **`ReconnectController.exe`** — One-click console tool (double-click to fix & reconnect).
- **`ControllerAutoReconnectTray.exe`** — Lightweight background system-tray app that watches Bluetooth ON transitions and Code 10 driver errors automatically.
- **`build.ps1`** — Rebuilds both executables using the built-in .NET Framework 4.x `csc.exe` compiler.
- **`reconnect.log`** — Timestamped log file created next to the executables.

## Usage

### 1. One-Click Reconnect (`ReconnectController.exe`)
Double-click `ReconnectController.exe` whenever the controller fails to reconnect.
1. If it is already connected and live, it tells you and waits (`F` to force re-pair, any other key to exit).
2. Otherwise it turns Bluetooth ON (if needed), unpairs the old broken entry, waits for pairing mode, auto-pairs your controller, and verifies live joystick input.
3. When prompted, hold **SHARE + PS** on the controller until the light flashes rapidly.

#### CLI Flags
```text
ReconnectController.exe --check                    Read-only status check
ReconnectController.exe --force                    Force remove & re-pair even if healthy
ReconnectController.exe --cycle-bt                 Force Bluetooth radio OFF -> ON reset after unpair
ReconnectController.exe --mac a6:6e:b6:05:06:07    Override target MAC address
ReconnectController.exe --name "Wireless Controller"  Override target device name
ReconnectController.exe --timeout 60               Scan timeout in seconds (default 60)
```

> Both tools automatically reset the Bluetooth radio (`OFF -> 2s -> ON`) whenever a **Code 10 (`0xC0000018`)** `Bluetooth HID Device` error is detected before or after pairing, clearing the stuck `HidBth`/`BTHPORT` state after reboot. A cross-process lock prevents CLI and Tray from colliding.

### 2. Background Auto-Watch (`ControllerAutoReconnectTray.exe`)
Launch `ControllerAutoReconnectTray.exe` to keep it running in the Windows system tray:
- **Green icon:** Controller connected & live.
- **Yellow icon:** Clearing old pairing / resetting Bluetooth / waiting for **SHARE + PS**.
- **Red icon:** Driver error (Code 10) or scan failed (auto-paused to prevent loops).
- **Gray icon:** Bluetooth off or controller not paired / standby.

Right-click the tray icon to:
- **Reconnect Now** (or double-click the tray icon; automatically cycles Bluetooth if Code 10 is detected)
- **Full BT Reset + Reconnect** (always cycles Bluetooth `OFF -> ON` after unpairing before scanning)
- **Cancel Scan**
- **Auto-Watch on Bluetooth ON / Driver Error** (enabled by default; pauses automatically after a failed attempt to avoid retry loops until you click Reconnect Now or toggle Bluetooth)
- **Run at Windows Startup** (adds/removes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\ControllerAutoReconnectTray`)
- **Open Log**
- **Exit**

## Rebuild
```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
