using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Foundation;

namespace BtControllerReconnect
{
    public enum WaitReadyOutcome
    {
        Ready,
        Code10Error,
        TimedOut,
        Cancelled
    }

    public class ControllerStatus
    {
        public bool BluetoothRadioFound { get; set; }
        public RadioState BluetoothRadioState { get; set; }
        public bool EndpointFound { get; set; }
        public string EndpointId { get; set; }
        public string EndpointName { get; set; }
        public string LocalRadioMac { get; set; }
        public bool IsPaired { get; set; }
        public bool CanPair { get; set; }
        public bool BtConnected { get; set; }
        public bool HidDevicePresent { get; set; }
        public int HidErrorCode { get; set; }
        public string HidStatusText { get; set; }
        public bool JoystickLive { get; set; }
        public uint JoystickId { get; set; }
        public string JoystickName { get; set; }
        public ushort JoystickVid { get; set; }
        public ushort JoystickPid { get; set; }
        public uint JoystickAxes { get; set; }
        public uint JoystickButtons { get; set; }

        public ControllerStatus()
        {
            BluetoothRadioState = RadioState.Unknown;
            EndpointId = string.Empty;
            EndpointName = string.Empty;
            LocalRadioMac = string.Empty;
            HidErrorCode = -1;
            HidStatusText = "Not Found";
            JoystickName = string.Empty;
        }

        public bool IsHealthy
        {
            get
            {
                return BluetoothRadioState == RadioState.On && HidDevicePresent && HidErrorCode == 0 && JoystickLive;
            }
        }
    }

    public static class ControllerBluetoothCore
    {
        public const string DefaultMac = "a6:6e:b6:05:06:07";
        public const string DefaultName = "Wireless Controller";
        public const string ClassicBluetoothProtocolAqs = "System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"";
        public const string ReconnectOpMutexName = @"Global\BtControllerReconnectOp_v1";
        public const int MaxLogBytes = 512 * 1024;
        private const uint ERROR_SUCCESS = 0;
        private const uint ERROR_NOT_FOUND = 1168;
        private const uint JOY_RETURNALL = 255;

        private static readonly object LogLock = new object();

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_ADDRESS
        {
            public ulong ullLong;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public uint dwSize;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_RADIO_INFO
        {
            public uint dwSize;
            public ulong address;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
            public uint ulClassofDevice;
            public ushort lmpSubversion;
            public ushort manufacturer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public uint dwSize;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fReturnAuthenticated;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fReturnRemembered;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fReturnUnknown;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fReturnConnected;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEMTIME
        {
            public ushort wYear;
            public ushort wMonth;
            public ushort wDayOfWeek;
            public ushort wDay;
            public ushort wHour;
            public ushort wMinute;
            public ushort wSecond;
            public ushort wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BLUETOOTH_DEVICE_INFO
        {
            public uint dwSize;
            public ulong Address;
            public uint ulClassofDevice;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fConnected;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fRemembered;
            [MarshalAs(UnmanagedType.Bool)]
            public bool fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS pbtfrp, out IntPtr phRadio);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern uint BluetoothGetRadioInfo(IntPtr hRadio, ref BLUETOOTH_RADIO_INFO pRadioInfo);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("BluetoothAPIs.dll", SetLastError = true)]
        private static extern uint BluetoothRemoveDevice(ref BLUETOOTH_ADDRESS pAddress);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct JOYCAPS
        {
            public ushort wMid;
            public ushort wPid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint wXmin;
            public uint wXmax;
            public uint wYmin;
            public uint wYmax;
            public uint wZmin;
            public uint wZmax;
            public uint wNumButtons;
            public uint wPeriodMin;
            public uint wPeriodMax;
            public uint wRmin;
            public uint wRmax;
            public uint wUmin;
            public uint wUmax;
            public uint wVmin;
            public uint wVmax;
            public uint wCaps;
            public uint wMaxAxes;
            public uint wNumAxes;
            public uint wMaxButtons;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szRegKey;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szOEMVxD;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOYINFOEX
        {
            public uint dwSize;
            public uint dwFlags;
            public uint dwXpos;
            public uint dwYpos;
            public uint dwZpos;
            public uint dwRpos;
            public uint dwUpos;
            public uint dwVpos;
            public uint dwButtons;
            public uint dwButtonNumber;
            public uint dwPOV;
            public uint dwReserved1;
            public uint dwReserved2;
        }

        [DllImport("winmm.dll")]
        private static extern uint joyGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Auto)]
        private static extern uint joyGetDevCaps(uint uJoyID, ref JOYCAPS pjc, uint cbjc);

        [DllImport("winmm.dll")]
        private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

        public static string GetLogFilePath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(baseDir, "reconnect.log");
        }

        public static void WriteLog(string message)
        {
            try
            {
                string logPath = GetLogFilePath();
                string line = string.Format("[{0}] {1}{2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"), message, Environment.NewLine);
                lock (LogLock)
                {
                    if (File.Exists(logPath))
                    {
                        FileInfo fi = new FileInfo(logPath);
                        if (fi.Length > MaxLogBytes)
                        {
                            string existing = File.ReadAllText(logPath);
                            int keepLen = Math.Min(existing.Length, MaxLogBytes / 2);
                            string truncated = existing.Substring(existing.Length - keepLen);
                            int firstNl = truncated.IndexOf('\n');
                            if (firstNl >= 0 && firstNl + 1 < truncated.Length)
                            {
                                truncated = truncated.Substring(firstNl + 1);
                            }
                            File.WriteAllText(logPath, "--- Log truncated ---" + Environment.NewLine + truncated);
                        }
                    }
                    File.AppendAllText(logPath, line);
                }
            }
            catch
            {
            }
        }

        public static string NormalizeMacNoColons(string mac)
        {
            if (string.IsNullOrEmpty(mac))
            {
                return string.Empty;
            }
            return mac.Replace(":", string.Empty).Replace("-", string.Empty).Trim().ToLowerInvariant();
        }

        public static string FormatMacWithColons(string mac)
        {
            string clean = NormalizeMacNoColons(mac);
            if (clean.Length != 12)
            {
                return mac;
            }
            return string.Format("{0}:{1}:{2}:{3}:{4}:{5}",
                clean.Substring(0, 2),
                clean.Substring(2, 2),
                clean.Substring(4, 2),
                clean.Substring(6, 2),
                clean.Substring(8, 2),
                clean.Substring(10, 2));
        }

        public static ulong MacToUlong(string mac)
        {
            string clean = NormalizeMacNoColons(mac);
            if (clean.Length != 12)
            {
                return 0;
            }
            ulong value;
            if (ulong.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            {
                return value;
            }
            return 0;
        }

        public static bool IsTargetMatch(DeviceInformation dev, string targetMac, string targetName)
        {
            if (dev == null)
            {
                return false;
            }
            string cleanTargetMac = NormalizeMacNoColons(targetMac);
            if (!string.IsNullOrEmpty(cleanTargetMac))
            {
                if (!string.IsNullOrEmpty(dev.Id) && NormalizeMacNoColons(dev.Id).Contains(cleanTargetMac))
                {
                    return true;
                }
                if (dev.Properties != null && dev.Properties.ContainsKey("System.Devices.Aep.DeviceAddress"))
                {
                    object addrObj = dev.Properties["System.Devices.Aep.DeviceAddress"];
                    if (addrObj != null)
                    {
                        string addrClean = NormalizeMacNoColons(addrObj.ToString());
                        if (addrClean == cleanTargetMac)
                        {
                            return true;
                        }
                    }
                }
            }
            if (!string.IsNullOrEmpty(targetName) && !string.IsNullOrEmpty(dev.Name))
            {
                if (string.Equals(dev.Name.Trim(), targetName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public static Task<T> WinRtToTask<T>(IAsyncOperation<T> op)
        {
            return WinRtToTask<T>(op, 15000);
        }

        public static Task<T> WinRtToTask<T>(IAsyncOperation<T> op, int timeoutMs)
        {
            return Task.Run(delegate()
            {
                DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs > 0 ? timeoutMs : 15000);
                try
                {
                    while (op.Status == AsyncStatus.Started)
                    {
                        if (DateTime.UtcNow >= deadline)
                        {
                            try
                            {
                                op.Cancel();
                            }
                            catch
                            {
                            }
                            throw new TimeoutException(string.Format("WinRT async operation timed out after {0} ms.", timeoutMs));
                        }
                        Thread.Sleep(20);
                    }
                    AsyncStatus st = op.Status;
                    if (st == AsyncStatus.Completed)
                    {
                        return op.GetResults();
                    }
                    if (st == AsyncStatus.Canceled)
                    {
                        throw new OperationCanceledException();
                    }
                    Exception err = op.ErrorCode;
                    throw err ?? new Exception("WinRT async operation failed with status " + st.ToString());
                }
                finally
                {
                    try
                    {
                        op.Close();
                    }
                    catch
                    {
                    }
                }
            });
        }

        public static string GetLocalBluetoothMac()
        {
            BLUETOOTH_FIND_RADIO_PARAMS frp = new BLUETOOTH_FIND_RADIO_PARAMS();
            frp.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_FIND_RADIO_PARAMS));
            IntPtr hRadio = IntPtr.Zero;
            IntPtr hFind = BluetoothFindFirstRadio(ref frp, out hRadio);
            if (hFind == IntPtr.Zero)
            {
                return string.Empty;
            }
            try
            {
                if (hRadio != IntPtr.Zero)
                {
                    try
                    {
                        BLUETOOTH_RADIO_INFO rInfo = new BLUETOOTH_RADIO_INFO();
                        rInfo.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_RADIO_INFO));
                        uint res = BluetoothGetRadioInfo(hRadio, ref rInfo);
                        if (res == ERROR_SUCCESS && rInfo.address != 0)
                        {
                            string hex = rInfo.address.ToString("x12", CultureInfo.InvariantCulture);
                            return FormatMacWithColons(hex);
                        }
                    }
                    finally
                    {
                        CloseHandle(hRadio);
                    }
                }
            }
            finally
            {
                BluetoothFindRadioClose(hFind);
            }
            return string.Empty;
        }

        public static void QueryBluetoothDeviceWin32(string targetMac, string targetName, ControllerStatus status)
        {
            string localMac = GetLocalBluetoothMac();
            status.LocalRadioMac = localMac;

            string cleanTargetMac = NormalizeMacNoColons(targetMac);
            ulong targetMacVal = MacToUlong(targetMac);

            BLUETOOTH_DEVICE_SEARCH_PARAMS sp = new BLUETOOTH_DEVICE_SEARCH_PARAMS();
            sp.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS));
            sp.fReturnAuthenticated = true;
            sp.fReturnRemembered = true;
            sp.fReturnUnknown = false;
            sp.fReturnConnected = true;
            sp.fIssueInquiry = false;
            sp.cTimeoutMultiplier = 0;
            sp.hRadio = IntPtr.Zero;

            BLUETOOTH_DEVICE_INFO info = new BLUETOOTH_DEVICE_INFO();
            info.dwSize = (uint)Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO));

            IntPtr hFind = BluetoothFindFirstDevice(ref sp, ref info);
            if (hFind == IntPtr.Zero)
            {
                return;
            }

            try
            {
                do
                {
                    bool macMatch = (targetMacVal != 0 && info.Address == targetMacVal);
                    bool nameMatch = !string.IsNullOrEmpty(targetName) &&
                                     !string.IsNullOrEmpty(info.szName) &&
                                     string.Equals(info.szName.Trim(), targetName.Trim(), StringComparison.OrdinalIgnoreCase);

                    if (macMatch || nameMatch)
                    {
                        string matchedMac = FormatMacWithColons(info.Address.ToString("x12", CultureInfo.InvariantCulture));
                        status.EndpointFound = true;
                        status.EndpointName = info.szName ?? string.Empty;
                        status.IsPaired = info.fAuthenticated || info.fRemembered;
                        status.BtConnected = info.fConnected;
                        status.CanPair = !status.IsPaired;
                        if (!string.IsNullOrEmpty(localMac))
                        {
                            status.EndpointId = string.Format("Bluetooth#Bluetooth{0}-{1}", localMac, matchedMac);
                        }
                        else if (!string.IsNullOrEmpty(cleanTargetMac))
                        {
                            status.EndpointId = matchedMac;
                        }
                        break;
                    }
                }
                while (BluetoothFindNextDevice(hFind, ref info));
            }
            finally
            {
                BluetoothFindDeviceClose(hFind);
            }
        }

        public static async Task<Radio> GetBluetoothRadioAsync()
        {
            IReadOnlyList<Radio> radios = await WinRtToTask(Radio.GetRadiosAsync()).ConfigureAwait(false);
            foreach (Radio r in radios)
            {
                if (r.Kind == RadioKind.Bluetooth)
                {
                    return r;
                }
            }
            return null;
        }

        private static List<string> GetRequestedAepProperties()
        {
            List<string> props = new List<string>();
            props.Add("System.Devices.Aep.DeviceAddress");
            props.Add("System.Devices.Aep.IsPaired");
            props.Add("System.Devices.Aep.CanPair");
            props.Add("System.Devices.Aep.IsConnected");
            props.Add("System.Devices.Aep.IsPresent");
            return props;
        }

        public static async Task<ControllerStatus> CheckStatusAsync(string targetMac, string targetName)
        {
            ControllerStatus status = new ControllerStatus();

            try
            {
                Radio btRadio = await GetBluetoothRadioAsync().ConfigureAwait(false);
                if (btRadio != null)
                {
                    status.BluetoothRadioFound = true;
                    status.BluetoothRadioState = btRadio.State;
                }
            }
            catch (Exception ex)
            {
                WriteLog("Error checking Bluetooth radio: " + ex.Message);
            }

            try
            {
                QueryBluetoothDeviceWin32(targetMac, targetName, status);
            }
            catch (Exception ex)
            {
                WriteLog("Error querying Win32 Bluetooth device info: " + ex.Message);
            }

            QueryHidPnpStatus(targetMac, status);
            QueryJoystickStatus(status);

            return status;
        }

        public static void QueryHidPnpStatus(string targetMac, ControllerStatus status)
        {
            string cleanMac = NormalizeMacNoColons(targetMac).ToUpperInvariant();
            if (string.IsNullOrEmpty(cleanMac))
            {
                return;
            }

            try
            {
                string query = string.Format(
                    "SELECT DeviceID, ConfigManagerErrorCode, Status FROM Win32_PnPEntity WHERE DeviceID LIKE '%00001124%' AND DeviceID LIKE '%{0}%'",
                    cleanMac);
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query))
                {
                    using (ManagementObjectCollection results = searcher.Get())
                    {
                        foreach (ManagementObject obj in results)
                        {
                            status.HidDevicePresent = true;
                            object codeObj = obj["ConfigManagerErrorCode"];
                            if (codeObj != null)
                            {
                                status.HidErrorCode = Convert.ToInt32(codeObj, CultureInfo.InvariantCulture);
                            }
                            else
                            {
                                status.HidErrorCode = -1;
                            }
                            object stObj = obj["Status"];
                            status.HidStatusText = stObj != null ? stObj.ToString() : "Unknown";
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog("Error querying WMI Win32_PnPEntity: " + ex.Message);
            }
        }

        public static void QueryJoystickStatus(ControllerStatus status)
        {
            try
            {
                uint numDevs = joyGetNumDevs();
                JOYINFOEX info = new JOYINFOEX();
                uint infoSize = (uint)Marshal.SizeOf(typeof(JOYINFOEX));
                uint capsSize = (uint)Marshal.SizeOf(typeof(JOYCAPS));

                bool foundAny = false;
                for (uint i = 0; i < numDevs; i++)
                {
                    info.dwSize = infoSize;
                    info.dwFlags = JOY_RETURNALL;
                    uint res = joyGetPosEx(i, ref info);
                    if (res == 0)
                    {
                        JOYCAPS caps = new JOYCAPS();
                        joyGetDevCaps(i, ref caps, capsSize);

                        if (!foundAny || (caps.wMid == 0x054C && caps.wPid == 0x09CC))
                        {
                            status.JoystickLive = true;
                            status.JoystickId = i;
                            status.JoystickName = caps.szPname ?? string.Empty;
                            status.JoystickVid = caps.wMid;
                            status.JoystickPid = caps.wPid;
                            status.JoystickAxes = caps.wNumAxes;
                            status.JoystickButtons = caps.wNumButtons;
                            foundAny = true;

                            if (caps.wMid == 0x054C && caps.wPid == 0x09CC)
                            {
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog("Error querying winmm joystick API: " + ex.Message);
            }
        }

        public static async Task<bool> EnsureBluetoothOnAsync(Action<string> log)
        {
            Radio btRadio = await GetBluetoothRadioAsync().ConfigureAwait(false);
            if (btRadio == null)
            {
                LogBoth(log, "ERROR: Bluetooth radio not found on this PC.");
                return false;
            }

            if (btRadio.State == RadioState.On)
            {
                LogBoth(log, "Bluetooth radio is ON.");
                return true;
            }

            LogBoth(log, "Bluetooth is OFF. Turning Bluetooth ON...");
            try
            {
                RadioAccessStatus access = await WinRtToTask(Radio.RequestAccessAsync()).ConfigureAwait(false);
                if (access != RadioAccessStatus.Allowed)
                {
                    LogBoth(log, "Bluetooth radio access not allowed: " + access.ToString());
                    return false;
                }
                RadioAccessStatus setRes = await WinRtToTask(btRadio.SetStateAsync(RadioState.On)).ConfigureAwait(false);
                if (setRes != RadioAccessStatus.Allowed)
                {
                    LogBoth(log, "Failed to turn Bluetooth ON: " + setRes.ToString());
                    return false;
                }
            }
            catch (Exception ex)
            {
                LogBoth(log, "Exception turning Bluetooth ON: " + ex.Message);
                return false;
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500).ConfigureAwait(false);
                Radio checkRadio = await GetBluetoothRadioAsync().ConfigureAwait(false);
                if (checkRadio != null && checkRadio.State == RadioState.On)
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    LogBoth(log, "Bluetooth radio is now ON and stabilized.");
                    return true;
                }
            }

            LogBoth(log, "ERROR: Bluetooth radio did not turn ON within 5 seconds.");
            return false;
        }

        public static async Task<bool> UnpairControllerAsync(string targetMac, string targetName, Action<string> log)
        {
            bool unpairedOk = true;
            LogBoth(log, string.Format("Removing old pairing for {0} ({1})...", targetName, FormatMacWithColons(targetMac)));

            try
            {
                string localMac = GetLocalBluetoothMac();
                if (!string.IsNullOrEmpty(localMac))
                {
                    string aepId = string.Format("Bluetooth#Bluetooth{0}-{1}", localMac, FormatMacWithColons(targetMac));
                    DeviceInformation dev = await WinRtToTask(DeviceInformation.CreateFromIdAsync(aepId), 5000).ConfigureAwait(false);
                    if (dev != null && dev.Pairing != null && dev.Pairing.IsPaired)
                    {
                        LogBoth(log, "Found paired endpoint: " + dev.Id + " -> Unpairing...");
                        DeviceUnpairingResult res = await WinRtToTask(dev.Pairing.UnpairAsync(), 10000).ConfigureAwait(false);
                        LogBoth(log, "WinRT Unpair result: " + res.Status.ToString());
                        if (res.Status != DeviceUnpairingResultStatus.Unpaired &&
                            res.Status != DeviceUnpairingResultStatus.AlreadyUnpaired)
                        {
                            unpairedOk = false;
                        }
                    }
                }
                else
                {
                    LogBoth(log, "Local Bluetooth adapter MAC not found; falling back to BluetoothRemoveDevice.");
                }
            }
            catch (Exception ex)
            {
                LogBoth(log, "WinRT Unpair warning: " + ex.Message);
            }

            ulong macVal = MacToUlong(targetMac);
            if (macVal != 0)
            {
                BLUETOOTH_ADDRESS addr = new BLUETOOTH_ADDRESS();
                addr.ullLong = macVal;
                uint apiRes = BluetoothRemoveDevice(ref addr);
                if (apiRes == ERROR_SUCCESS)
                {
                    LogBoth(log, "BluetoothRemoveDevice succeeded (0).");
                    unpairedOk = true;
                }
                else if (apiRes == ERROR_NOT_FOUND)
                {
                    LogBoth(log, "BluetoothRemoveDevice reported not found (1168) - already cleared.");
                }
                else
                {
                    LogBoth(log, "BluetoothRemoveDevice returned code: " + apiRes.ToString());
                }
            }

            LogBoth(log, "Waiting for Windows PnP device teardown (1500 ms)...");
            await Task.Delay(1500).ConfigureAwait(false);
            return unpairedOk;
        }

        public static async Task<bool> DiscoverAndPairAsync(
            string targetMac,
            string targetName,
            int timeoutSeconds,
            CancellationToken ct,
            Action<string> log)
        {
            if (timeoutSeconds <= 0)
            {
                timeoutSeconds = 60;
            }

            LogBoth(log, string.Format("Scanning for {0} ({1}) for up to {2}s...", targetName, FormatMacWithColons(targetMac), timeoutSeconds));
            LogBoth(log, "Controller-la SHARE + PS hold pannu (light fast blink aaganum)...");

            TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>();
            Dictionary<string, DeviceInformation> discovered = new Dictionary<string, DeviceInformation>(StringComparer.OrdinalIgnoreCase);
            object dictLock = new object();
            int pairingInProgress = 0;
            int attemptCount = 0;
            int maxAttempts = 3;
            bool stopped = false;

            DeviceWatcher watcher = DeviceInformation.CreateWatcher(
                ClassicBluetoothProtocolAqs,
                GetRequestedAepProperties(),
                DeviceInformationKind.AssociationEndpoint);

            Action<DeviceInformation> tryPairIfMatch = delegate(DeviceInformation dev)
            {
                if (stopped || ct.IsCancellationRequested || tcs.Task.IsCompleted)
                {
                    return;
                }
                if (!IsTargetMatch(dev, targetMac, targetName))
                {
                    return;
                }
                if (dev.Pairing == null || dev.Pairing.IsPaired || !dev.Pairing.CanPair)
                {
                    return;
                }
                if (Interlocked.CompareExchange(ref pairingInProgress, 1, 0) != 0)
                {
                    return;
                }

                int currentAttempt = Interlocked.Increment(ref attemptCount);
                if (currentAttempt > maxAttempts)
                {
                    Interlocked.Exchange(ref pairingInProgress, 0);
                    return;
                }

                Task.Run(async delegate()
                {
                    try
                    {
                        LogBoth(log, string.Format("Found controller '{0}' ({1}). Pairing attempt {2}/{3}...",
                            dev.Name ?? targetName, dev.Id, currentAttempt, maxAttempts));

                        DeviceInformationCustomPairing custom = dev.Pairing.Custom;
                        Windows.Foundation.TypedEventHandler<DeviceInformationCustomPairing, DevicePairingRequestedEventArgs> handler =
                            delegate(DeviceInformationCustomPairing sender, DevicePairingRequestedEventArgs args)
                            {
                                try
                                {
                                    LogBoth(log, "Pairing requested: " + args.PairingKind.ToString());
                                    if (args.PairingKind == DevicePairingKinds.ProvidePin)
                                    {
                                        args.Accept("0000");
                                    }
                                    else if (args.PairingKind == DevicePairingKinds.ConfirmOnly ||
                                             args.PairingKind == DevicePairingKinds.ConfirmPinMatch ||
                                             args.PairingKind == DevicePairingKinds.DisplayPin)
                                    {
                                        args.Accept();
                                    }
                                    else
                                    {
                                        args.Accept();
                                    }
                                }
                                catch (Exception pex)
                                {
                                    LogBoth(log, "PairingRequested handler error: " + pex.Message);
                                }
                            };

                        custom.PairingRequested += handler;
                        try
                        {
                            DevicePairingKinds kinds = DevicePairingKinds.ConfirmOnly |
                                                       DevicePairingKinds.ProvidePin |
                                                       DevicePairingKinds.ConfirmPinMatch;
                            DevicePairingResult pairRes = await WinRtToTask(custom.PairAsync(kinds, DevicePairingProtectionLevel.Default)).ConfigureAwait(false);
                            LogBoth(log, "PairAsync result: " + pairRes.Status.ToString());

                            if (pairRes.Status == DevicePairingResultStatus.Paired ||
                                pairRes.Status == DevicePairingResultStatus.AlreadyPaired)
                            {
                                tcs.TrySetResult(true);
                                return;
                            }
                            if (currentAttempt >= maxAttempts)
                            {
                                LogBoth(log, "Max pairing attempts reached without success.");
                            }
                            else
                            {
                                await Task.Delay(1200).ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            custom.PairingRequested -= handler;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogBoth(log, "Pairing attempt error: " + ex.Message);
                    }
                    finally
                    {
                        Interlocked.Exchange(ref pairingInProgress, 0);
                    }
                });
            };

            TypedEventHandler<DeviceWatcher, DeviceInformation> onAdded = delegate(DeviceWatcher sender, DeviceInformation args)
            {
                lock (dictLock)
                {
                    discovered[args.Id] = args;
                }
                tryPairIfMatch(args);
            };

            TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> onUpdated = delegate(DeviceWatcher sender, DeviceInformationUpdate args)
            {
                DeviceInformation existing = null;
                lock (dictLock)
                {
                    if (discovered.ContainsKey(args.Id))
                    {
                        existing = discovered[args.Id];
                        existing.Update(args);
                    }
                }
                if (existing != null)
                {
                    tryPairIfMatch(existing);
                }
            };

            TypedEventHandler<DeviceWatcher, object> onEnumDone = delegate(DeviceWatcher sender, object args)
            {
                LogBoth(log, "Initial scan pass complete; still listening for pairing mode...");
            };

            TypedEventHandler<DeviceWatcher, object> onStopped = delegate(DeviceWatcher sender, object args)
            {
                LogBoth(log, "Bluetooth device watcher stopped.");
            };

            watcher.Added += onAdded;
            watcher.Updated += onUpdated;
            watcher.EnumerationCompleted += onEnumDone;
            watcher.Stopped += onStopped;

            watcher.Start();
            try
            {
                using (CancellationTokenRegistration ctr = ct.Register(delegate()
                {
                    tcs.TrySetCanceled();
                }))
                {
                    Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), ct);
                    Task completed = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);
                    if (completed == tcs.Task)
                    {
                        return await tcs.Task.ConfigureAwait(false);
                    }
                    LogBoth(log, "Timed out waiting for controller to appear in pairing mode.");
                    return false;
                }
            }
            catch (OperationCanceledException)
            {
                LogBoth(log, "Scan cancelled.");
                return false;
            }
            finally
            {
                stopped = true;
                try
                {
                    watcher.Added -= onAdded;
                    watcher.Updated -= onUpdated;
                    watcher.EnumerationCompleted -= onEnumDone;
                    watcher.Stopped -= onStopped;
                }
                catch
                {
                }
                try
                {
                    if (watcher.Status == DeviceWatcherStatus.Started ||
                        watcher.Status == DeviceWatcherStatus.EnumerationCompleted ||
                        watcher.Status == DeviceWatcherStatus.Created)
                    {
                        watcher.Stop();
                    }
                }
                catch
                {
                }
            }
        }

        public static bool TryAcquireOperationLock(out Mutex opMutex)
        {
            opMutex = null;
            bool createdNew;
            Mutex m = new Mutex(false, ReconnectOpMutexName, out createdNew);
            bool acquired = false;
            try
            {
                acquired = m.WaitOne(0, false);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            if (acquired)
            {
                opMutex = m;
                return true;
            }
            m.Dispose();
            return false;
        }

        public static void ReleaseOperationLock(Mutex opMutex)
        {
            if (opMutex == null)
            {
                return;
            }
            try
            {
                opMutex.ReleaseMutex();
            }
            catch
            {
            }
            try
            {
                opMutex.Dispose();
            }
            catch
            {
            }
        }

        public static bool IsOperationLockHeld()
        {
            Mutex m;
            if (TryAcquireOperationLock(out m))
            {
                ReleaseOperationLock(m);
                return false;
            }
            return true;
        }

        public static async Task<bool> CycleBluetoothRadioAsync(Action<string> log)
        {
            LogBoth(log, "Cycling Bluetooth radio (OFF -> wait 2s -> ON) to reset HidBth/BTHPORT...");
            Radio btRadio = await GetBluetoothRadioAsync().ConfigureAwait(false);
            if (btRadio == null)
            {
                LogBoth(log, "ERROR: Bluetooth radio not found during cycle.");
                return false;
            }

            try
            {
                RadioAccessStatus access = await WinRtToTask(Radio.RequestAccessAsync(), 5000).ConfigureAwait(false);
                if (access != RadioAccessStatus.Allowed)
                {
                    LogBoth(log, "Bluetooth radio access not allowed: " + access.ToString());
                    return false;
                }

                if (btRadio.State != RadioState.Off)
                {
                    RadioAccessStatus offRes = await WinRtToTask(btRadio.SetStateAsync(RadioState.Off), 5000).ConfigureAwait(false);
                    LogBoth(log, "Set Bluetooth OFF result: " + offRes.ToString());
                    DateTime offDeadline = DateTime.UtcNow.AddSeconds(5);
                    while (DateTime.UtcNow < offDeadline)
                    {
                        await Task.Delay(250).ConfigureAwait(false);
                        Radio r = await GetBluetoothRadioAsync().ConfigureAwait(false);
                        if (r != null && r.State == RadioState.Off)
                        {
                            break;
                        }
                    }
                }

                // Wait 2s so BTHPORT and HidBth fully release stuck 0xC0000018 L2CAP registrations.
                await Task.Delay(2000).ConfigureAwait(false);

                Radio btRadioOn = await GetBluetoothRadioAsync().ConfigureAwait(false);
                if (btRadioOn == null)
                {
                    LogBoth(log, "ERROR: Bluetooth radio disappeared after turning OFF.");
                    return false;
                }

                RadioAccessStatus onRes = await WinRtToTask(btRadioOn.SetStateAsync(RadioState.On), 5000).ConfigureAwait(false);
                LogBoth(log, "Set Bluetooth ON result: " + onRes.ToString());
                DateTime onDeadline = DateTime.UtcNow.AddSeconds(6);
                while (DateTime.UtcNow < onDeadline)
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    Radio r = await GetBluetoothRadioAsync().ConfigureAwait(false);
                    if (r != null && r.State == RadioState.On)
                    {
                        await Task.Delay(1500).ConfigureAwait(false);
                        LogBoth(log, "Bluetooth radio reset complete and stabilized.");
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                LogBoth(log, "CycleBluetoothRadioAsync error: " + ex.Message);
                return false;
            }

            LogBoth(log, "ERROR: Bluetooth radio did not return ON within 6 seconds.");
            return false;
        }

        public static async Task<WaitReadyOutcome> WaitForJoystickReadyAsync(
            string targetMac,
            int timeoutSeconds,
            CancellationToken ct,
            Action<string> log)
        {
            if (timeoutSeconds <= 0)
            {
                timeoutSeconds = 15;
            }

            LogBoth(log, "Waiting for HID game controller driver and live joystick input...");
            DateTime startUtc = DateTime.UtcNow;
            DateTime deadline = startUtc.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                if (ct.IsCancellationRequested)
                {
                    return WaitReadyOutcome.Cancelled;
                }

                ControllerStatus st = new ControllerStatus();
                QueryBluetoothDeviceWin32(targetMac, null, st);
                QueryHidPnpStatus(targetMac, st);
                QueryJoystickStatus(st);

                double elapsedSec = (DateTime.UtcNow - startUtc).TotalSeconds;

                if (st.HidDevicePresent && st.HidErrorCode == 0 && st.JoystickLive)
                {
                    LogBoth(log, string.Format(
                        "SUCCESS! Controller ready: JoyID={0}, VID=0x{1:X4}, PID=0x{2:X4}, Axes={3}, Buttons={4}",
                        st.JoystickId, st.JoystickVid, st.JoystickPid, st.JoystickAxes, st.JoystickButtons));
                    return WaitReadyOutcome.Ready;
                }

                if (elapsedSec >= 6.0 && st.HidDevicePresent && st.HidErrorCode == 0 && st.BtConnected)
                {
                    LogBoth(log, "SUCCESS! Bluetooth HID Device OK (Code 0) and controller connected.");
                    return WaitReadyOutcome.Ready;
                }

                if (elapsedSec >= 3.0 && st.HidDevicePresent && st.HidErrorCode != 0)
                {
                    LogBoth(log, string.Format("Detected Bluetooth HID Device error (Code {0}) after {1:0.0}s.", st.HidErrorCode, elapsedSec));
                    return WaitReadyOutcome.Code10Error;
                }

                try
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return WaitReadyOutcome.Cancelled;
                }
            }

            LogBoth(log, "Timed out waiting for HID game controller to become live.");
            return WaitReadyOutcome.TimedOut;
        }

        public static async Task<bool> ReconnectFlowAsync(
            string targetMac,
            string targetName,
            int timeoutSeconds,
            bool forceRadioCycle,
            CancellationToken ct,
            Action<string> log,
            Action onBeforeRadioCycle)
        {
            return await ReconnectFlowAsync(targetMac, targetName, timeoutSeconds, forceRadioCycle, ct, log, onBeforeRadioCycle, null).ConfigureAwait(false);
        }

        public static async Task<bool> ReconnectFlowAsync(
            string targetMac,
            string targetName,
            int timeoutSeconds,
            bool forceRadioCycle,
            CancellationToken ct,
            Action<string> log,
            Action onBeforeRadioCycle,
            Action onBeforeScan)
        {
            LogBoth(log, "=== Starting Reconnect Flow ===");
            ControllerStatus initial = await CheckStatusAsync(targetMac, targetName).ConfigureAwait(false);
            bool hadDriverError = initial.HidDevicePresent && initial.HidErrorCode != 0;
            bool radioCycled = false;

            bool btOn = await EnsureBluetoothOnAsync(log).ConfigureAwait(false);
            if (!btOn)
            {
                return false;
            }

            await UnpairControllerAsync(targetMac, targetName, log).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            if (forceRadioCycle || hadDriverError)
            {
                LogBoth(log, forceRadioCycle
                    ? "Force Bluetooth radio cycle requested."
                    : string.Format("Initial HID driver error (Code {0}) detected — resetting Bluetooth radio.", initial.HidErrorCode));
                if (onBeforeRadioCycle != null)
                {
                    onBeforeRadioCycle();
                }
                bool cycled = await CycleBluetoothRadioAsync(log).ConfigureAwait(false);
                radioCycled = true;
                if (!cycled)
                {
                    return false;
                }
                ct.ThrowIfCancellationRequested();
            }

            if (onBeforeScan != null)
            {
                onBeforeScan();
            }

            bool paired = await DiscoverAndPairAsync(targetMac, targetName, timeoutSeconds, ct, log).ConfigureAwait(false);
            if (!paired)
            {
                return false;
            }

            WaitReadyOutcome outcome = await WaitForJoystickReadyAsync(targetMac, 15, ct, log).ConfigureAwait(false);
            if (outcome == WaitReadyOutcome.Ready)
            {
                return true;
            }
            if (outcome == WaitReadyOutcome.Cancelled)
            {
                throw new OperationCanceledException();
            }

            if (outcome == WaitReadyOutcome.Code10Error && !radioCycled)
            {
                LogBoth(log, "Code 10 detected after pair — performing one-time Bluetooth radio reset & retry...");
                await UnpairControllerAsync(targetMac, targetName, log).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                if (onBeforeRadioCycle != null)
                {
                    onBeforeRadioCycle();
                }
                bool cycled = await CycleBluetoothRadioAsync(log).ConfigureAwait(false);
                if (!cycled)
                {
                    return false;
                }
                ct.ThrowIfCancellationRequested();

                if (onBeforeScan != null)
                {
                    onBeforeScan();
                }
                bool pairedRetry = await DiscoverAndPairAsync(targetMac, targetName, timeoutSeconds, ct, log).ConfigureAwait(false);
                if (!pairedRetry)
                {
                    return false;
                }

                WaitReadyOutcome retryOutcome = await WaitForJoystickReadyAsync(targetMac, 15, ct, log).ConfigureAwait(false);
                if (retryOutcome == WaitReadyOutcome.Cancelled)
                {
                    throw new OperationCanceledException();
                }
                return retryOutcome == WaitReadyOutcome.Ready;
            }

            return false;
        }

        private static void LogBoth(Action<string> log, string message)
        {
            WriteLog(message);
            if (log != null)
            {
                log(message);
            }
        }
    }
}
