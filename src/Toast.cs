// Toast.cs —— Windows 原生通知（toast）
//
// 背景（2026-11-23 实测）：Windows 11 26H2 上 NotifyIcon.ShowBalloonTip 已被系统静默丢弃
// （通知库 wpndatabase.db 零写入），原因是没有注册 AppUserModelID。
// 解法：进程设置显式 AUMID + 在开始菜单注册一个带 System.AppUserModel.ID 的快捷方式，
// 然后用 Windows.UI.Notifications 的现代 toast API 发通知。
// 任何一步失败都会回退到经典的 NotifyIcon.ShowBalloonTip。

using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace AtkTray
{
    public static class Toast
    {
        public const string AppId = "ATK.BatteryTray";

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

        static bool _ready;        // AUMID 是否已设置
        static bool _registered;   // 快捷方式是否已注册
        static bool _modernOk;     // 现代 toast 是否可用
        static string _lastError = "";

        /// <summary>启动时调用：设置 AUMID 并注册开始菜单快捷方式</summary>
        public static void Init()
        {
            try
            {
                int hr = SetCurrentProcessExplicitAppUserModelID(AppId);
                _ready = (hr == 0);
            }
            catch (Exception e) { _ready = false; _lastError = e.Message; }
            try
            {
                RegisterShortcut();
                Log.Write("通知注册: AUMID=" + ( _ready ? "OK" : "FAIL") +
                          "  快捷方式=" + ( _registered ? "OK" : "FAIL") );
            }
            catch (Exception e)
            {
                _registered = false;
                _lastError = e.Message;
                Log.Write("通知注册失败: " + e.Message);
            }
        }

        /// <summary>发一条系统通知。返回 true = 现代 toast 已发出</summary>
        /// <param name="logoPath">
        /// 可选：横幅左上角要显示的 PNG（file:// URI）。
        /// 传 null 就用 exe 内嵌的固定应用图标。
        /// </param>
        public static bool Show(string title, string body, string attribution, string logoPath)
        {
            // 自愈：快捷方式丢失/损坏时重新注册一次
            if (!_registered)
            {
                try { RegisterShortcut(); } catch { }
            }
            if (_ready && _registered)
            {
                try
                {
                    string image = "";
                    if (!string.IsNullOrEmpty(logoPath) && File.Exists(logoPath))
                    {
                        // ToastGeneric 的 appLogoOverride 会顶替横幅左上角的 app 图标
                        image = "<image placement=\"appLogoOverride\" hint-crop=\"none\" src=\"" +
                                new Uri(logoPath).AbsoluteUri + "\"/>";
                    }
                    string xml =
                        "<toast><visual><binding template=\"ToastGeneric\">" +
                        "<text>" + Esc(title) + "</text>" +
                        "<text>" + Esc(body) + "</text>" +
                        (string.IsNullOrEmpty(attribution) ? "" : "<text placement=\"attribution\">" + Esc(attribution) + "</text>") +
                        image +
                        "</binding></visual></toast>";
                    XmlDocument doc = new XmlDocument();
                    doc.LoadXml(xml);
                    ToastNotification t = new ToastNotification(doc);
                    ToastNotificationManager.CreateToastNotifier(AppId).Show(t);
                    _modernOk = true;
                    return true;
                }
                catch (Exception e)
                {
                    _lastError = e.Message;
                    Log.Write("现代通知失败，回退气泡: " + e.Message);
                    _modernOk = false;
                }
            }
            return false;
        }

        /// <summary>现代 toast 是否可用（供设置页显示）</summary>
        public static bool ModernAvailable { get { return _modernOk; } }

        /// <summary>进程 AUMID 是否已设置成功</summary>
        public static bool Ready { get { return _ready; } }

        /// <summary>开始菜单快捷方式（AUMID 注册）是否成功</summary>
        public static bool Registered { get { return _registered; } }

        /// <summary>最近一次现代通知的错误信息（无则为空）</summary>
        public static string LastError { get { return _lastError; } }

        static string Esc(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        // ---------- 开始菜单快捷方式 + AUMID 注册 ----------
        static void RegisterShortcut()
        {
            string exe = CurrentExePath();
            if (exe.Length == 0) return;

            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                       "Microsoft", "Windows", "Start Menu", "Programs");
            Directory.CreateDirectory(dir);
            string lnk = Path.Combine(dir, "ATK 电池托盘.lnk");

            // 已经存在、指向同一个 exe、并且 AUMID 确实在里面，就直接复用。
            // 反复重写 .lnk 会让 shell 的 AUMID 缓存失效，toast 反而弹不出来。
            if (File.Exists(lnk) && SameTarget(lnk, exe) && HasAumid(lnk))
            {
                try { File.SetAttributes(lnk, FileAttributes.Archive); } catch { }
                _registered = true;
                return;
            }

            object linkObj = new ShellLinkCoClass();
            IShellLinkW link = (IShellLinkW)linkObj;
            link.SetPath(exe);
            link.SetWorkingDirectory(Path.GetDirectoryName(exe));
            link.SetDescription("ATK 鼠标电量托盘");
            link.SetIconLocation(exe, 0);

            IPropertyStore store = (IPropertyStore)linkObj;
            PROPERTYKEY key = new PROPERTYKEY
            {
                fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                pid = 5
            };
            IntPtr mem = Marshal.StringToCoTaskMemUni(AppId);
            try
            {
                PROPVARIANT pv = new PROPVARIANT();
                pv.vt = 31;            // VT_LPWSTR
                pv.ptr = mem;
                int hr = store.SetValue(ref key, ref pv);
                if (hr != 0)
                    throw new Exception("SetValue(System.AppUserModel.ID) HRESULT=0x" + hr.ToString("X8"));
                int hc = store.Commit();
                if (hc != 0)
                    throw new Exception("Commit HRESULT=0x" + hc.ToString("X8"));
            }
            finally
            {
                Marshal.FreeCoTaskMem(mem);
            }

            int hs = ((IPersistFile)link).Save(lnk, true);
            if (hs != 0)
                throw new Exception("Save HRESULT=0x" + hs.ToString("X8"));

            // 确认 AUMID 真的写进了 .lnk（否则 toast 会被静默丢弃）
            if (!HasAumid(lnk))
                throw new Exception("快捷方式已保存但 System.AppUserModel.ID 未生效");

            // 注意：绝对不能给这个 .lnk 加 Hidden 属性。
            // 隐藏的快捷方式不会被 shell 的 AppResolver 收录，
            // 结果就是 toast 一直被系统静默丢弃（现象：事件日志显示 "is delivered"，
            // 但屏幕上没有横幅，通知中心也是空的）。
            try { File.SetAttributes(lnk, FileAttributes.Archive); } catch { }
            _registered = true;
        }

        /// <summary>读回 .lnk 里的 System.AppUserModel.ID，确认注册成功</summary>
        static bool HasAumid(string lnk)
        {
            try
            {
                object linkObj = new ShellLinkCoClass();
                ((IPersistFile)linkObj).Load(lnk, 0);
                IPropertyStore store = (IPropertyStore)linkObj;
                PROPERTYKEY key = new PROPERTYKEY
                {
                    fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
                    pid = 5
                };
                PROPVARIANT pv;
                if (store.GetValue(ref key, out pv) != 0) return false;
                if (pv.vt != 31 || pv.ptr == IntPtr.Zero) return false;
                string v = Marshal.PtrToStringUni(pv.ptr);
                return string.Equals(v, AppId, StringComparison.Ordinal);
            }
            catch { return false; }
        }

        /// <summary>读出已有快捷方式的目标路径，判断是否指向同一个 exe</summary>
        static bool SameTarget(string lnk, string exe)
        {
            try
            {
                object linkObj = new ShellLinkCoClass();
                ((IPersistFile)linkObj).Load(lnk, 0);
                IShellLinkW link = (IShellLinkW)linkObj;
                StringBuilder sb = new StringBuilder(1024);
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                string target = sb.ToString();
                return target.Length > 0 &&
                       string.Equals(Path.GetFullPath(target), Path.GetFullPath(exe),
                                     StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        static string CurrentExePath()
        {
            try
            {
                string p = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
                return p != null ? p : "";
            }
            catch { return ""; }
        }

        // ---------- COM 互操作 ----------
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLinkCoClass { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("0000010b-0000-0000-C000-000000000046")]
        interface IPersistFile
        {
            void GetClassID(out Guid pClassID);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
            [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
         Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99")]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint cProps);
            [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT propvar);
            [PreserveSig] int Commit();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        // 原生 PROPVARIANT 在 x64 上是 24 字节（联合体里含 16 字节的 DECIMAL），
        // 写成 16 字节会导致 SetValue 静默失败、AUMID 根本没写进 .lnk。
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(2)] public ushort wReserved1;
            [FieldOffset(4)] public ushort wReserved2;
            [FieldOffset(6)] public ushort wReserved3;
            [FieldOffset(8)] public IntPtr ptr;
        }
    }
}
