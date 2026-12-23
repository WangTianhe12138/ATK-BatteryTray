// PnpEnum.cs —— 用 PnP API(CM_Get_Device_ID / SetupDiGetClassDevs 设备节点) 枚举 HID 设备实例
// 目的: 拿到"当前实际存在"的设备实例 ID, 而不是注册表里的历史残留
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AtkTray
{
    static class PnpEnum
    {
        const int DIGCF_PRESENT = 0x02;
        const int DIGCF_DEVICEINTERFACE = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string Enumerator, IntPtr hwndParent, int Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, int MemberIndex, ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceRegistryProperty(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, int Property, out uint PropertyRegDataType, byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceId(IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId, uint DeviceInstanceIdSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("hid.dll")]
        static extern void HidD_GetHidGuid(out Guid HidGuid);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        static void Main()
        {
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr di = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT);
            if (di == IntPtr.Zero) { Console.WriteLine("SetupDiGetClassDevs 失败 err=" + Marshal.GetLastWin32Error()); return; }
            Console.WriteLine("devInfoSet = 0x" + di.ToString("x"));

            List<string> instances = new List<string>();
            for (int i = 0; ; i++)
            {
                SP_DEVINFO_DATA data = new SP_DEVINFO_DATA();
                data.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                if (!SetupDiEnumDeviceInfo(di, i, ref data)) break;
                StringBuilder sb = new StringBuilder(512);
                uint req;
                if (SetupDiGetDeviceInstanceId(di, ref data, sb, (uint)sb.Capacity, out req))
                    instances.Add(sb.ToString());
            }
            SetupDiDestroyDeviceInfoList(di);

            Console.WriteLine("当前存在的 HID 设备实例: " + instances.Count + " 个");
            foreach (string inst in instances)
            {
                if (inst.IndexOf("VID_373B", StringComparison.OrdinalIgnoreCase) < 0) continue;
                Console.WriteLine("  " + inst);
                // 拼出 HID 接口路径并尝试打开
                string path = MakePath(inst);
                SafeFileHandle h = CreateFile(path, 0, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero);
                bool ok = !h.IsInvalid;
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                if (ok) h.Close();
                Console.WriteLine("     " + (ok ? "[可打开]" : "[打开失败 " + err + "]") + " " + path);
            }
        }

        static string MakePath(string instanceId)
        {
            // HID\VID_373B&PID_1014&MI_01&Col07\7&160b7fa9&0&0006
            string s = instanceId.Replace('\\', '#');
            int idx = s.IndexOf('#');
            string head = s.Substring(0, idx + 1).ToLowerInvariant();
            string tail = s.Substring(idx + 1).ToLowerInvariant();
            return "\\\\?\\" + head + tail + "#{4d1e55b2-f16f-11cf-88cb-001111000030}";
        }
    }
}
