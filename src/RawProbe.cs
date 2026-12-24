// RawProbe.cs -- raw HID report dumper for the ATK Compx receiver channel.
// Dumps EVERY report (full length + hex) so we can see whether the device
// sends longer reports (e.g. the 63-byte "H" transport) that the tray app
// truncates to 16 bytes.
//
// Usage:  RawProbe.exe [minutes] [cmd1,cmd2,...] [logPath]
//   minutes  how long to listen (default 10)
//   cmds     Compx command ids to query in a loop
//            (default: 4,3,16,18 = battery / online / cid-mid / version)
//   logPath  where to write the log (default: rawprobe.log next to this exe)
//
// NOTE: it opens the receiver with FILE_SHARE_READ|WRITE, but two readers
// still compete for the same reports -- stop the tray app while probing,
// otherwise queries will steal each other's answers.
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

    static int Main(string[] args)
    {
        int minutes = args.Length > 0 ? int.Parse(args[0]) : 10;
        // log path: 3rd arg, or "rawprobe.log" next to this exe
        LogPath = args.Length > 2 ? args[2]
                                  : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "rawprobe.log");
        if (File.Exists(LogPath)) File.Delete(LogPath);

        Log("== probe start " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==");
        foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
        {
            Log(string.Format("dev pid=0x{0:x4} page=0x{1:x4} usage=0x{2:x4} in={3} out={4} feat={5} '{6}'",
                d.Pid, d.UsagePage, d.Usage, d.InLen, d.OutLen, d.FeatLen, d.Product));
        }

        string path = null;
        foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
        {
            if (d.UsagePage == AtkDongle.COMPX_USAGE_PAGE && d.Usage == AtkDongle.COMPX_USAGE
                && d.InLen >= 17 && d.OutLen >= 17) { path = d.Path; break; }
        }
        if (path == null) { Log("NO CHANNEL FOUND"); return 1; }
        Log("channel path = " + path);

        var hRead = CreateFile(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (hRead.IsInvalid) { Log("open read failed err=" + Marshal.GetLastWin32Error()); return 1; }
        var hWrite = CreateFile(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        Log("write handle = " + (hWrite.IsInvalid ? "INVALID" : "ok"));

        bool running = true;
        Thread reader = new Thread(delegate()
        {
            byte[] buf = new byte[128];
            while (running)
            {
                uint read = 0;
                try
                {
                    if (!ReadFile(hRead, buf, (uint)buf.Length, out read, IntPtr.Zero))
                    {
                        Log("read failed err=" + Marshal.GetLastWin32Error());
                        break;
                    }
                }
                catch { break; }
                if (read < 2) continue;
                byte[] rep = new byte[read];
                Array.Copy(buf, rep, read);
                string stamp = DateTime.Now.ToString("HH:mm:ss.fff");
                string tag = rep[0] == AtkDongle.COMPX_REPORT_ID ? "R" + rep[0].ToString("x2") : "R" + rep[0].ToString("x2");
                Log(stamp + "  len=" + read.ToString().PadLeft(3) + "  " + tag + "  " + Hex(rep, (int)read));
            }
        });
        reader.IsBackground = true;
        reader.Start();

        // query thread: send the same commands the tray app sends, so we can
        // compare matched responses against unsolicited pushes
        Thread querier = new Thread(delegate()
        {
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
            DateTime end = DateTime.Now.AddMinutes(minutes);
            while (DateTime.Now < end)
            {
                foreach (byte c in cmds)
                {
                    if (DateTime.Now >= end) break;
                    byte[] frame = AtkDongle.BuildFrame(c, null, 5);
                    byte[] packet = new byte[AtkDongle.FRAME_SIZE + 1];
                    packet[0] = AtkDongle.COMPX_REPORT_ID;
                    Array.Copy(frame, 0, packet, 1, AtkDongle.FRAME_SIZE);
                    uint w = 0;
                    bool ok = WriteFile(hWrite, packet, (uint)packet.Length, out w, IntPtr.Zero);
                    Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  >>> TX cmd=" + c + " ok=" + ok + " raw=" + Hex(packet, packet.Length));
                    Thread.Sleep(1200);
                }
                Thread.Sleep(8000);
            }
        });
        querier.IsBackground = true;
        querier.Start();

        Thread.Sleep(minutes * 60 * 1000);
        running = false;
        Log("== probe end " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==");
        return 0;
    }
}
