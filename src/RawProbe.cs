// RawProbe.cs -- raw HID report dumper for the ATK Compx channels.
//
// Opens EVERY Compx command channel it can find (usagePage 0xFF02 = 2.4G
// receiver, 0xFF04 = mouse body over USB-C) and dumps the full length + hex
// of every report, so two channels can be compared byte by byte.
//
// Usage:  RawProbe.exe [minutes] [cmd1,cmd2,...] [logPath]
//   minutes  how long to listen (default 10)
//   cmds     Compx command ids to query in a loop
//            (default: 4,3,16,18 = battery / online / cid-mid / version)
//   logPath  where to write the log (default: rawprobe.log next to this exe)
//
// NOTE: two readers still compete for the same reports -- stop the tray app
// while probing, otherwise queries steal each other's answers.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AtkTray;

static class RawProbe
{
    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x1;
    const uint FILE_SHARE_WRITE = 0x2;
    const uint OPEN_EXISTING = 3;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, byte[] lpBuffer,
        uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, byte[] lpBuffer,
        uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    static string LogPath = "";
    static object logLock = new object();

    static void Log(string s)
    {
        lock (logLock)
        {
            File.AppendAllText(LogPath, s + "\r\n", new UTF8Encoding(false));
        }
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

    class Channel
    {
        public string Label;
        public string Path;
        public Microsoft.Win32.SafeHandles.SafeFileHandle Read;
        public Microsoft.Win32.SafeHandles.SafeFileHandle Write;
        public bool CanQuery;
    }

    static int Main(string[] args)
    {
        // minutes 可以带小数（0.3 = 18 秒），方便做短时验证
        double minutes = args.Length > 0 ? double.Parse(args[0].Replace(',', '.')) : 10;
        LogPath = args.Length > 2 ? args[2]
                                  : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rawprobe.log");
        if (File.Exists(LogPath)) File.Delete(LogPath);

        byte[] cmds;
        if (args.Length > 1 && args[1].Length > 0)
        {
            List<byte> list = new List<byte>();
            foreach (string s in args[1].Split(','))
            {
                int v;
                if (int.TryParse(s.Trim(), out v)) list.Add((byte)v);
            }
            cmds = list.ToArray();
        }
        else
        {
            cmds = new byte[] {
                AtkDongle.CMD_GET_BATTERY_LEVEL,
                AtkDongle.CMD_GET_WIRELESS_MOUSE_ONLINE,
                AtkDongle.CMD_GET_MOUSE_CID_MID,
                AtkDongle.CMD_GET_MOUSE_VERSION
            };
        }

        Log("== probe start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==");
        foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
        {
            Log(string.Format("dev pid=0x{0:x4} page=0x{1:x4} usage=0x{2:x4} in={3} out={4} feat={5} '{6}'",
                d.Pid, d.UsagePage, d.Usage, d.InLen, d.OutLen, d.FeatLen, d.Product));
        }

        List<Channel> channels = new List<Channel>();
        foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
        {
            // Compx 命令通道：0xFF02 = 2.4G 接收器（17 字节）
            //                   0xFF04 = 鼠标本体（老协议）
            //                   0xFF06 = 鼠标本体（新协议，49 字节收发）
            bool isCompx = (d.UsagePage == AtkDongle.COMPX_USAGE_PAGE
                            || d.UsagePage == AtkDongle.COMPX_MOUSE_USAGE_PAGE
                            || d.UsagePage == 0xFF06)
                           && d.Usage == AtkDongle.COMPX_USAGE && d.InLen >= 17 && d.OutLen >= 17;
            if (!isCompx) continue;

            Channel ch = new Channel();
            ch.Label = "page0x" + d.UsagePage.ToString("x4") + " '" + d.Product + "'";
            // 只在老 Compx 通道上发查询；其它协议层只被动监听
            ch.CanQuery = (d.UsagePage == AtkDongle.COMPX_USAGE_PAGE);
            ch.Path = d.Path;
            ch.Read = CreateFile(d.Path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            ch.Write = CreateFile(d.Path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (ch.Read.IsInvalid) { Log("open read failed " + ch.Label + " err=" + Marshal.GetLastWin32Error()); continue; }
            Log("channel " + ch.Label + "  write=" + (ch.Write.IsInvalid ? "INVALID" : "ok"));
            channels.Add(ch);
        }

        if (channels.Count == 0) { Log("NO COMPX CHANNEL FOUND"); return 1; }

        bool running = true;
        foreach (Channel ch in channels)
        {
            Channel c = ch;
            Thread reader = new Thread(delegate()
            {
                byte[] buf = new byte[128];
                while (running)
                {
                    uint read = 0;
                    try
                    {
                        if (!ReadFile(c.Read, buf, (uint)buf.Length, out read, IntPtr.Zero))
                        {
                            Log(c.Label + "  read failed err=" + Marshal.GetLastWin32Error());
                            break;
                        }
                    }
                    catch { break; }
                    if (read < 2) continue;
                    byte[] rep = new byte[read];
                    Array.Copy(buf, rep, read);
                    Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  [" + c.Label + "]  len=" +
                        read.ToString().PadLeft(3) + "  R" + rep[0].ToString("x2") + "  " + Hex(rep, (int)read));
                    // cmd4 (GetBatteryLevel) 的回帧直接解析出百分比/充电标志/电压，
                    // 便于对比"接收器通道"与"鼠标本体通道"在充电期给出的值
                    if (rep.Length >= 11 && rep[1] == AtkDongle.CMD_GET_BATTERY_LEVEL && rep[2] == 0)
                    {
                        int pct = rep[6];
                        int chg = rep[7];
                        int mv = (rep[8] << 8) | rep[9];
                        Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  >>> 解析: " + c.Label +
                            "  电量=" + pct + "%  充电标志=" + chg +
                            "  电压=" + mv + "mV" +
                            (mv >= 4150 ? "  [电压≥4150mV：充电期走本体通道时属充电端电压派生值；非充电时是满电的真实电压]" : ""));
                    }
                }
            });
            reader.IsBackground = true;
            reader.Start();
        }

        DateTime end = DateTime.Now.AddMinutes(minutes);
        while (DateTime.Now < end)
        {
            foreach (Channel ch in channels)
            {
                if (ch.Write.IsInvalid || !ch.CanQuery) continue;
                foreach (byte c in cmds)
                {
                    if (DateTime.Now >= end) break;
                    byte[] frame = AtkDongle.BuildFrame(c, null, 5);
                    byte[] packet = new byte[AtkDongle.FRAME_SIZE + 1];
                    packet[0] = AtkDongle.COMPX_REPORT_ID;
                    Array.Copy(frame, 0, packet, 1, AtkDongle.FRAME_SIZE);
                    uint w = 0;
                    bool ok = WriteFile(ch.Write, packet, (uint)packet.Length, out w, IntPtr.Zero);
                    Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  [" + ch.Label + "]  >>> TX cmd=" + c +
                        " ok=" + ok + " raw=" + Hex(packet, packet.Length));
                    Thread.Sleep(900);
                }
            }
            Thread.Sleep(3000);
        }

        running = false;
        Log("== probe end " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==");
        return 0;
    }
}
