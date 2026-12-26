using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Devices.Radios;

namespace BtControllerReconnect
{
    internal class ControllerAutoReconnectTray : ApplicationContext
    {
        private const string MutexName = @"Global\BtControllerAutoReconnectTray_v1";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "ControllerAutoReconnectTray";

        private readonly string _targetMac = ControllerBluetoothCore.DefaultMac;
        private readonly string _targetName = ControllerBluetoothCore.DefaultName;

        private NotifyIcon _notifyIcon;
        private ToolStripMenuItem _statusItem;
        private ToolStripMenuItem _reconnectItem;
        private ToolStripMenuItem _cancelItem;
        private ToolStripMenuItem _autoWatchItem;
        private ToolStripMenuItem _startupItem;
        private System.Windows.Forms.Timer _pollTimer;

        private Icon _iconConnected;
        private Icon _iconScanning;
        private Icon _iconError;
        private Icon _iconOff;

        private Radio _btRadio;
        private RadioState _lastRadioState = RadioState.Unknown;
        private bool _autoWatchEnabled = true;
        private bool _autoPausedAfterFailure;
        private DateTime _suppressRadioEventsUntil = DateTime.MinValue;
        private DateTime _startupGraceUntil = DateTime.UtcNow.AddSeconds(5);
        private int _isReconnectingFlag;
        private int _isPollingFlag;
        private CancellationTokenSource _activeCts;
        private readonly SynchronizationContext _uiContext;

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        [STAThread]
        private static int Main(string[] args)
        {
            bool selfTest = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    selfTest = true;
                }
            }

            if (selfTest)
            {
                return RunSelfTest();
            }

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new ControllerAutoReconnectTray());
                return 0;
            }
        }

        private static int RunSelfTest()
        {
            try
            {
                ControllerBluetoothCore.WriteLog("=== Tray Self-Test Start ===");
                ControllerStatus st = ControllerBluetoothCore.CheckStatusAsync(
                    ControllerBluetoothCore.DefaultMac,
                    ControllerBluetoothCore.DefaultName).GetAwaiter().GetResult();

                ControllerBluetoothCore.WriteLog(string.Format(
                    "Self-Test Status: Radio={0}, EndpointFound={1}, IsPaired={2}, HidPresent={3}, HidCode={4}, JoystickLive={5}",
                    st.BluetoothRadioState, st.EndpointFound, st.IsPaired, st.HidDevicePresent, st.HidErrorCode, st.JoystickLive));

                using (Icon i1 = CreateStatusIcon(Color.FromArgb(46, 204, 113)))
                using (Icon i2 = CreateStatusIcon(Color.FromArgb(241, 196, 15)))
                using (Icon i3 = CreateStatusIcon(Color.FromArgb(231, 76, 60)))
                using (Icon i4 = CreateStatusIcon(Color.FromArgb(149, 165, 166)))
                {
                    if (i1 == null || i2 == null || i3 == null || i4 == null)
                    {
                        throw new InvalidOperationException("Failed to create tray status icons.");
                    }
                }

                bool startup = IsStartupEnabled();
                ControllerBluetoothCore.WriteLog("Self-Test Startup Registry Read: " + startup.ToString());
                ControllerBluetoothCore.WriteLog("=== Tray Self-Test PASS ===");
                return 0;
            }
            catch (Exception ex)
            {
                ControllerBluetoothCore.WriteLog("Tray Self-Test FAIL: " + ex.ToString());
                return 1;
            }
        }

        private static Icon CreateStatusIcon(Color fillColor)
        {
            using (Bitmap bmp = new Bitmap(16, 16))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    using (Brush bg = new SolidBrush(fillColor))
                    {
                        g.FillEllipse(bg, 1, 1, 13, 13);
                    }
                    using (Pen border = new Pen(Color.FromArgb(200, 30, 30, 30), 1.2f))
                    {
                        g.DrawEllipse(border, 1, 1, 13, 13);
                    }
                    using (Brush pad = new SolidBrush(Color.White))
                    {
                        g.FillRectangle(pad, 4, 6, 8, 4);
                        g.FillEllipse(pad, 3, 7, 3, 4);
                        g.FillEllipse(pad, 10, 7, 3, 4);
                    }
                }
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    Icon clone = (Icon)Icon.FromHandle(hIcon).Clone();
                    return clone;
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private static bool IsStartupEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object val = key.GetValue(RunValueName);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        private static void SetStartupEnabled(bool enable)
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
            {
                if (key == null)
                {
                    return;
                }
                if (enable)
                {
                    string exePath = Application.ExecutablePath;
                    key.SetValue(RunValueName, "\"" + exePath + "\"");
                }
                else
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
        }

        public ControllerAutoReconnectTray()
        {
            _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            _iconConnected = CreateStatusIcon(Color.FromArgb(46, 204, 113));
            _iconScanning = CreateStatusIcon(Color.FromArgb(241, 196, 15));
            _iconError = CreateStatusIcon(Color.FromArgb(231, 76, 60));
            _iconOff = CreateStatusIcon(Color.FromArgb(149, 165, 166));

            ContextMenuStrip menu = new ContextMenuStrip();

            _statusItem = new ToolStripMenuItem("Status: Checking...");
            _statusItem.Enabled = false;
            menu.Items.Add(_statusItem);

            menu.Items.Add(new ToolStripSeparator());

            _reconnectItem = new ToolStripMenuItem("Reconnect Now");
            _reconnectItem.Click += delegate(object sender, EventArgs e)
            {
                StartReconnect("Manual Reconnect Now", true, false, true);
            };
            menu.Items.Add(_reconnectItem);

            ToolStripMenuItem fullResetItem = new ToolStripMenuItem("Full BT Reset + Reconnect");
            fullResetItem.Click += delegate(object sender, EventArgs e)
            {
                StartReconnect("Manual Full BT Reset", true, true, true);
            };
            menu.Items.Add(fullResetItem);

            _cancelItem = new ToolStripMenuItem("Cancel Scan");
            _cancelItem.Enabled = false;
            _cancelItem.Click += delegate(object sender, EventArgs e)
            {
                CancelActiveScan();
            };
            menu.Items.Add(_cancelItem);

            menu.Items.Add(new ToolStripSeparator());

            _autoWatchItem = new ToolStripMenuItem("Auto-Watch on Bluetooth ON / Driver Error");
            _autoWatchItem.Checked = true;
            _autoWatchItem.CheckOnClick = true;
            _autoWatchItem.CheckedChanged += delegate(object sender, EventArgs e)
            {
                _autoWatchEnabled = _autoWatchItem.Checked;
                ControllerBluetoothCore.WriteLog("Auto-Watch toggled: " + _autoWatchEnabled.ToString());
            };
            menu.Items.Add(_autoWatchItem);

            _startupItem = new ToolStripMenuItem("Run at Windows Startup");
            _startupItem.Checked = IsStartupEnabled();
            _startupItem.CheckOnClick = true;
            _startupItem.CheckedChanged += delegate(object sender, EventArgs e)
            {
                try
                {
                    SetStartupEnabled(_startupItem.Checked);
                    ControllerBluetoothCore.WriteLog("Startup setting changed: " + _startupItem.Checked.ToString());
                }
                catch (Exception ex)
                {
                    ControllerBluetoothCore.WriteLog("Failed to update startup registry: " + ex.Message);
                }
            };
            menu.Items.Add(_startupItem);

            menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem openLogItem = new ToolStripMenuItem("Open Log");
            openLogItem.Click += delegate(object sender, EventArgs e)
            {
                try
                {
                    string logPath = ControllerBluetoothCore.GetLogFilePath();
                    if (!System.IO.File.Exists(logPath))
                    {
                        ControllerBluetoothCore.WriteLog("Log opened.");
                    }
                    Process.Start("notepad.exe", "\"" + logPath + "\"");
                }
                catch (Exception ex)
                {
                    ControllerBluetoothCore.WriteLog("Failed to open log: " + ex.Message);
                }
            };
            menu.Items.Add(openLogItem);

            ToolStripMenuItem exitItem = new ToolStripMenuItem("Exit");
            exitItem.Click += delegate(object sender, EventArgs e)
            {
                ExitApplication();
            };
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon();
            _notifyIcon.Icon = _iconOff;
            _notifyIcon.Text = "BT Controller Auto-Reconnect";
            _notifyIcon.ContextMenuStrip = menu;
            _notifyIcon.Visible = true;
            _notifyIcon.DoubleClick += delegate(object sender, EventArgs e)
            {
                StartReconnect("Tray Double-Click", true, false, true);
            };

            ControllerBluetoothCore.WriteLog("ControllerAutoReconnectTray started.");

            _pollTimer = new System.Windows.Forms.Timer();
            _pollTimer.Interval = 3000;
            _pollTimer.Tick += delegate(object sender, EventArgs e)
            {
                PollStatusAsync();
            };
            _pollTimer.Start();

            InitRadioSubscriptionAsync();
            PollStatusAsync();
        }

        private async void InitRadioSubscriptionAsync()
        {
            try
            {
                Radio bt = await ControllerBluetoothCore.GetBluetoothRadioAsync().ConfigureAwait(false);
                if (bt != null)
                {
                    _btRadio = bt;
                    _lastRadioState = bt.State;
                    _btRadio.StateChanged += OnRadioStateChanged;
                    ControllerBluetoothCore.WriteLog("Subscribed to Bluetooth Radio.StateChanged. Initial state: " + bt.State.ToString());
                }
            }
            catch (Exception ex)
            {
                ControllerBluetoothCore.WriteLog("Radio subscription error: " + ex.Message);
            }
        }

        private void OnRadioStateChanged(Radio sender, object args)
        {
            RadioState newState = sender.State;
            RadioState prevState = _lastRadioState;
            _lastRadioState = newState;

            ControllerBluetoothCore.WriteLog(string.Format("Bluetooth Radio.StateChanged: {0} -> {1}", prevState, newState));

            _uiContext.Post(delegate(object state)
            {
                HandleRadioTransition(prevState, newState);
            }, null);
        }

        private async void HandleRadioTransition(RadioState prevState, RadioState newState)
        {
            if (newState == RadioState.Off)
            {
                UpdateUiState("Bluetooth Off", _iconOff, false);
                return;
            }

            if (prevState != RadioState.On && newState == RadioState.On && _autoWatchEnabled)
            {
                if (DateTime.UtcNow < _suppressRadioEventsUntil)
                {
                    ControllerBluetoothCore.WriteLog("Ignoring Radio.StateChanged Off->On (self-triggered BT cycle).");
                    return;
                }

                if (Volatile.Read(ref _isReconnectingFlag) == 1 || ControllerBluetoothCore.IsOperationLockHeld())
                {
                    return;
                }

                // Manual user BT Off->On clears any prior auto-pause.
                _autoPausedAfterFailure = false;

                // Wait 2.5s so Windows finishes enumerating and hits Code 10 if it is going to fail.
                await Task.Delay(2500).ConfigureAwait(false);

                if (DateTime.UtcNow < _suppressRadioEventsUntil)
                {
                    return;
                }

                ControllerStatus st = await ControllerBluetoothCore.CheckStatusAsync(_targetMac, _targetName).ConfigureAwait(false);
                if (st.IsHealthy)
                {
                    ControllerBluetoothCore.WriteLog("Bluetooth turned ON and controller is healthy. No action needed.");
                    UpdateUiState("Connected & Ready", _iconConnected, false);
                    return;
                }

                if (st.BluetoothRadioState == RadioState.On && st.IsPaired)
                {
                    StartReconnect("Bluetooth turned ON", false, false, false);
                }
            }
        }

        private async void PollStatusAsync()
        {
            if (Interlocked.CompareExchange(ref _isPollingFlag, 1, 0) != 0)
            {
                return;
            }

            try
            {
                if (Volatile.Read(ref _isReconnectingFlag) == 1)
                {
                    return;
                }

                if (ControllerBluetoothCore.IsOperationLockHeld())
                {
                    UpdateUiState("CLI Reconnect Running...", _iconScanning, false);
                    return;
                }

                ControllerStatus st = await ControllerBluetoothCore.CheckStatusAsync(_targetMac, _targetName).ConfigureAwait(false);
                RadioState currentState = st.BluetoothRadioState;
                RadioState prevState = _lastRadioState;
                _lastRadioState = currentState;

                if (currentState != RadioState.On)
                {
                    UpdateUiState("Bluetooth Off", _iconOff, false);
                    return;
                }

                if (st.IsHealthy)
                {
                    _autoPausedAfterFailure = false;
                    UpdateUiState("Connected & Ready", _iconConnected, false);
                    return;
                }

                if (DateTime.UtcNow < _startupGraceUntil)
                {
                    UpdateUiState("Starting up...", _iconOff, false);
                    return;
                }

                if (_autoWatchEnabled &&
                    DateTime.UtcNow >= _suppressRadioEventsUntil &&
                    prevState != RadioState.Unknown &&
                    prevState != RadioState.On &&
                    currentState == RadioState.On)
                {
                    _autoPausedAfterFailure = false;
                    await Task.Delay(2500).ConfigureAwait(false);
                    if (DateTime.UtcNow < _suppressRadioEventsUntil || ControllerBluetoothCore.IsOperationLockHeld())
                    {
                        return;
                    }
                    ControllerStatus recheck = await ControllerBluetoothCore.CheckStatusAsync(_targetMac, _targetName).ConfigureAwait(false);
                    if (recheck.IsHealthy)
                    {
                        UpdateUiState("Connected & Ready", _iconConnected, false);
                        return;
                    }
                    if (recheck.BluetoothRadioState == RadioState.On && recheck.IsPaired)
                    {
                        StartReconnect("Bluetooth turned ON", false, false, false);
                        return;
                    }
                }

                if (st.HidDevicePresent && st.HidErrorCode != 0 && st.IsPaired)
                {
                    if (_autoWatchEnabled && !_autoPausedAfterFailure)
                    {
                        UpdateUiState(string.Format("Driver Error (Code {0})", st.HidErrorCode), _iconError, false);
                        StartReconnect(string.Format("Bluetooth HID Driver Error (Code {0})", st.HidErrorCode), false, true, false);
                    }
                    else
                    {
                        UpdateUiState("Driver Error (Click Reconnect Now)", _iconError, false);
                    }
                    return;
                }

                if (st.IsPaired)
                {
                    UpdateUiState("Paired (Controller Off / Standby)", _iconOff, false);
                }
                else
                {
                    UpdateUiState("Idle (Not Paired)", _iconOff, false);
                }
            }
            catch (Exception ex)
            {
                ControllerBluetoothCore.WriteLog("Poll error: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _isPollingFlag, 0);
            }
        }

        private void CancelActiveScan()
        {
            CancellationTokenSource cts = _activeCts;
            if (cts != null && !cts.IsCancellationRequested)
            {
                try
                {
                    cts.Cancel();
                    ControllerBluetoothCore.WriteLog("Scan cancel requested by user.");
                }
                catch
                {
                }
            }
        }

        private async void StartReconnect(string reason, bool forceCancelExisting, bool forceRadioCycle, bool isManual)
        {
            if (isManual)
            {
                _autoPausedAfterFailure = false;
            }

            if (forceCancelExisting && Volatile.Read(ref _isReconnectingFlag) == 1)
            {
                CancelActiveScan();
                int waitLoops = 0;
                while (Volatile.Read(ref _isReconnectingFlag) == 1 && waitLoops < 30)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                    waitLoops++;
                }
            }

            if (Interlocked.CompareExchange(ref _isReconnectingFlag, 1, 0) != 0)
            {
                return;
            }

            Mutex opMutex;
            if (!ControllerBluetoothCore.TryAcquireOperationLock(out opMutex))
            {
                Interlocked.Exchange(ref _isReconnectingFlag, 0);
                ControllerBluetoothCore.WriteLog("Skipped StartReconnect because another reconnect operation holds the lock.");
                if (isManual)
                {
                    ShowBalloon("BT Controller Auto-Reconnect", "Another reconnect (CLI) is already running.", ToolTipIcon.Info);
                }
                return;
            }

            CancellationTokenSource cts = new CancellationTokenSource();
            _activeCts = cts;

            try
            {
                ControllerBluetoothCore.WriteLog("Auto-Reconnect triggered. Reason: " + reason);
                UpdateUiState("Clearing old pairing...", _iconScanning, true);

                bool ok = await ControllerBluetoothCore.ReconnectFlowAsync(
                    _targetMac,
                    _targetName,
                    90,
                    forceRadioCycle,
                    cts.Token,
                    null,
                    delegate()
                    {
                        _suppressRadioEventsUntil = DateTime.UtcNow.AddSeconds(15);
                        UpdateUiState("Resetting Bluetooth radio...", _iconScanning, true);
                        ShowBalloon(
                            "BT Controller Auto-Reconnect",
                            "Resetting Bluetooth to clear driver error (Code 10)...",
                            ToolTipIcon.Info);
                    },
                    delegate()
                    {
                        UpdateUiState("Waiting for SHARE + PS...", _iconScanning, true);
                        ShowBalloon(
                            "BT Controller Auto-Reconnect",
                            "Ready to pair! Hold SHARE + PS on your controller to auto-connect.",
                            ToolTipIcon.Info);
                    }).ConfigureAwait(false);

                if (ok)
                {
                    _autoPausedAfterFailure = false;
                    UpdateUiState("Connected & Ready", _iconConnected, false);
                    ShowBalloon(
                        "BT Controller Auto-Reconnect",
                        "Wireless Controller Connected & Ready!",
                        ToolTipIcon.Info);
                }
                else
                {
                    _autoPausedAfterFailure = true;
                    UpdateUiState("Driver Error (Click Reconnect Now)", _iconError, false);
                    ShowBalloon(
                        "BT Controller Auto-Reconnect",
                        "Could not auto-connect (paused to prevent loop). Hold SHARE + PS and click 'Reconnect Now'.",
                        ToolTipIcon.Warning);
                }
            }
            catch (OperationCanceledException)
            {
                _autoPausedAfterFailure = true;
                UpdateUiState("Scan Cancelled", _iconOff, false);
            }
            catch (Exception ex)
            {
                _autoPausedAfterFailure = true;
                ControllerBluetoothCore.WriteLog("StartReconnect error: " + ex.Message);
                UpdateUiState("Error (Click Reconnect Now)", _iconError, false);
            }
            finally
            {
                if (_activeCts == cts)
                {
                    _activeCts = null;
                }
                cts.Dispose();
                ControllerBluetoothCore.ReleaseOperationLock(opMutex);
                Interlocked.Exchange(ref _isReconnectingFlag, 0);
            }
        }

        private void UpdateUiState(string statusText, Icon icon, bool isScanning)
        {
            _uiContext.Post(delegate(object state)
            {
                if (_notifyIcon == null)
                {
                    return;
                }
                _statusItem.Text = "Status: " + statusText;
                _cancelItem.Enabled = isScanning;
                _notifyIcon.Icon = icon;
                string tooltip = "BT Controller: " + statusText;
                if (tooltip.Length > 63)
                {
                    tooltip = tooltip.Substring(0, 63);
                }
                _notifyIcon.Text = tooltip;
            }, null);
        }

        private void ShowBalloon(string title, string text, ToolTipIcon icon)
        {
            _uiContext.Post(delegate(object state)
            {
                if (_notifyIcon != null)
                {
                    _notifyIcon.ShowBalloonTip(5000, title, text, icon);
                }
            }, null);
        }

        private void ExitApplication()
        {
            ControllerBluetoothCore.WriteLog("ControllerAutoReconnectTray exiting.");
            CancelActiveScan();

            if (_pollTimer != null)
            {
                _pollTimer.Stop();
                _pollTimer.Dispose();
                _pollTimer = null;
            }
            if (_btRadio != null)
            {
                try
                {
                    _btRadio.StateChanged -= OnRadioStateChanged;
                }
                catch
                {
                }
                _btRadio = null;
            }
            if (_notifyIcon != null)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }
            if (_iconConnected != null) { _iconConnected.Dispose(); _iconConnected = null; }
            if (_iconScanning != null) { _iconScanning.Dispose(); _iconScanning = null; }
            if (_iconError != null) { _iconError.Dispose(); _iconError = null; }
            if (_iconOff != null) { _iconOff.Dispose(); _iconOff = null; }

            ExitThread();
        }
    }
}
