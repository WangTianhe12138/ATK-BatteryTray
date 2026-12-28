// UsbDescDump.cs -- dump USB HID report descriptors of ATK devices.
//
// Why: HidD_GetReportDescriptor does not exist in hid.dll on Windows,
// so the only way to see a HID collection's report structure is to read the
// USB configuration descriptor (which embeds the HID descriptor and the raw
// report descriptor) straight from the USB device node.
//
// Usage: UsbDescDump.exe
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

static class UsbDescDump
{
    // ---- setupapi ----
    const uint DIGCF_PRESENT = 0x2;
    const uint DIGCF_DEVICEINTERFACE = 0x10;

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, string Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
        ref Guid InterfaceClassGuid, uint MemberIndex, IntPtr DeviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr DeviceInfoSet, IntPtr DeviceInterfaceData,
        IntPtr DeviceInterfaceDetailData, uint DeviceInterfaceDetailDataSize, out uint RequiredSize,
        IntPtr DeviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, uint nInBufferSize, byte[] lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    // ---- WinUSB ----
    const byte USB_CONFIGURATION_DESCRIPTOR_TYPE = 0x02;

    [DllImport("WinUsb.dll", SetLastError = true)]
    static extern bool WinUsb_Initialize(Microsoft.Win32.SafeHandles.SafeFileHandle DeviceHandle,
        out IntPtr WinUsbHandle);

    [DllImport("WinUsb.dll", SetLastError = true)]
    static extern bool WinUsb_Free(IntPtr WinUsbHandle);

    [DllImport("WinUsb.dll", SetLastError = true)]
    static extern bool WinUsb_GetDescriptor(IntPtr WinUsbHandle, byte DescriptorType, byte Index,
        ushort LanguageId, IntPtr Buffer, ushort BufferLength, out ushort ActualLength);

    // ---- USB ioctl ----
    const uint IOCTL_USB_GET_NODE_INFORMATION = 0x002E4388;
    const uint IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION = 0x002E4380;
    const byte USB_DESCRIPTOR_TYPE_CONFIGURATION = 2;

    // IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION 的请求头：
    // ULONG ConnectionId; UCHAR DescriptorType; UCHAR Index; USHORT LanguageId; USHORT BufferLength;
    // 默认对齐下 sizeof = 12，描述符数据从偏移 12 开始。
    const int REQ_HDR = 12;

    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x1;
    const uint FILE_SHARE_WRITE = 0x2;
    const uint OPEN_EXISTING = 3;

    static string LogPath = "";

    static void Log(string s)
    {
        Console.WriteLine(s);
        File.AppendAllText(LogPath, s + "\r\n", new UTF8Encoding(false));
    }

    static string Hex(byte[] b, int len)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < len; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(b[i].ToString("x2"));
        }
        return sb.ToString();
    }

    static int Main(string[] args)
    {
        LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "usbdesc.log");
        try { File.Delete(LogPath); } catch { }

        Log("start");
        // USB 设备节点路径不像 HID 那样能从 SetupDi 枚举到（GUID_DEVINTERFACE_USB_DEVICE
        // 在本机枚举为空），改走注册表：HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_373B&PID_1014
        // 下面的实例 ID 拼出 \\?\usb#...#{a5dcbf10-...}
        List<string> usbIds = new List<string>();
        try
        {
            string root = @"SYSTEM\CurrentControlSet\Enum\USB";
            Microsoft.Win32.RegistryKey rootKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root);
            if (rootKey != null)
            {
                foreach (string devKey in rootKey.GetSubKeyNames())
                {
                    if (devKey.IndexOf("VID_373B", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    Microsoft.Win32.RegistryKey dk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root + "\\" + devKey);
                    if (dk == null) continue;
                    foreach (string inst in dk.GetSubKeyNames()) usbIds.Add("USB\\" + devKey + "\\" + inst);
                    dk.Close();
                }
                rootKey.Close();
            }
        }
        catch (Exception e) { Log("registry error: " + e.Message); }

        foreach (string id in usbIds)
        {
            string path = UsbNodePath(id);
            Log("=== USB node: " + path);
            DumpUsb(path);
        }

        // 设备节点自身拿不到配置描述符（WinUSB 只对非 HID 设备可用），
        // 改走 **Hub 侧**：打开每个 USB Hub 的节点，用
        // IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION + 连接号（= 端口号，1 起）
        // 去取挂在它上面的设备的配置描述符。
        Log("=== hub 侧尝试 ===");
        DumpViaHub();

        Log("== done ==");
        return 0;
    }

    /// <summary>枚举系统上的 USB Hub，逐个端口号找我们的设备</summary>
    static void DumpViaHub()
    {
        List<string> hubs = new List<string>();
        try
        {
            string root = @"SYSTEM\CurrentControlSet\Enum\USB";
            Microsoft.Win32.RegistryKey rootKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root);
            if (rootKey != null)
            {
                foreach (string devKey in rootKey.GetSubKeyNames())
                {
                    Microsoft.Win32.RegistryKey dk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root + "\\" + devKey);
                    if (dk == null) continue;
                    foreach (string inst in dk.GetSubKeyNames()) hubs.Add("USB\\" + devKey + "\\" + inst);
                    dk.Close();
                }
                rootKey.Close();
            }
        }
        catch (Exception e) { Log("hub 枚举失败: " + e.Message); return; }

        foreach (string id in hubs)
        {
            // 多种路径写法：root hub 注册在 USB\ROOT_HUB30\ 下，不是 VID&PID 键，
            // 而且 USB 驱动对路径是自行解析的，大小写敏感，所以多试几种。
            List<string> paths = new List<string>();
            string raw = id.Replace('\\', '#');
            string low = raw.ToLowerInvariant();
            paths.Add("\\\\?\\" + low + "#{a5dcbf10-6530-11d2-901f-00c04fb951ed}");
            paths.Add("\\\\?\\" + raw + "#{a5dcbf10-6530-11d2-901f-00c04fb951ed}");
            paths.Add("\\\\?\\" + low);
            paths.Add("\\\\?\\" + raw);
            paths.Add("\\\\.\\" + raw);
            paths.Add("\\\\.\\" + low);

            Microsoft.Win32.SafeHandles.SafeFileHandle h = null;
            string usedPath = "";
            foreach (string p in paths)
            {
                Microsoft.Win32.SafeHandles.SafeFileHandle hh = CreateFile(p, GENERIC_READ | GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (!hh.IsInvalid) { h = hh; usedPath = p; break; }
            }
            if (h == null) continue;
            Log("  打开成功: " + id + "  path=" + usedPath);

            // 端口号（连接号）对 hub 来说是 1 起；根 hub 上我们的设备在 3 号端口
            uint ret = 0;
            int opened = 0;
            for (int conn = 1; conn <= 16; conn++)
            {
                byte[] buf = new byte[REQ_HDR + 8192];
                BitConverter.GetBytes(conn).CopyTo(buf, 0);
                buf[4] = USB_DESCRIPTOR_TYPE_CONFIGURATION;
                buf[5] = 0;
                BitConverter.GetBytes((ushort)0).CopyTo(buf, 6);
                BitConverter.GetBytes((ushort)8192).CopyTo(buf, 8);
                if (!DeviceIoControl(h, IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION, buf, (uint)REQ_HDR,
                                     buf, (uint)buf.Length, out ret, IntPtr.Zero))
                {
                    if (opened == 0)
                    {
                        Log("  " + id + " conn=" + conn + " ioctl err=" + Marshal.GetLastWin32Error());
                        opened = 1;
                    }
                    continue;
                }
                if (opened == 0) { Log("  " + id + " ioctl 成功 conn=" + conn + " ret=" + ret); opened = 1; }
                if (ret < 32) continue;
                int dlen = buf[REQ_HDR];
                int dtype = buf[REQ_HDR + 1];
                if (dlen != 9 || dtype != USB_DESCRIPTOR_TYPE_CONFIGURATION) continue;
                // 配置描述符里找设备描述符，核对 VID/PID
                int v = FindVidPid(buf, REQ_HDR, (int)ret);
                Log("  候选 " + id + " conn=" + conn + " vid=0x" + v.ToString("x4") + " pid=0x" + pid.ToString("x4"));
                if (v == 0x373B)
                {
                    Log("  >>> 命中 conn=" + conn + " vid=0x" + v.ToString("x4") + " pid=0x" + pid.ToString("x4"));
                    ParseConfig(buf, REQ_HDR, (int)ret);
                    h.Close();
                    return;
                }
            }
            h.Close();
        }
        Log("  hub 侧未命中");
    }

    static int pid = 0;

    /// <summary>在配置描述符里找到设备描述符，取出 VID/PID</summary>
    static int FindVidPid(byte[] buf, int off, int len)
    {
        pid = 0;
        int i = off;
        int end = off + len;
        while (i + 2 <= end)
        {
            int bLength = buf[i];
            int bType = buf[i + 1];
            if (bLength < 2) break;
            if (bType == 0x01 && bLength >= 18)   // device descriptor
            {
                pid = BitConverter.ToUInt16(buf, i + 8);
                return BitConverter.ToUInt16(buf, i + 6);
            }
            i += bLength;
        }
        return 0;
    }

    /// <summary>由 Enum\USB 下的实例 ID 拼出 USB 设备节点路径</summary>
    static string UsbNodePath(string instanceId)
    {
        string s = instanceId.Replace('\\', '#').ToLowerInvariant();
        return "\\\\?\\" + s + "#{a5dcbf10-6530-11d2-901f-00c04fb951ed}";
    }

    static void DumpUsb(string path)
    {
        // WinUSB 的设备路径由 usbport 自行解析，对大小写敏感，必须用 "USB#VID_xxxx&PID_xxxx#实例" 的形式
        string core = path;
        if (core.StartsWith("\\\\?\\")) core = core.Substring(4);
        int hash = core.IndexOf("#{");
        if (hash > 0) core = core.Substring(0, hash);
        string[] parts = core.Split('#');   // ["usb", "vid_373b&pid_1014", "5&325aa73b&0&3"]
        string devId = parts.Length > 1 ? parts[1].ToUpperInvariant() : "";
        string inst = parts.Length > 2 ? parts[2].ToUpperInvariant() : "";
        string[] candidates = new string[]
        {
            "\\\\.\\USB#" + devId + "#" + inst,
            "\\\\.\\" + core,
            "\\\\?\\" + core,
            path,
        };
        foreach (string devPath in candidates)
        {
            Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(devPath, GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid)
            {
                Log("  open failed [" + devPath + "] err=" + Marshal.GetLastWin32Error());
                continue;
            }
            IntPtr winusb = IntPtr.Zero;
            if (!WinUsb_Initialize(h, out winusb))
            {
                Log("  WinUsb_Initialize failed [" + devPath + "] err=" + Marshal.GetLastWin32Error());
                h.Close();
                continue;
            }

            ushort actual = 0;
            WinUsb_GetDescriptor(winusb, USB_CONFIGURATION_DESCRIPTOR_TYPE, 0, 0, IntPtr.Zero, 0, out actual);
            if (actual == 0) { Log("  配置描述符长度查询失败"); WinUsb_Free(winusb); h.Close(); continue; }

            byte[] cfg = new byte[actual];
            IntPtr buf = Marshal.AllocHGlobal(actual);
            try
            {
                if (!WinUsb_GetDescriptor(winusb, USB_CONFIGURATION_DESCRIPTOR_TYPE, 0, 0, buf, actual, out actual))
                {
                    Log("  WinUsb_GetDescriptor 失败 err=" + Marshal.GetLastWin32Error());
                    continue;
                }
                Marshal.Copy(buf, cfg, 0, actual);
            }
            finally { Marshal.FreeHGlobal(buf); }

            Log("  打开成功: " + devPath);
            Log("  config descriptor bytes=" + actual);
            ParseConfig(cfg, 0, actual);
            WinUsb_Free(winusb);
            h.Close();
            return;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct NodeInfoHeader { public int a; public int b; public int c; public short d; public short e; }

    /// <summary>解析配置描述符：逐个接口取出 HID 描述符与报告描述符</summary>
    static void ParseConfig(byte[] buf, int off, int len)
    {
        int i = off;
        int end = off + len;
        while (i + 2 <= end)
        {
            int bLength = buf[i];
            int bType = buf[i + 1];
            if (bLength < 2) break;
            if (bType == 0x04)   // interface descriptor
            {
                int iface = buf[i + 2];
                int alt = buf[i + 3];
                int cls = buf[i + 5];
                int sub = buf[i + 6];
                int proto = buf[i + 7];
                Log(string.Format("  -- interface #{0} alt={1} class={2} subclass={3} protocol={4}",
                    iface, alt, cls, sub, proto));

                // 紧跟其后的 HID 描述符(0x21) 给出报告描述符长度，报告描述符(0x22) 紧随其后
                int j = i + bLength;
                while (j + 2 <= end && buf[j + 1] != 0x21 && buf[j + 1] != 0x22 && buf[j + 1] != 0x04)
                    j += buf[j];
                if (j + 3 <= end && buf[j + 1] == 0x21)
                {
                    int hidLen = buf[j];
                    int numDesc = buf[j + 4];
                    int rdl = 0;
                    for (int k = 0; k < numDesc; k++)
                    {
                        int p = j + 5 + k * 3;
                        if (p + 2 < end && buf[p] == 0x22) rdl = BitConverter.ToUInt16(buf, p + 1);
                    }
                    int rdStart = j + hidLen;
                    Log("     HID descriptor: hidLen=" + hidLen + " numDesc=" + numDesc + " reportDescLen=" + rdl);
                    if (rdl > 0 && rdStart + rdl <= end)
                    {
                        byte[] rd = new byte[rdl];
                        Array.Copy(buf, rdStart, rd, 0, rdl);
                        Log("     report desc: " + Hex(rd, rdl));
                        foreach (string s in Describe(rd)) Log("       " + s);
                    }
                }
            }
            i += bLength;
        }
    }

    /// <summary>简易 HID 报告描述符解析：列出 Report ID / Usage / Input / Output / Feature 长度</summary>
    static List<string> Describe(byte[] rd)
    {
        List<string> outp = new List<string>();
        int i = 0;
        int usagePage = 0, reportId = -1, reportSize = 0, reportCount = 0;
        int localUsage = -1;
        while (i < rd.Length)
        {
            int prefix = rd[i];
            int dataSize = (prefix & 3) == 3 ? 4 : (prefix & 3);
            int type = (prefix >> 2) & 3;
            int tag = (prefix >> 4) & 0xF;
            int val = 0;
            if (dataSize == 1) val = rd[i + 1];
            else if (dataSize == 2) val = BitConverter.ToUInt16(rd, i + 1);
            else if (dataSize == 4) val = (int)BitConverter.ToUInt32(rd, i + 1);
            int itemLen = 1 + dataSize;

            if (type == 1)   // global
            {
                if (tag == 0) usagePage = val;
                else if (tag == 8) reportId = val;
                else if (tag == 7) reportSize = val;
                else if (tag == 9) reportCount = val;
            }
            else if (type == 2)   // local
            {
                if (tag == 0) localUsage = val;
            }
            else if (type == 0)   // main
            {
                if (tag == 8 || tag == 9 || tag == 10)
                {
                    string kind = tag == 8 ? "Input " : (tag == 9 ? "Output" : "Feature");
                    string us = localUsage >= 0 ? " usage=0x" + localUsage.ToString("x4") : "";
                    outp.Add(string.Format("ReportID={0} usagePage=0x{1:x4}{2} {3} size={4} count={5} bytes={6}",
                        reportId, usagePage, us, kind, reportSize, reportCount, reportSize * reportCount));
                }
            }
            i += itemLen;
        }
        return outp;
    }
}
