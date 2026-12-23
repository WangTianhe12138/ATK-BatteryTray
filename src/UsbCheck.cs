// UsbCheck.cs —— 诊断：枚举当前在线的 USB 设备（按 USB 设备类），打印硬件 ID
// 用法: UsbCheck.exe [VID过滤, 如 373B]
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace AtkTray
{
    static class UsbCheck
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string Enumerator, IntPtr hwndParent, int Flags);

        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsAll(IntPtr ClassGuid, string Enumerator, IntPtr hwndParent, int Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, IntPtr DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceRegistryProperty(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
            uint Property, out uint PropertyRegDataType, IntPtr PropertyBuffer, uint PropertyBufferSize,
            out uint RequiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
            StringBuilder DeviceInstanceId, uint DeviceInstanceIdSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNode(out int devInst, string deviceId, int flags);

        // 用 CM_Locate_DevNode 判定某个 USB 实例 ID 当前是否"在线"
        // (返回 0 = CR_SUCCESS 且在线；0xD0000034 = CR_NO_SUCH_DEVNODE = 幽灵)
        static void CheckLocate(string usbIdPrefix)
        {
            Console.WriteLine("=== CM_Locate_DevNode(" + usbIdPrefix + ") ===");
            try
            {
                string root = @"SYSTEM\CurrentControlSet\Enum\USB\" + usbIdPrefix;
                using (Microsoft.Win32.RegistryKey rk =
                       Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root))
                {
                    if (rk == null) { Console.WriteLine("  注册表里没有该 VID&PID"); return; }
                    foreach (string inst in rk.GetSubKeyNames())
                    {
                        string devId = "USB\\" + usbIdPrefix + "\\" + inst;
                        int devInst;
                        int cr = CM_Locate_DevNode(out devInst, devId, 0);
                        Console.WriteLine("  " + devId + "  -> cr=0x" + cr.ToString("x8") +
                                          (cr == 0 ? "  [在线]" : "  [不在系统中]"));
                    }
                }
            }
            catch (Exception e) { Console.WriteLine("  异常: " + e.Message); }
            Console.WriteLine();
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
            ref Guid InterfaceClassGuid, uint MemberIndex, IntPtr DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, IntPtr DeviceInterfaceData,
            IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize,
            out uint RequiredSize, IntPtr DeviceInfoData);

        // 枚举 USB 设备接口（GUID_DEVINTERFACE_USB_DEVICE 与 USB 设备类 GUID 同值）
        static void EnumUsbInterfaces(string filter)
        {
            Guid usbGuid = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");
            Console.WriteLine("=== SetupDiEnumDeviceInterfaces(USB 设备接口) ===");
            IntPtr devInfo = SetupDiGetClassDevsAll(IntPtr.Zero, null, IntPtr.Zero, 0);
            if (devInfo == IntPtr.Zero)
            {
                Console.WriteLine("  SetupDiGetClassDevs(ALL) 失败 err=" + Marshal.GetLastWin32Error());
                return;
            }
            int cbSize = IntPtr.Size == 8 ? 8 : 5;
            int n = 0;
            for (uint i = 0; ; i++)
            {
                IntPtr ifc = Marshal.AllocHGlobal(16);
                try
                {
                    Marshal.WriteInt32(ifc, 4);
                    if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref usbGuid, i, ifc)) break;
                    n++;
                    uint required = 0;
                    SetupDiGetDeviceInterfaceDetail(devInfo, ifc, IntPtr.Zero, 0, out required, IntPtr.Zero);
                    if (required == 0) continue;
                    IntPtr detail = Marshal.AllocHGlobal((int)required);
                    try
                    {
                        Marshal.WriteInt32(detail, cbSize);
                        if (SetupDiGetDeviceInterfaceDetail(devInfo, ifc, detail, required, out required, IntPtr.Zero))
                        {
                            string path = Marshal.PtrToStringAnsi(detail + 4) ?? "";
                            if (filter.Length > 0 && path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            Console.WriteLine("  [" + i + "] " + path);
                        }
                    }
                    finally { Marshal.FreeHGlobal(detail); }
                }
                finally { Marshal.FreeHGlobal(ifc); }
            }
            Console.WriteLine("  接口总数: " + n);
            SetupDiDestroyDeviceInfoList(devInfo);
            Console.WriteLine();
        }

        static string RegistryString(IntPtr devInfo, IntPtr data, uint prop)
        {
            uint required = 0, type;
            SetupDiGetDeviceRegistryProperty(devInfo, data, prop, out type, IntPtr.Zero, 0, out required);
            if (required == 0) return "";
            IntPtr buf = Marshal.AllocHGlobal((int)required);
            try
            {
                if (!SetupDiGetDeviceRegistryProperty(devInfo, data, prop, out type, buf, required, out required))
                    return "";
                return Marshal.PtrToStringAnsi(buf) ?? "";
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        static void Main(string[] args)
        {
            string filter = args.Length > 0 ? args[0] : "";
            Guid usbClass = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED");

            foreach (int flags in new int[] { 0x02 | 0x10, 0x02, 0x10 })
            {
                Console.WriteLine("=== SetupDiGetClassDevs(USB class, flags=0x" + flags.ToString("x") + ") ===");
                IntPtr devInfo = SetupDiGetClassDevs(ref usbClass, null, IntPtr.Zero, flags);
                if (devInfo == IntPtr.Zero)
                {
                    Console.WriteLine("  SetupDiGetClassDevs 失败 err=" + Marshal.GetLastWin32Error());
                    continue;
                }
                int cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                int n = 0;
                for (uint i = 0; ; i++)
                {
                    IntPtr data = Marshal.AllocHGlobal(cbSize);
                    try
                    {
                        Marshal.WriteInt32(data, cbSize);
                        if (!SetupDiEnumDeviceInfo(devInfo, i, data)) break;
                        n++;
                        string hw = RegistryString(devInfo, data, 1);   // SPDRP_HARDWAREID
                        string name = RegistryString(devInfo, data, 0);  // SPDRP_DEVICEDESC
                        uint req;
                        StringBuilder sb = new StringBuilder(512);
                        SetupDiGetDeviceInstanceId(devInfo, data, sb, (uint)sb.Capacity, out req);
                        string inst = sb.ToString();
                        if (filter.Length > 0 && inst.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        Console.WriteLine("  [" + i + "] " + name);
                        Console.WriteLine("       inst: " + inst);
                        Console.WriteLine("       hw  : " + hw.Replace('\0', '|'));
                    }
                    finally { Marshal.FreeHGlobal(data); }
                }
                Console.WriteLine("  设备总数: " + n);
                SetupDiDestroyDeviceInfoList(devInfo);
                Console.WriteLine();
            }

            EnumUsbInterfaces(filter);
            CheckLocate("VID_373B&PID_1014");
            CheckLocate("VID_373B&PID_101A");
        }
    }
}
