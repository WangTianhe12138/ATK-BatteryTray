// AtkDongle.cs —— ATK / Compx 2.4G 接收器协议实现 (Windows 原生 HID, 无第三方依赖)
//
// 协议要点 (2026-12-28 起与厂商官方前端源码逐字节核对通过, 见 NOTES.md 4.16):
//   官方出处: ATK V HUB 2.3.40 (atk-v-device-2.3.40.exe) 的 Electron 前端
//             resources/app.asar -> dist/index-*.js 里的 Compx 控制器与 Battery 帧类。
//   * 设备: VID_373B (ATK/Compx) 复合设备, 其中 MI_01&COL05 集合 (usagePage=0xFF02 usage=0x0002)
//     是厂商命令通道: InputReport=17 / OutputReport=17 字节。
//   * 帧格式: [0]=ReportID(8) + 16 字节 Compx 帧
//       Compx 帧: [0]=命令号 [1]=命令状态 [2..3]=地址 [4]=数据长度 [5..14]=数据 [15]=校验和
//       校验和   : checksum = 85 - ((8 + sum(frame[0..14])) & 255)   (8 = ReportID)
//       —— 与官方 ConfiguratorReport.toUint8Array() 的算法完全一致
//   * 鼠标电量: 命令 4 (GetBatteryLevel) -> 官方 Battery 类字段:
//                frame[5]=batteryLevel(百分比) frame[6]=batteryCharge(充电标志, 0=放电 1=充电)
//                frame[7..8]=batteryVoltage(大端 mV)
//   * 鼠标在线: 命令 3 (GetWirelessMouseOnline) -> frame[5]=鼠标在线状态, [6..8]=RF id
//   * 鼠标版本: 命令 18 (GetMouseVersion) -> frame[5..6]=版本号
//   * 鼠标型号: 命令 16 (GetMouseCIDMID) -> frame[5]=cid frame[6]=mid
//   * 官方命令号表 (其余): 1=DownLoadData 2=DownLoadDriverStatus 5/6=配对 7/8=EEPROM
//     9=恢复出厂 13=进入USB升级模式 14/15=配置文件 20..25=RGB/远距离模式/接收器灯
//     90=升级错误状态 91=升级状态

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AtkTray
{
    public class AtkDeviceInfo
    {
        public string Path;
        public ushort Vid, Pid;
        public ushort UsagePage, Usage;
        public int InLen, OutLen, FeatLen;
        public string Product = "";
        public string Manufacturer = "";
    }

    public class BatteryInfo
    {
        public bool Ok;
        public int Percent;        // 电量百分比
        public int LevelCode;      // 原始等级码 (0..N)
        public int VoltageMv;      // 电池电压 (mV)
        public bool Charging;
        public int RemainingMinutes;
        public string Raw = "";
        /// <summary>这帧数据被读到的时刻（用于识别是不是过期的缓存值）</summary>
        public DateTime Timestamp = DateTime.MinValue;
    }

    /// <summary>ATK 2.4G 接收器（Compx 协议）通讯通道</summary>
    public class AtkDongle : IDisposable
    {
        public const ushort ATK_VID = 0x373B;
        public const ushort COMPX_USAGE_PAGE = 0xFF02;      // 2.4G 接收器通道
        public const ushort COMPX_USAGE = 0x0002;
        public const ushort COMPX_MOUSE_USAGE_PAGE = 0xFF04; // 鼠标本体(有线/直连)通道
        public const ushort COMPX_MOUSE_USAGE = 0x0002;
        public const byte COMPX_REPORT_ID = 8;
        public const int FRAME_SIZE = 16;

        // Compx 命令号
        public const byte CMD_GET_WIRELESS_MOUSE_ONLINE = 3;
        public const byte CMD_GET_BATTERY_LEVEL = 4;
        public const byte CMD_REPORT_MOUSE_STATUS = 10;
        public const byte CMD_GET_MOUSE_CID_MID = 16;
        public const byte CMD_GET_MOUSE_VERSION = 18;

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

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, uint MemberIndex, IntPtr DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        static extern bool SetupDiGetDeviceRegistryProperty(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
            uint Property, out uint PropertyRegDataType, IntPtr PropertyBuffer, uint PropertyBufferSize,
            out uint RequiredSize);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNode(out int devInst, string deviceId, int flags);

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

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool ReadFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

        SafeFileHandle _write;
        SafeFileHandle _read;
        Thread _reader;
        volatile bool _running;
        readonly object _sync = new object();
        readonly Dictionary<byte, byte[]> _pending = new Dictionary<byte, byte[]>();
        byte[] _lastPush;
        DateTime _pushTime = DateTime.MinValue;
        long _pushCounter;
        long _pushSeq;
        public AtkDeviceInfo Device;
        public Action<string> LogHandler;
        public event Action<string> Log
        {
            add { LogHandler += value; }
            remove { LogHandler -= value; }
        }

        AtkDongle(AtkDeviceInfo dev)
        {
            Device = dev;
            IsDongle = dev != null && dev.Product != null &&
                       dev.Product.IndexOf("dongle", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// 当前通道连的是 2.4G 接收器，还是鼠标本体（插 USB-C 时以独立设备枚举）。
        /// </summary>
        /// <remarks>
        /// 判别依据：接收器的产品名里带 "Dongle"（"ATK Mouse 1K Dongle"、
        /// "Wireless mouse 8k dongle-U"…），鼠标本体则是型号名（"ATK F1 PRO"…）。
        /// <para>
        /// 为什么必须分清：2026-12-25 实测，鼠标本体也会枚举出一条自己的
        /// usagePage=0xFF02 的 Compx 通道，但它 cmd4 的电量字节**不跟随真实容量**
        /// （满电 4.23V 时仍报 95%，且 40 分钟不动），只有接收器给的才是真值。
        /// </para>
        /// </remarks>
        public bool IsDongle { get; private set; }

        // ---------- 设备枚举 ----------
        public static List<AtkDeviceInfo> EnumerateAll()
        {
            List<AtkDeviceInfo> list = new List<AtkDeviceInfo>();
            foreach (AtkDeviceInfo d in EnumerateSetupApi()) list.Add(d);
            if (list.Count == 0) foreach (AtkDeviceInfo d in EnumerateRegistry()) list.Add(d);
            return list;
        }

        static List<AtkDeviceInfo> EnumerateSetupApi()
        {
            List<AtkDeviceInfo> list = new List<AtkDeviceInfo>();
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, 0x02 | 0x10);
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
                    AtkDeviceInfo d = Describe(ReadAnsiPath(detail));
                    if (d != null && d.Vid == ATK_VID) list.Add(d);
                }
                Marshal.FreeHGlobal(detail);
                Marshal.FreeHGlobal(ifc);
            }
            SetupDiDestroyDeviceInfoList(devInfo);
            return list;
        }

        // 通过注册表 HKLM\SYSTEM\CurrentControlSet\Enum\HID 拿到实例 ID 再拼出接口路径
        static List<AtkDeviceInfo> EnumerateRegistry()
        {
            List<AtkDeviceInfo> list = new List<AtkDeviceInfo>();
            List<string> ids = new List<string>();
            try
            {
                string root = @"SYSTEM\CurrentControlSet\Enum\HID";
                Microsoft.Win32.RegistryKey rootKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root);
                if (rootKey == null) return list;
                foreach (string devKey in rootKey.GetSubKeyNames())
                {
                    if (devKey.IndexOf("VID_" + ATK_VID.ToString("x4"), StringComparison.OrdinalIgnoreCase) < 0) continue;
                    Microsoft.Win32.RegistryKey dk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root + "\\" + devKey);
                    if (dk == null) continue;
                    foreach (string inst in dk.GetSubKeyNames()) ids.Add("HID\\" + devKey + "\\" + inst);
                    dk.Close();
                }
                rootKey.Close();
            }
            catch { }
            foreach (string id in ids)
            {
                string path = BuildInterfacePath(id);
                SafeFileHandle h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (h.IsInvalid) continue;
                h.Close();
                AtkDeviceInfo d = Describe(path);
                if (d != null && d.Vid == ATK_VID) list.Add(d);
            }
            return list;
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

        static AtkDeviceInfo Describe(string path)
        {
            SafeFileHandle h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return null;
            AtkDeviceInfo d = new AtkDeviceInfo();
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

        /// <summary>打开 ATK 设备的 Compx 命令通道</summary>
        /// <remarks>
        /// 优先使用鼠标本体通道 (usagePage=0xFF04)：鼠标插 USB-C 充电时会以独立设备枚举，
        /// 此时只有直连鼠标才能读到电量与充电状态。
        /// 没有本体通道时回退到 2.4G 接收器通道 (usagePage=0xFF02)；
        /// <b>同一个 usagePage=0xFF02 上，接收器优先于鼠标本体</b> ——
        /// 鼠标插着 USB-C 时它也会枚举出一条自己的 FF02 通道，但那条通道的电量字节
        /// 不可信（2026-12-25 实测：满电时仍报 95%），详见 <see cref="IsDongle"/>。
        /// </remarks>
        public static AtkDongle Open()
        {
            // 1) 鼠标本体通道优先（有线直连 / 充电态）
            foreach (AtkDeviceInfo d in EnumerateAll())
            {
                if (d.UsagePage == COMPX_MOUSE_USAGE_PAGE && d.Usage == COMPX_MOUSE_USAGE &&
                    d.OutLen >= 17 && d.InLen >= 17)
                {
                    AtkDongle dongle = new AtkDongle(d);
                    if (dongle.Connect()) return dongle;
                    dongle.Dispose();
                }
            }
            // 2) usagePage=0xFF02：接收器优先，鼠标本体留作兜底
            AtkDongle fallback = null;
            foreach (AtkDeviceInfo d in EnumerateAll())
            {
                if (d.UsagePage != COMPX_USAGE_PAGE || d.Usage != COMPX_USAGE ||
                    d.OutLen < 17 || d.InLen < 17) continue;
                AtkDongle dongle = new AtkDongle(d);
                if (!dongle.Connect()) { dongle.Dispose(); continue; }
                if (dongle.IsDongle) return dongle;      // 2.4G 接收器：电量是权威值
                if (fallback == null) fallback = dongle;  // 鼠标本体：先留着
                else dongle.Dispose();
            }
            return fallback;
        }

        /// <summary>当前连接的是鼠标本体(直连)还是 2.4G 接收器</summary>
        public bool IsDirectMouse
        {
            get { return Device != null && Device.UsagePage == COMPX_MOUSE_USAGE_PAGE; }
        }

        /// <summary>枚举结果排序后的稳定签名，用于判断设备集合是否真的变了</summary>
        public static string DevicesSignature()
        {
            List<string> keys = new List<string>();
            foreach (AtkDeviceInfo d in EnumerateAll())
            {
                keys.Add("PID=0x" + d.Pid.ToString("x4") +
                         " up=0x" + d.UsagePage.ToString("x4") +
                         " u=0x" + d.Usage.ToString("x4") +
                         " in=" + d.InLen + " out=" + d.OutLen + " feat=" + d.FeatLen);
            }
            keys.Sort(StringComparer.Ordinal);
            return string.Join("|", keys.ToArray());
        }

        /// <summary>
        /// 鼠标本体是否以"有线模式"(USB-C 直连)枚举出来。
        /// </summary>
        /// <remarks>
        /// 实测依据（2026-11-20）：
        /// 插上带数据的 USB-C 线时鼠标会以 PID 1014 独立枚举成 USB 复合设备，
        /// 即"插着 USB-C"就等于"正在充电"。
        /// <para>
        /// （2026-12-25 更正）这里曾写过"电量从 95% 涨到 100%，约 1.25%/分钟"，
        /// 那是**误读**：那 95% 是充电端电压派生值，不是剩余容量 —— 详见 NOTES 4.11。
        /// 真正的充电标志在鼠标本体通道的 frame[6]（充电时 =1），接收器上恒为 0。
        /// </para>
        /// </remarks>
        public static bool IsWiredMousePresent()
        {
            return IsUsbDevicePresent("VID_373B&PID_1014");
        }

        /// <summary>
        /// 是否存在"插上了 USB 但读不到设备描述符"的节点
        /// （Windows 生成 VID_0000&amp;PID_0002 占位符）。
        /// </summary>
        /// <remarks>
        /// 用在"charge-only 线给鼠标充电"的场景：这种线只有电源没有 D+/D-，
        /// 鼠标在充电但完全不以 VID_373B&amp;PID_1014 枚举，只留下这个失败节点
        /// （实测 2026-11-19 15:46:41 插线瞬间就出现）。
        /// 它不是 ATK 专属节点，所以调用方还要结合"鼠标在 2.4G 上有响应"一起判断。
        /// </remarks>
        public static bool IsUsbEnumerationFailedPresent()
        {
            return IsUsbDevicePresent("VID_0000&PID_0002");
        }

        /// <summary>2.4G 接收器（VID_373B&amp;PID_101A）当前是否在线</summary>
        public static bool IsReceiverPresent()
        {
            return IsUsbDevicePresent("VID_373B&PID_101A");
        }

        /// <summary>
        /// 取当前在线的"USB 描述符读取失败"节点信息（实例号 @ 端口位置），没有则返回空串。
        /// 仅用于日志诊断。
        /// </summary>
        public static string GetUsbFailedNodeInfo()
        {
            string inst, loc;
            if (!FindOnlineUsbInstance("VID_0000&PID_0002", out inst, out loc)) return "";
            return "USB\\VID_0000&PID_0002\\" + inst + (loc.Length > 0 ? " @ " + loc : "");
        }

        /// <summary>
        /// 取 ATK 设备（2.4G 接收器 PID_101A / 有线鼠标 PID_1014）当前在线实例的端口位置，
        /// 多个实例用 ';' 分隔。没有则返回空串。
        /// </summary>
        public static string GetAtkDeviceLocations()
        {
            string a = "";
            string inst, loc;
            if (FindOnlineUsbInstance("VID_373B&PID_101A", out inst, out loc)) a = loc;
            if (FindOnlineUsbInstance("VID_373B&PID_1014", out inst, out loc))
                a = a.Length > 0 ? a + ";" + loc : loc;
            return a;
        }

        /// <summary>在指定 VID&PID 下找第一个"当前在线"的设备实例，并取它的端口位置</summary>
        static bool FindOnlineUsbInstance(string vidPid, out string inst, out string location)
        {
            inst = "";
            location = "";
            try
            {
                string root = @"SYSTEM\CurrentControlSet\Enum\USB\" + vidPid;
                using (Microsoft.Win32.RegistryKey rk =
                       Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root))
                {
                    if (rk == null) return false;
                    foreach (string name in rk.GetSubKeyNames())
                    {
                        string devId = "USB\\" + vidPid + "\\" + name;
                        int devInst;
                        if (CM_Locate_DevNode(out devInst, devId, 0) != 0) continue;  // 幽灵节点
                        inst = name;
                        try
                        {
                            object v = rk.GetValue(name + "\\LocationInformation");
                            if (v != null) location = Convert.ToString(v);
                        }
                        catch { }
                        return true;
                    }
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>某个 USB VID&PID 的设备实例当前是否有"在线"的</summary>
        static bool IsUsbDevicePresent(string vidPid)
        {
            try
            {
                string root = @"SYSTEM\CurrentControlSet\Enum\USB\" + vidPid;
                using (Microsoft.Win32.RegistryKey rk =
                       Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root))
                {
                    if (rk == null) return false;
                    foreach (string inst in rk.GetSubKeyNames())
                    {
                        // CM_Locate_DevNode 只在设备**当前在线**时返回 CR_SUCCESS(0)，
                        // 幽灵节点返回 CR_NO_SUCH_DEVNODE(0xD0000034)
                        string devId = "USB\\" + vidPid + "\\" + inst;
                        int devInst;
                        if (CM_Locate_DevNode(out devInst, devId, 0) == 0) return true;
                    }
                }
                return false;
            }
            catch { return false; }
        }

        /// <summary>按指定路径打开 Compx 命令通道</summary>
        public static AtkDongle Open(string path)
        {
            AtkDeviceInfo dev = new AtkDeviceInfo();
            dev.Path = path;
            AtkDongle dongle = new AtkDongle(dev);
            if (dongle.Connect()) return dongle;
            dongle.Dispose();
            return null;
        }

        bool Connect()
        {
            _write = CreateFile(Device.Path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (_write.IsInvalid) return false;
            _read = CreateFile(Device.Path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (_read.IsInvalid) return false;
            _running = true;
            _reader = new Thread(ReadLoop);
            _reader.IsBackground = true;
            _reader.Start();
            return true;
        }

        void ReadLoop()
        {
            byte[] buf = new byte[64];
            while (_running)
            {
                uint read = 0;
                try
                {
                    if (!ReadFile(_read, buf, (uint)buf.Length, out read, IntPtr.Zero))
                    {
                        if (_running) WriteLog("读失败 err=" + Marshal.GetLastWin32Error());
                        break;
                    }
                }
                catch { break; }
                if (read < 2) continue;
                byte[] frame = new byte[read];
                Array.Copy(buf, frame, read);
                Dispatch(frame);
            }
        }

        void Dispatch(byte[] report)
        {
            // report: [0]=ReportID, [1..16]=Compx 帧
            if (report.Length < FRAME_SIZE + 1) return;
            byte[] frame = new byte[FRAME_SIZE];
            Array.Copy(report, 1, frame, 0, FRAME_SIZE);
            byte cmd = frame[0];

            lock (_sync)
            {
                // 1) 有匹配中的请求 -> 直接作为该请求的响应
                if (_pending.ContainsKey(cmd))
                {
                    _pending[cmd] = frame;
                    Monitor.PulseAll(_sync);
                    return;
                }
                // 2) 设备主动上报 (例如电量变化时主动推 GetBatteryLevel)
                if (cmd == CMD_GET_BATTERY_LEVEL && frame[1] == 0)
                {
                    _lastPush = frame;
                    _pushTime = DateTime.Now;
                    _pushCounter++;
                    Monitor.PulseAll(_sync);
                    Action<BatteryInfo> h = BatteryPushed;
                    if (h != null)
                    {
                        try { h(ParseBattery(frame)); } catch { }
                    }
                    return;
                }
                // 3) 设备主动推 GetWirelessMouseOnline：鼠标睡眠/唤醒时上报在线状态
                //    [5]=在线状态(1=在线)  [6..8]=RF id
                if (cmd == CMD_GET_WIRELESS_MOUSE_ONLINE && frame[1] == 0)
                {
                    _lastOnline = frame[5] == 1;
                    Monitor.PulseAll(_sync);
                    Action<bool> oh = OnlinePushed;
                    if (oh != null)
                    {
                        try { oh(_lastOnline); } catch { }
                    }
                    return;
                }
                // 4) ReportMouseStatus：设备自发上报的鼠标状态，频率高且内容重复
                //    只在内容变化时记一条，避免刷屏
                if (cmd == CMD_REPORT_MOUSE_STATUS)
                {
                    string hex = Hex(frame);
                    if (hex != _lastStatusFrame)
                    {
                        _lastStatusFrame = hex;
                        WriteLog("鼠标状态上报 cmd=10 " + hex);
                    }
                    return;
                }
            }
            WriteLog("收到未匹配回帧 cmd=" + cmd + " " + Hex(frame));
        }

        /// <summary>设备主动上报鼠标在线状态时触发（睡眠/唤醒会推 cmd3）</summary>
        public event Action<bool> OnlinePushed;

        /// <summary>最近一次由设备推送的鼠标在线状态</summary>
        public bool LastOnline
        {
            get { lock (_sync) return _lastOnline; }
        }

        bool _lastOnline;
        string _lastStatusFrame = "";

        /// <summary>设备最近一次主动推送电量帧的时刻（没有推送过则返回 MinValue）</summary>
        public DateTime LastPushTime
        {
            get { lock (_sync) return _pushTime; }
        }

        /// <summary>设备主动推送电量帧时触发（用于快速响应充电/电量变化）</summary>
        public event Action<BatteryInfo> BatteryPushed;

        /// <summary>最近一次由设备主动推送的电量帧（没有则为 null）</summary>
        public byte[] LastPushedBattery
        {
            get { lock (_sync) return _lastPush; }
        }

        void WriteLog(string s)
        {
            Action<string> h = LogHandler;
            if (h != null) h(s);
        }

        int _badSumCount;

        /// <summary>校验和不对的帧：数据不可信，只记前几条避免刷屏</summary>
        void NoteBadChecksum(byte[] frame)
        {
            _badSumCount++;
            if (_badSumCount <= 5)
                WriteLog("帧校验和错误（该读数不可信，已丢弃）: cmd=" +
                         (frame != null && frame.Length > 0 ? frame[0].ToString() : "?") +
                         " " + Hex(frame) + "  累计=" + _badSumCount);
        }

        /// <summary>发送一条 Compx 命令并等待回帧</summary>
        /// <remarks>
        /// 鼠标休眠时接收器不会立刻回应电量类命令（需要先通过 2.4G 唤醒鼠标），
        /// 实测首次唤醒可能要 2 秒以上。策略：单次等待较短（默认 2.5 秒），
        /// 失败后重试 2 次，但整体不阻塞 UI 太久——托盘另有"最近一次有效值"兜底。
        /// </remarks>
        public byte[] Command(byte cmd, int timeoutMs = 2500)
        {
            byte[] frame = BuildFrame(cmd, null, 5);
            byte[] packet = new byte[FRAME_SIZE + 1];
            packet[0] = COMPX_REPORT_ID;
            Array.Copy(frame, 0, packet, 1, FRAME_SIZE);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                // 先记录推送基准，再写帧 —— 顺序反了会漏掉"写帧前刚到的推送"
                lock (_sync)
                {
                    _pending[cmd] = null;
                    _pushSeq = _pushCounter;
                }
                uint written = 0;
                if (!WriteFile(_write, packet, (uint)packet.Length, out written, IntPtr.Zero))
                {
                    WriteLog("写失败 err=" + Marshal.GetLastWin32Error());
                    return null;
                }
                lock (_sync)
                {
                    int waited = 0;
                    // 设备可能主动推送同命令的帧 —— 收到推送也视为本次查询完成
                    while (waited < timeoutMs)
                    {
                        if (_pending.ContainsKey(cmd) && _pending[cmd] != null)
                        {
                            byte[] r = _pending[cmd];
                            _pending.Remove(cmd);
                            return r;
                        }
                        if (cmd == CMD_GET_BATTERY_LEVEL && _lastPush != null && _pushSeq != _pushCounter)
                        {
                            byte[] r = _lastPush;
                            _pending.Remove(cmd);
                            return r;
                        }
                        Monitor.Wait(_sync, 50);
                        waited += 50;
                    }
                    _pending.Remove(cmd);
                }
                // 第一次可能是"鼠标正在唤醒"，稍等再试
                Thread.Sleep(150);
            }
            return null;
        }

        /// <summary>构造 16 字节 Compx 帧</summary>
        public static byte[] BuildFrame(byte cmd, byte[] data, int dataOffset)
        {
            byte[] f = new byte[FRAME_SIZE];
            f[0] = cmd;
            if (data != null)
            {
                f[4] = (byte)data.Length;
                Array.Copy(data, 0, f, dataOffset, Math.Min(data.Length, FRAME_SIZE - dataOffset));
            }
            int sum = COMPX_REPORT_ID;
            for (int i = 0; i < FRAME_SIZE - 1; i++) sum += f[i];
            f[FRAME_SIZE - 1] = (byte)(85 - (sum & 255));
            return f;
        }

        /// <summary>按官方公式计算 16 字节 Compx 帧的校验和（官方: ConfiguratorReport.toUint8Array）</summary>
        public static byte CalcChecksum(byte[] frame)
        {
            int sum = COMPX_REPORT_ID;
            for (int i = 0; i < FRAME_SIZE - 1; i++) sum += frame[i];
            return (byte)(85 - (sum & 255));
        }

        /// <summary>
        /// 校验收到的帧。官方算法已知（checksum = 85 - ((8 + sum(frame[0..14])) & 255)），
        /// 校验不过说明这一帧在链路上被破坏或不是本协议帧，数据不可信。
        /// </summary>
        public static bool VerifyChecksum(byte[] frame)
        {
            if (frame == null || frame.Length < FRAME_SIZE) return false;
            return frame[FRAME_SIZE - 1] == CalcChecksum(frame);
        }

        /// <summary>查询电池信息</summary>
        public BatteryInfo GetBattery()
        {
            BatteryInfo info = new BatteryInfo();
            byte[] r = Command(CMD_GET_BATTERY_LEVEL);
            if (r == null)
            {
                // 主动查询超时，回退到设备最近主动推送的电量帧
                r = LastPushedBattery;
                if (r == null) return info;
            }
            info.Raw = Hex(r);
            bool badSum = !VerifyChecksum(r);
            if (badSum) NoteBadChecksum(r);
            info.Ok = r[1] == 0 && !badSum;             // commandStatus == 0 表示成功；校验和必须正确
            // 帧结构: [0]=命令 [1]=状态 [2..3]=地址 [4]=有效数据长度 [5]=数据区...
            // 官方 Compx 映射 (Bi 类): batteryLevel=frame[5], batteryCharge=frame[6], 电压=frame[7..8]
            // chargingStatus 在官方前端叫 batteryCharge，取值同 Bs={discharging:0, charging:1}
            info.Percent = r[5];                       // 电量百分比
            info.Charging = r[6] != 0;                 // 充电标志 (0=放电, 1=充电)
            info.VoltageMv = (r[7] << 8) | r[8];       // 电压(大端 mV)
            info.LevelCode = r[6];
            info.Timestamp = DateTime.Now;
            return info;
        }

        /// <summary>
        /// 读取电量：优先用设备主动推送的帧（最新），否则主动查询。
        /// 设备在电量/充电状态变化时会主动上报，这种方式最快且不会打断设备。
        /// </summary>
        public BatteryInfo GetBatteryFresh()
        {
            byte[] push = LastPushedBattery;
            if (push != null)
            {
                BatteryInfo i = ParseBattery(push);
                i.Timestamp = LastPushTime;   // 推送帧带真实时间戳，用于识别过期缓存
                return i;
            }
            return GetBattery();
        }

        /// <summary>读取电量：先看推送缓存，没有再主动查询（查询后不清缓存）</summary>
        public BatteryInfo GetBatteryCached()
        {
            byte[] push = LastPushedBattery;
            if (push != null && DateTime.Now - _pushTime < TimeSpan.FromMinutes(10))
            {
                BatteryInfo i = ParseBattery(push);
                i.Timestamp = _pushTime;
                return i;
            }
            return GetBattery();
        }

        BatteryInfo ParseBattery(byte[] r)
        {
            BatteryInfo info = new BatteryInfo();
            if (r == null || r.Length < 9) return info;
            info.Raw = Hex(r);
            bool badSum = !VerifyChecksum(r);
            if (badSum) NoteBadChecksum(r);
            info.Ok = r[1] == 0 && !badSum;
            info.Percent = r[5];
            info.Charging = r[6] != 0;
            info.VoltageMv = (r[7] << 8) | r[8];
            info.LevelCode = r[6];
            info.Timestamp = DateTime.Now;
            return info;
        }

        /// <summary>查询 2.4G 鼠标是否在线</summary>
        public bool GetMouseOnline(out int status, out string rfId)
        {
            status = 0; rfId = "";
            byte[] r = Command(CMD_GET_WIRELESS_MOUSE_ONLINE, 1500);
            if (r == null) return false;
            if (!VerifyChecksum(r)) { NoteBadChecksum(r); return false; }
            status = r[5];
            rfId = r[6].ToString("x2") + r[7].ToString("x2") + r[8].ToString("x2");
            return true;
        }

        /// <summary>查询鼠标固件版本</summary>
        public string GetMouseVersion()
        {
            byte[] r = Command(CMD_GET_MOUSE_VERSION, 1500);
            if (r == null) return "";
            if (!VerifyChecksum(r)) { NoteBadChecksum(r); return ""; }
            return r[5].ToString("x") + "." + r[6].ToString("x2");
        }

        /// <summary>查询鼠标型号（cid/mid -> 官方型号名）</summary>
        public string GetMouseModel(out int cid, out int mid)
        {
            cid = 0; mid = 0;
            byte[] r = Command(CMD_GET_MOUSE_CID_MID, 1500);
            if (r == null) return "";
            if (!VerifyChecksum(r)) { NoteBadChecksum(r); return ""; }
            cid = r[5];
            mid = r[6];
            return AtkModels.Resolve(cid, mid);
        }

        public static string Hex(byte[] b)
        {
            if (b == null) return "";
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < b.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(b[i].ToString("x2"));
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            _running = false;
            try { if (_read != null && !_read.IsInvalid) _read.Close(); } catch { }
            try { if (_write != null && !_write.IsInvalid) _write.Close(); } catch { }
        }
    }
}
