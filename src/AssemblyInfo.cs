// AssemblyInfo.cs —— 程序集版本与元信息
//
// 之前没这个文件，exe 的属性面板里版本全是 0.0.0.0（csc 未指定 /win32res 时的默认值）。
// 加上之后右键 → 属性 → 详细信息 能看到真实版本号。
//
// 版本号约定：主版本.次版本.修订
//   1.0.0 —— 首个可发布版本（托盘图标、电量读取、开机自启）
//   1.1.0 —— Windows 11 原生通知横幅（AUMID 注册 + 现代 toast）、
//            横幅图标随电量变色、电量填充感知压缩、红色阈值 ≤20%、
//            接收器热插拔自动刷新、USB 层充电判据

using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("ATK 鼠标电量托盘")]
[assembly: AssemblyDescription("在 Windows 系统托盘显示 ATK / VXE 2.4G 接收器所连鼠标的电量")]
[assembly: AssemblyProduct("ATK 鼠标电量托盘")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyCopyright("")]
[assembly: AssemblyTrademark("")]

[assembly: AssemblyVersion("1.1.0")]
[assembly: AssemblyFileVersion("1.1.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]
