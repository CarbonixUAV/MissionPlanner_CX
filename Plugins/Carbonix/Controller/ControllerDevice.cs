using log4net;
using MissionPlanner.Utilities;
using SharpDX.DirectInput;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Carbonix.Controller
{
    /// <summary>
    /// A game controller Windows has plugged in.
    /// </summary>
    /// <remarks>
    /// The name DirectInput reports comes from a registry cache keyed on USB VID/PID, and
    /// every EdgeTX radio shares one VID/PID, so a GX12 shows under the name of whichever
    /// EdgeTX radio was plugged in first (a "Radiomaster Pocket Joystick"). The radio's
    /// own USB product string is right, so that is read from the HID device as well.
    /// </remarks>
    public class ControllerDevice
    {
        private static readonly ILog log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public Guid Instance;
        /// <summary>The name DirectInput reports, from the Windows registry cache.</summary>
        public string DirectInputName;
        /// <summary>The device's USB product string; null if it could not be read.</summary>
        public string UsbProduct;

        /// <summary>The most trustworthy name: the USB product string when there is one.</summary>
        public string Name => !string.IsNullOrWhiteSpace(UsbProduct) ? UsbProduct : DirectInputName;

        /// <summary>
        /// Matches on the USB product string when it could be read. The DirectInput name
        /// is only a fallback: another EdgeTX radio can carry a GX12's cached name.
        /// </summary>
        public bool Matches(JoystickProfile profile)
        {
            return UsbProduct != null ? Same(profile.device, UsbProduct) : Same(profile.device, DirectInputName);
        }

        static bool Same(string a, string b)
        {
            return !string.IsNullOrWhiteSpace(b) && string.Equals(a?.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            return UsbProduct != null && !Same(UsbProduct, DirectInputName)
                ? $"{UsbProduct} (Windows calls it {DirectInputName})"
                : DirectInputName;
        }

        // USB product strings by instance, so a device is only opened to read its string
        // when it first appears. Dropped when the device is unplugged, as another radio
        // plugged into the same port can come back under the same instance.
        static readonly Dictionary<Guid, string> UsbProducts = new Dictionary<Guid, string>();

        public static List<ControllerDevice> Attached()
        {
            var list = new List<ControllerDevice>();
            try
            {
                using (var di = new DirectInput())
                {
                    lock (UsbProducts)
                    {
                        var devices = di.GetDevices(DeviceClass.GameControl, DeviceEnumerationFlags.AttachedOnly);
                        foreach (var gone in UsbProducts.Keys.Where(k => devices.All(d => d.InstanceGuid != k)).ToList())
                        {
                            UsbProducts.Remove(gone);
                        }
                        foreach (var d in devices)
                        {
                            if (!UsbProducts.TryGetValue(d.InstanceGuid, out var usbProduct))
                            {
                                usbProduct = ReadUsbProduct(di, d.InstanceGuid);
                                UsbProducts[d.InstanceGuid] = usbProduct;
                            }
                            list.Add(new ControllerDevice
                            {
                                Instance = d.InstanceGuid,
                                DirectInputName = d.ProductName.TrimUnPrintable(),
                                UsbProduct = usbProduct,
                            });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                log.Error("Failed to list controllers", ex);
            }
            return list;
        }

        static string ReadUsbProduct(DirectInput di, Guid instance)
        {
            try
            {
                string path;
                using (var joystick = new Joystick(di, instance))
                {
                    path = joystick.Properties.InterfacePath;
                }
                if (string.IsNullOrEmpty(path))
                {
                    return null;
                }
                // No access rights needed to read the strings, so this works while the
                // device is acquired
                var handle = CreateFile(path, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                if (handle == InvalidHandle)
                {
                    return null;
                }
                try
                {
                    var buffer = new StringBuilder(127);
                    return HidD_GetProductString(handle, buffer, buffer.Capacity * 2) ? buffer.ToString().TrimUnPrintable() : null;
                }
                finally
                {
                    CloseHandle(handle);
                }
            }
            catch (Exception ex)
            {
                log.Debug("No USB product string for " + instance, ex);
                return null;
            }
        }

        const uint FileShareReadWrite = 3;
        const uint OpenExisting = 3;
        static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("hid.dll", CharSet = CharSet.Unicode)]
        static extern bool HidD_GetProductString(IntPtr device, StringBuilder buffer, int bufferBytes);
    }

}
