// RawEnum.cs —— 直接用 SetupAPI 枚举 HID 接口并打印所有路径（不限 VID）
// 用于排查"插线后设备枚举不到"的问题
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AtkTray
{
    static class RawEnum
    {
        const int DIGCF_PRESENT = 0x02;
        const int DIGCF_DEVICEINTERFACE = 0x10;

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string Enumerator, IntPtr hwndParent, int Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData, ref Guid InterfaceClassGuid, uint MemberIndex, IntPtr DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, IntPtr DeviceInterfaceData, IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);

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
            IntPtr di = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            Console.WriteLine("devInfoSet = 0x" + di.ToString("x") + "  (INVALID=" + (di == IntPtr.Zero) + ")");
            if (di == IntPtr.Zero)
            {
                Console.WriteLine("SetupDiGetClassDevs 失败 err=" + Marshal.GetLastWin32Error());
                return;
            }

            int cbSize = IntPtr.Size == 8 ? 8 : 5;
            List<string> all = new List<string>();
            List<string> atk = new List<string>();
            for (uint i = 0; ; i++)
            {
                IntPtr ifc = Marshal.AllocHGlobal(16);
                Marshal.WriteInt32(ifc, 4);
                if (!SetupDiEnumDeviceInterfaces(di, IntPtr.Zero, ref hidGuid, i, ifc))
                {
                    int err = Marshal.GetLastWin32Error();
                    Console.WriteLine("枚举结束于 i=" + i + " err=" + err);
                    Marshal.FreeHGlobal(ifc);
                    break;
                }
                uint required = 0;
                SetupDiGetDeviceInterfaceDetail(di, ifc, IntPtr.Zero, 0, out required, IntPtr.Zero);
                IntPtr det = Marshal.AllocHGlobal((int)required);
                Marshal.WriteInt32(det, cbSize);
                if (SetupDiGetDeviceInterfaceDetail(di, ifc, det, required, out required, IntPtr.Zero))
                {
                    string s = Marshal.PtrToStringAnsi(det + 4);
                    if (s == null || !s.StartsWith("\\")) s = Marshal.PtrToStringAnsi(det + 8);
                    if (s != null)
                    {
                        all.Add(s);
                        if (s.IndexOf("VID_373B", StringComparison.OrdinalIgnoreCase) >= 0) atk.Add(s);
                    }
                }
                Marshal.FreeHGlobal(det);
                Marshal.FreeHGlobal(ifc);
            }
            SetupDiDestroyDeviceInfoList(di);

            Console.WriteLine("共 " + all.Count + " 个 HID 接口, 其中 VID_373B 有 " + atk.Count + " 个");
            Console.WriteLine();
            foreach (string s in atk)
            {
                // 尝试打开
                SafeFileHandle h = CreateFile(s, 0, 0x1 | 0x2, IntPtr.Zero, 3, 0, IntPtr.Zero);
                bool ok = !h.IsInvalid;
                int err = ok ? 0 : Marshal.GetLastWin32Error();
                if (ok) h.Close();
                Console.WriteLine((ok ? "[可打开] " : "[打开失败 " + err + "] ") + s);
            }
            if (all.Count > 0 && atk.Count == 0)
            {
                Console.WriteLine("--- 前 10 个其它 HID 接口（参考） ---");
                for (int i = 0; i < Math.Min(10, all.Count); i++) Console.WriteLine("  " + all[i]);
            }
        }
    }
}
