// ATK F1 Pro (VID_373B) HID 探针 v2
// 编译: csc.exe /nologo /platform:x64 /out:HidProbe.exe HidProbe.cs
// 用法: HidProbe.exe info    -> 只枚举设备信息 (只读)
//       HidProbe.exe probe   -> 枚举 + 协议探测 (会向设备写入查询帧)

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal static class HidProbe
{
    const int DIGCF_PRESENT = 0x02;
    const int DIGCF_DEVICEINTERFACE = 0x10;
    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x1;
    const uint FILE_SHARE_WRITE = 0x2;
    const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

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

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetAttributes(SafeFileHandle HidDeviceObject, ref HIDD_ATTRIBUTES Attributes);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetPreparsedData(SafeFileHandle HidDeviceObject, out IntPtr PreparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_FreePreparsedData(IntPtr PreparsedData);

    [DllImport("hid.dll")]
    static extern int HidP_GetCaps(IntPtr PreparsedData, out HIDP_CAPS Capabilities);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool HidD_GetProductString(SafeFileHandle HidDeviceObject, [Out] char[] Buffer, int BufferLen);

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool HidD_GetManufacturerString(SafeFileHandle HidDeviceObject, [Out] char[] Buffer, int BufferLen);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetFeature(SafeFileHandle HidDeviceObject, byte[] ReportBuffer, int ReportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_SetFeature(SafeFileHandle HidDeviceObject, byte[] ReportBuffer, int ReportBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    class Dev
    {
        public string Path;
        public ushort Vid, Pid;
        public ushort UsagePage, Usage;
        public int InLen, OutLen, FeatLen;
        public string Product = "";
        public string Manufacturer = "";
    }

    class Reader
    {
        public SafeFileHandle Handle;
        public Thread Thread;
        public volatile bool Running = true;
        public Queue<byte[]> Queue = new Queue<byte[]>();
        public object Sync = new object();

        public void Start(int bufSize)
        {
            Thread = new Thread(delegate ()
            {
                byte[] buf = new byte[bufSize];
                while (Running)
                {
                    uint read = 0;
                    bool ok = ReadFile(Handle, buf, (uint)buf.Length, out read, IntPtr.Zero);
                    if (!ok)
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (Running) Console.WriteLine("      [reader] read failed err=" + err);
                        break;
                    }
                    if (read == 0) continue;
                    byte[] r = new byte[read];
                    Array.Copy(buf, r, read);
                    lock (Sync) Queue.Enqueue(r);
                }
            });
            Thread.IsBackground = true;
            Thread.Start();
        }

        public List<byte[]> Drain()
        {
            List<byte[]> list = new List<byte[]>();
            lock (Sync) { while (Queue.Count > 0) list.Add(Queue.Dequeue()); }
            return list;
        }
    }

    static List<Dev> EnumerateSetupApi(ushort wantVid)
    {
        List<Dev> list = new List<Dev>();
        Guid hidGuid;
        HidD_GetHidGuid(out hidGuid);
        IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == IntPtr.Zero) return list;
        int cbSize = IntPtr.Size == 8 ? 8 : 5;
        for (uint i = 0; ; i++)
        {
            IntPtr ifc = Marshal.AllocHGlobal(16);
            Marshal.WriteInt32(ifc, 4);
            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, i, ifc))
            {
                Marshal.FreeHGlobal(ifc);
                break;
            }
            uint required = 0;
            SetupDiGetDeviceInterfaceDetail(devInfo, ifc, IntPtr.Zero, 0, out required, IntPtr.Zero);
            IntPtr detail = Marshal.AllocHGlobal((int)required);
            Marshal.WriteInt32(detail, cbSize);
            if (SetupDiGetDeviceInterfaceDetail(devInfo, ifc, detail, required, out required, IntPtr.Zero))
            {
                string path = ReadAnsiPath(detail);
                Dev d = Describe(path);
                if (d != null && (wantVid == 0 || d.Vid == wantVid)) list.Add(d);
            }
            Marshal.FreeHGlobal(detail);
            Marshal.FreeHGlobal(ifc);
        }
        SetupDiDestroyDeviceInfoList(devInfo);
        return list;
    }

    static List<Dev> EnumerateManual(ushort vid, ushort pid)
    {
        List<Dev> list = new List<Dev>();
        List<string> ids = RegistryHidInstanceIds(vid, pid);
        foreach (string id in ids)
        {
            string path = BuildInterfacePath(id);
            SafeFileHandle h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) continue;
            h.Close();
            Dev d = Describe(path);
            if (d != null) list.Add(d);
        }
        return list;
    }

    static Dev Describe(string path)
    {
        SafeFileHandle h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        Dev d = new Dev();
        d.Path = path;
        HIDD_ATTRIBUTES attr = new HIDD_ATTRIBUTES();
        attr.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
        if (HidD_GetAttributes(h, ref attr))
        {
            d.Vid = attr.VendorID; d.Pid = attr.ProductID;
            IntPtr pp;
            if (HidD_GetPreparsedData(h, out pp))
            {
                HIDP_CAPS caps = new HIDP_CAPS();
                caps.Reserved = new ushort[17];
                if (HidP_GetCaps(pp, out caps) == 0x00110000)
                {
                    d.UsagePage = caps.UsagePage; d.Usage = caps.Usage;
                    d.InLen = caps.InputReportByteLength;
                    d.OutLen = caps.OutputReportByteLength;
                    d.FeatLen = caps.FeatureReportByteLength;
                }
                HidD_FreePreparsedData(pp);
            }
            char[] buf = new char[256];
            if (HidD_GetProductString(h, buf, buf.Length)) d.Product = new string(buf).Trim('\0');
            if (HidD_GetManufacturerString(h, buf, buf.Length)) d.Manufacturer = new string(buf).Trim('\0');
        }
        h.Close();
        return d;
    }

    static List<string> RegistryHidInstanceIds(ushort vid, ushort pid)
    {
        List<string> ids = new List<string>();
        try
        {
            string root = @"SYSTEM\CurrentControlSet\Enum\HID";
            Microsoft.Win32.RegistryKey rootKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root);
            if (rootKey == null) return ids;
            foreach (string devKey in rootKey.GetSubKeyNames())
            {
                if (devKey.IndexOf("VID_" + vid.ToString("x4"), StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (pid != 0 && devKey.IndexOf("PID_" + pid.ToString("x4"), StringComparison.OrdinalIgnoreCase) < 0) continue;
                Microsoft.Win32.RegistryKey dk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root + "\\" + devKey);
                if (dk == null) continue;
                foreach (string inst in dk.GetSubKeyNames()) ids.Add("HID\\" + devKey + "\\" + inst);
                dk.Close();
            }
            rootKey.Close();
        }
        catch (Exception ex) { Console.WriteLine("  [diag] registry enum failed: " + ex.Message); }
        return ids;
    }

    static string BuildInterfacePath(string instanceId)
    {
        string s = instanceId.Replace('\\', '#');
        int idx = s.IndexOf('#');
        string head = s.Substring(0, idx + 1).ToLowerInvariant();
        string tail = s.Substring(idx + 1).ToLowerInvariant();
        return "\\\\?\\" + head + tail + "#{4d1e55b2-f16f-11cf-88cb-001111000030}";
    }

    static string ReadAnsiPath(IntPtr p)
    {
        string s = Marshal.PtrToStringAnsi(p + 4);
        if (s != null && s.StartsWith("\\")) return s;
        string s2 = Marshal.PtrToStringAnsi(p + 8);
        if (s2 != null && s2.StartsWith("\\")) return s2;
        return s ?? "";
    }

    static bool WriteReport(SafeFileHandle h, byte[] data, out int err)
    {
        uint written = 0;
        err = 0;
        bool ok = WriteFile(h, data, (uint)data.Length, out written, IntPtr.Zero);
        if (!ok) { err = Marshal.GetLastWin32Error(); return false; }
        if (written != data.Length) { err = -1; return false; }
        return true;
    }

    static string Hex(byte[] b, int max)
    {
        StringBuilder sb = new StringBuilder();
        int n = Math.Min(max, b.Length);
        for (int i = 0; i < n; i++)
        {
            if (i > 0) sb.Append(' ');
            sb.Append(b[i].ToString("x2"));
        }
        return sb.ToString();
    }

    static byte[] BuildCompxFrame(int commandId, byte[] data, int dataOffset)
    {
        byte[] f = new byte[16];
        f[0] = (byte)commandId;
        f[4] = (byte)(data == null ? 0 : data.Length);
        if (data != null) Array.Copy(data, 0, f, dataOffset, data.Length);
        int sum = 8;
        for (int i = 0; i < 15; i++) sum += f[i];
        f[15] = (byte)(85 - (sum & 255));
        return f;
    }

    static byte[] BuildLegacyFrame(int cmdCode, int commandId, int paramLen, int cmdLen, byte[] data)
    {
        byte[] f = new byte[63];
        f[1] = (byte)cmdCode;
        f[2] = (byte)paramLen;
        f[3] = 0;
        f[4] = 0;
        f[5] = (byte)commandId;
        f[6] = (byte)cmdLen;
        if (data != null) Array.Copy(data, 0, f, 7, Math.Min(data.Length, 63 - 7));
        int sum = 0;
        for (int i = 1; i < 63; i++) sum += f[i];
        f[0] = (byte)(sum & 255);
        return f;
    }

    static void Pump(Reader reader, string tag, int ms)
    {
        Thread.Sleep(ms);
        foreach (byte[] r in reader.Drain())
            Console.WriteLine("      [" + tag + "] in: " + Hex(r, 20) + " (len=" + r.Length + ")");
    }

    static void Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "info";
        Console.WriteLine("== ATK HID probe v2, mode=" + mode + " ==");
        List<Dev> devs = EnumerateSetupApi(0x373B);
        if (devs.Count == 0) devs = EnumerateManual(0x373B, 0);
        Console.WriteLine("found " + devs.Count + " HID interfaces with VID_373B");
        foreach (Dev d in devs)
        {
            Console.WriteLine("--- " + d.Path);
            Console.WriteLine("    PID=0x" + d.Pid.ToString("x4") + "  usagePage=0x" + d.UsagePage.ToString("x4") +
                              " usage=0x" + d.Usage.ToString("x4") +
                              "  in=" + d.InLen + " out=" + d.OutLen + " feat=" + d.FeatLen +
                              "  product='" + d.Product + "' mfr='" + d.Manufacturer + "'");
        }
        if (mode == "info") return;

        foreach (Dev d in devs)
        {
            if (d.InLen == 0 && d.OutLen == 0 && d.FeatLen == 0) continue;
            Console.WriteLine();
            Console.WriteLine("===== probing " + d.Path + " =====");

            SafeFileHandle hw = CreateFile(d.Path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            SafeFileHandle hr = CreateFile(d.Path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (hw.IsInvalid || hr.IsInvalid)
            {
                Console.WriteLine("  open failed w=" + Marshal.GetLastWin32Error());
                continue;
            }
            Reader reader = new Reader();
            reader.Handle = hr;
            reader.Start(d.InLen > 0 ? d.InLen : 32);

            // 找出可写的 output report id
            List<int> outIds = new List<int>();
            if (d.OutLen > 0)
            {
                for (int id = 0; id < 256; id++)
                {
                    byte[] b = new byte[d.OutLen];
                    b[0] = (byte)id;
                    int err;
                    if (WriteReport(hw, b, out err))
                    {
                        outIds.Add(id);
                        if (outIds.Count <= 3) Console.WriteLine("  [outid] id=" + id + " ok");
                    }
                    else if (id < 4 || id == 8 || id == 63) Console.WriteLine("  [outid] id=" + id + " err=" + err);
                }
                Console.WriteLine("  output report ids ok: [" + string.Join(",", outIds.ToArray()) + "]");
            }

            // Compx GetBatteryLevel (cmd=4)
            byte[] frame = BuildCompxFrame(4, null, 5);
            foreach (int id in outIds)
            {
                byte[] buf = new byte[d.OutLen];
                buf[0] = (byte)id;
                Array.Copy(frame, 0, buf, 1, Math.Min(frame.Length, buf.Length - 1));
                int err;
                Console.WriteLine("  [compx] id=" + id + " tx: " + Hex(buf, 20));
                if (WriteReport(hw, buf, out err)) Pump(reader, "compx", 700);
                else Console.WriteLine("    write err=" + err);
            }

            // 固定 report id 8 / 0 兜底
            foreach (int id in new int[] { 8, 0, 63 })
            {
                if (d.OutLen != 17) break;
                byte[] buf = new byte[17];
                buf[0] = (byte)id;
                Array.Copy(frame, 0, buf, 1, 16);
                int err;
                Console.WriteLine("  [compx-fixed] id=" + id + " tx: " + Hex(buf, 20));
                if (WriteReport(hw, buf, out err)) Pump(reader, "compx" + id, 700);
                else Console.WriteLine("    write err=" + err);
            }

            // feature report 探测
            if (d.FeatLen > 0)
            {
                List<int> featIds = new List<int>();
                for (int id = 0; id < 256; id++)
                {
                    byte[] b = new byte[d.FeatLen];
                    b[0] = (byte)id;
                    if (HidD_GetFeature(hw, b, b.Length)) featIds.Add(id);
                }
                Console.WriteLine("  feature ids: [" + string.Join(",", featIds.ToArray()) + "]");
            }

            // legacy GetBatteryLevel (cmd=7)
            foreach (int id in outIds)
            {
                byte[] lf = BuildLegacyFrame(114, 7, 2, 1, null);
                byte[] buf = new byte[d.OutLen];
                buf[0] = (byte)id;
                Array.Copy(lf, 0, buf, 1, Math.Min(lf.Length, buf.Length - 1));
                int err;
                Console.WriteLine("  [legacy] id=" + id + " tx: " + Hex(buf, 16));
                if (WriteReport(hw, buf, out err)) Pump(reader, "legacy", 700);
                else Console.WriteLine("    write err=" + err);
            }

            reader.Running = false;
            hr.Close();
            hw.Close();
        }
        Console.WriteLine("== done ==");
    }
}
