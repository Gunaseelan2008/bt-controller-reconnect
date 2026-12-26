using System;
using System.Threading;
using System.Threading.Tasks;

namespace BtControllerReconnect
{
    internal class ReconnectControllerCli
    {
        private static int Main(string[] args)
        {
            bool checkOnly = false;
            bool force = false;
            bool cycleBt = false;
            string mac = ControllerBluetoothCore.DefaultMac;
            string name = ControllerBluetoothCore.DefaultName;
            int timeoutSeconds = 60;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--check", StringComparison.OrdinalIgnoreCase))
                {
                    checkOnly = true;
                }
                else if (string.Equals(a, "--force", StringComparison.OrdinalIgnoreCase))
                {
                    force = true;
                }
                else if (string.Equals(a, "--cycle-bt", StringComparison.OrdinalIgnoreCase))
                {
                    cycleBt = true;
                }
                else if (string.Equals(a, "--mac", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    mac = args[++i];
                }
                else if (string.Equals(a, "--name", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    name = args[++i];
                }
                else if (string.Equals(a, "--timeout", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int parsed;
                    if (int.TryParse(args[++i], out parsed) && parsed > 0)
                    {
                        timeoutSeconds = parsed;
                    }
                }
            }

            try
            {
                return RunAsync(checkOnly, force, cycleBt, mac, name, timeoutSeconds).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.Message);
                ControllerBluetoothCore.WriteLog("CLI fatal error: " + ex.ToString());
                return 1;
            }
        }

        private static async Task<int> RunAsync(bool checkOnly, bool force, bool cycleBt, string mac, string name, int timeoutSeconds)
        {
            ControllerStatus st = await ControllerBluetoothCore.CheckStatusAsync(mac, name).ConfigureAwait(false);
            PrintStatus(st, mac, name);

            if (checkOnly)
            {
                return 0;
            }

            if (st.IsHealthy && !force)
            {
                Console.WriteLine();
                Console.WriteLine(string.Format("{0} is already connected and working!", name));
                if (!Console.IsInputRedirected)
                {
                    Console.WriteLine("Press F to force re-pair, or any other key to exit.");
                    ConsoleKeyInfo key = Console.ReadKey(true);
                    if (key.Key != ConsoleKey.F)
                    {
                        return 0;
                    }
                }
                else
                {
                    return 0;
                }
            }

            Mutex opMutex;
            if (!ControllerBluetoothCore.TryAcquireOperationLock(out opMutex))
            {
                Console.WriteLine();
                Console.WriteLine("Another reconnect operation is already running (Tray or CLI).");
                Console.WriteLine("Please wait for it to finish or cancel it from the Tray icon first.");
                if (!Console.IsInputRedirected)
                {
                    Console.WriteLine("Press any key to exit...");
                    Console.ReadKey(true);
                }
                return 3;
            }

            try
            {
                Console.WriteLine();
                CancellationTokenSource cts = new CancellationTokenSource();
                Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
                {
                    e.Cancel = true;
                    cts.Cancel();
                };

                bool ok = await ControllerBluetoothCore.ReconnectFlowAsync(
                    mac,
                    name,
                    timeoutSeconds,
                    cycleBt,
                    cts.Token,
                    delegate(string msg)
                    {
                        Console.WriteLine(string.Format("[{0}] {1}", DateTime.Now.ToString("HH:mm:ss"), msg));
                    },
                    null).ConfigureAwait(false);

                if (ok)
                {
                    Console.WriteLine();
                    Console.WriteLine("Controller connected and ready to play!");
                    try
                    {
                        Console.Beep(880, 150);
                        Console.Beep(1175, 200);
                    }
                    catch
                    {
                    }
                    if (!Console.IsInputRedirected)
                    {
                        await Task.Delay(2000).ConfigureAwait(false);
                    }
                    return 0;
                }

                Console.WriteLine();
                Console.WriteLine("Could not reconnect controller. Please check pairing mode (SHARE + PS) and try again.");
                if (!Console.IsInputRedirected)
                {
                    Console.WriteLine("Press any key to exit...");
                    Console.ReadKey(true);
                }
                return 2;
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine();
                Console.WriteLine("Reconnect cancelled.");
                return 4;
            }
            finally
            {
                ControllerBluetoothCore.ReleaseOperationLock(opMutex);
            }
        }

        private static void PrintStatus(ControllerStatus st, string mac, string name)
        {
            Console.WriteLine("=== Bluetooth Controller Status ===");
            Console.WriteLine(string.Format("Target          : {0} ({1})", name, ControllerBluetoothCore.FormatMacWithColons(mac)));
            Console.WriteLine(string.Format("Bluetooth Radio : {0}", st.BluetoothRadioFound ? st.BluetoothRadioState.ToString() : "Not Found"));

            if (st.EndpointFound)
            {
                Console.WriteLine(string.Format("Endpoint        : {0} | Id={1} | IsPaired={2} | CanPair={3}",
                    st.EndpointName, st.EndpointId, st.IsPaired, st.CanPair));
                Console.WriteLine(string.Format("BT Connected    : {0}", st.BtConnected));
            }
            else
            {
                Console.WriteLine("Endpoint        : Not Found");
                Console.WriteLine("BT Connected    : False");
            }

            if (st.HidDevicePresent)
            {
                Console.WriteLine(string.Format("HID PnP Device  : {0} (Code {1})", st.HidStatusText, st.HidErrorCode));
            }
            else
            {
                Console.WriteLine("HID PnP Device  : Not Present");
            }

            if (st.JoystickLive)
            {
                Console.WriteLine(string.Format("Live Joystick   : Active (JoyID={0}, Name={1}, VID=0x{2:X4}, PID=0x{3:X4}, Axes={4}, Buttons={5})",
                    st.JoystickId, st.JoystickName, st.JoystickVid, st.JoystickPid, st.JoystickAxes, st.JoystickButtons));
            }
            else
            {
                Console.WriteLine("Live Joystick   : Inactive");
            }
        }
    }
}
