using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MusicBar
{
    internal sealed class WindowsPhone
    {
        internal string Model, Serial;
    }

    // A read-only hint for phones that Windows sees before USB debugging is enabled.
    // WPD cannot establish ADB readiness. Only an ADB transport can open the panel.
    internal static class DockWindowsPhones
    {
        private const string WpdClass = "{EEC5AD98-8080-425F-922A-DABF3DE3F69A}";
        private const uint PresentClass = 0x100 | 0x200; // CM_GETIDLIST_FILTER_PRESENT | CLASS
        private const uint HardwareIds = 2, CompatibleIds = 3, Service = 5, FriendlyName = 13;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] ids, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, IntPtr type,
            [Out] byte[] value, ref uint bytes, uint flags);
        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, uint size, uint flags);

        private static string Read(uint node, uint property)
        {
            var data = new byte[4096];
            uint size = (uint)data.Length;
            if (CM_Get_DevNode_Registry_PropertyW(node, property, IntPtr.Zero, data, ref size, 0) != 0)
                return "";
            return Encoding.Unicode.GetString(data, 0, (int)size).TrimEnd('\0').Replace('\0', ' ');
        }

        private static string UsbSerial(uint node, string interfaceId, string usbPrefix)
        {
            // A composite interface often has a generated ID. The physical USB
            // devnode above it has the device-provided ID. Never use a hub's ID.
            string id = interfaceId;
            uint parent;
            var buffer = new StringBuilder(256);
            if (CM_Get_Parent(out parent, node, 0) == 0 &&
                CM_Get_Device_IDW(parent, buffer, (uint)buffer.Capacity, 0) == 0)
            {
                string parentId = buffer.ToString();
                if (parentId.StartsWith(usbPrefix + "\\", StringComparison.OrdinalIgnoreCase))
                    id = parentId;
            }
            // Reject Windows-generated location IDs such as 6&...&0&0000.
            if (!id.StartsWith(usbPrefix + "\\", StringComparison.OrdinalIgnoreCase)) return "";
            string serial = id.Substring(usbPrefix.Length + 1);
            return Regex.IsMatch(serial, @"^[\w.-]+$") ? serial : "";
        }

        internal static List<WindowsPhone> Scan()
        {
            var phones = new List<WindowsPhone>();
            uint count;
            if (CM_Get_Device_ID_List_SizeW(out count, WpdClass, PresentClass) != 0 || count < 2)
                return phones;
            var ids = new char[count];
            // If devices change between the two calls, the next poll will retry.
            if (CM_Get_Device_ID_ListW(WpdClass, ids, count, PresentClass) != 0) return phones;
            foreach (string id in new string(ids).Split('\0'))
            {
                uint node;
                var usb = Regex.Match(id, @"(?i)^USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?=[&\\])");
                if (!usb.Success || CM_Locate_DevNodeW(out node, id, 0) != 0) continue;

                // USB mass storage, card readers and network devices aren't MTP phones.
                string drivers = Read(node, HardwareIds) + " " + Read(node, CompatibleIds);
                if (!Regex.IsMatch(drivers, @"(?i)MS_COMP_MTP|ANDROID") &&
                    !Read(node, Service).Equals("WUDFWpdMtp", StringComparison.OrdinalIgnoreCase)) continue;
                string model = Read(node, FriendlyName);
                if (id.StartsWith(@"USB\VID_05AC", StringComparison.OrdinalIgnoreCase) ||
                    Regex.IsMatch(model, @"(?i)\b(iPhone|iPad|iPod|Kindle|Walkman|Nintendo|GoPro|Canon|Nikon|Camera|Фотоаппарат)\b"))
                    continue;

                model = Regex.Replace(model, @"(?i)\s+пользователя\b.*$", "").Trim();
                model = Regex.Replace(model, @"(?i)^.+['’]s\s+", "").Trim();
                string serial = UsbSerial(node, id, usb.Value);
                if (model.Length == 0 || model.Length > 60 ||
                    (serial.Length > 0 && model.IndexOf(serial, StringComparison.OrdinalIgnoreCase) >= 0))
                    model = "Телефон USB";
                phones.Add(new WindowsPhone { Model = model, Serial = serial });
            }
            return phones;
        }
    }
}
