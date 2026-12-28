// ChannelSweep.cs -- 暴力扫描 0xFF04(feature report) 与 0xFF06(48 字节) 两条通道。
//
// 背景（NOTES.md 4.13/4.14）：
//   0xFF06 在厂商前端 JS 里 0 次出现，厂商那套 63 字节 H 帧在 48 字节载荷下全无应答，
//   所以帧格式要自己逆。这里做两件事：
//     ff04 : 0xFF04 集合只有 8 字节 feature report。逐个 report id 与逐个"命令字节"试，
//            看设备会不会回一帧（厂商的 feature 传输把请求码放在第 0 字节）。
//     ff06 : 按多种候选帧布局 × 0..255 的命令值穷举，谁让设备回话就用谁。
//
// 用法: ChannelSweep.exe ff04 | ff06 [命令起始值] [命令结束值]
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AtkTray;

static class ChannelSweep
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
        uint nNumberOfBytesToRead, out uint nNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(Microsoft.Win32.SafeHandles.SafeFileHandle hFile, byte[] lpBuffer,
        uint nNumberOfBytesToWrite, out uint nNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_SetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle hDevice,
        byte ReportId, byte[] ReportBuffer, int ReportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetFeature(Microsoft.Win32.SafeHandles.SafeFileHandle hDevice,
        byte ReportId, byte[] ReportBuffer, int ReportBufferLength);

    static string LogPath = "";
    static object logLock = new object();
    static volatile int _rxCount;

    static void Log(string s)
    {
        lock (logLock)
        {
            File.AppendAllText(LogPath, s + "\r\n", new UTF8Encoding(false));
            Console.WriteLine(s);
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

    static AtkDeviceInfo Find(ushort page)
    {
        foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
            if (d.UsagePage == page) return d;
        return null;
    }

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "ff06";
        int from = args.Length > 1 ? int.Parse(args[1]) : 0;
        int to = args.Length > 2 ? int.Parse(args[2]) : 255;
        LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sweep_" + mode + ".log");
        try { File.Delete(LogPath); } catch { }
        Log("== sweep " + mode + " " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==");

        if (mode == "ff04") return SweepFf04(from, to);
        if (mode == "cc") return SweepCmdCode(from, to);
        return SweepFf06(from, to);
    }

    // ---------- 穷举 cmdCode：H 帧头固定，只把 [1]=cmdCode 从 from 扫到 to ----------
    static int SweepCmdCode(int from, int to)
    {
        AtkDeviceInfo d = Find(0xFF06);
        if (d == null) { Log("NO 0xFF06 DEVICE"); return 1; }
        Microsoft.Win32.SafeHandles.SafeFileHandle r = CreateFile(d.Path, GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        Microsoft.Win32.SafeHandles.SafeFileHandle w = CreateFile(d.Path, GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (r.IsInvalid || w.IsInvalid) { Log("open failed"); return 1; }

        bool running = true;
        Thread reader = new Thread(delegate()
        {
            byte[] buf = new byte[256];
            while (running)
            {
                uint got = 0;
                try { if (!ReadFile(r, buf, (uint)buf.Length, out got, IntPtr.Zero)) break; }
                catch { break; }
                if (got < 2) continue;
                byte[] rep = new byte[got];
                Array.Copy(buf, rep, got);
                Interlocked.Increment(ref _rxCount);
                Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  RX len=" + got + "  " + Hex(rep, (int)got));
            }
        });
        reader.IsBackground = true;
        reader.Start();

        for (int cc = from; cc <= to; cc++)
        {
            foreach (byte cid in new byte[] { 7, 0 })
            {
                foreach (int withId in new int[] { 0, 1 })
                {
                    byte[] p = new byte[48];
                    p[1] = (byte)cc; p[2] = 2; p[3] = 1; p[4] = 0; p[5] = cid; p[6] = 1;
                    int sum = 0;
                    for (int i = 1; i < 48; i++) sum += p[i];
                    p[0] = withId == 1 ? (byte)((sum + 9) & 255) : (byte)(sum & 255);
                    byte[] pkt = new byte[49];
                    pkt[0] = 9;
                    Array.Copy(p, 0, pkt, 1, 48);
                    uint wrote = 0;
                    WriteFile(w, pkt, (uint)pkt.Length, out wrote, IntPtr.Zero);
                    Thread.Sleep(12);
                    if (_rxCount > 0)
                    {
                        Log("HIT cmdCode=" + cc + " commandId=" + cid + " withId=" + withId);
                        break;
                    }
                }
            }
            if (_rxCount > 0) break;
        }
        running = false;
        Log("== cmdCode sweep done, rx=" + _rxCount + " ==");
        return 0;
    }

    // ---------- 0xFF04：8 字节 feature report ----------
    static int SweepFf04(int from, int to)
    {
        AtkDeviceInfo d = Find(0xFF04);
        if (d == null) { Log("NO 0xFF04 DEVICE"); return 1; }
        Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(d.Path, GENERIC_READ | GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) { Log("open failed err=" + Marshal.GetLastWin32Error()); return 1; }
        Log("FF04 device: " + d.Product + "  featLen=" + d.FeatLen);

        // 先看哪些 (report id, 长度) 组合能写通 —— HidP_GetCaps 报的 8 字节可能含/不含 Report ID
        List<string> okIds = new List<string>();
        for (int rid = 0; rid <= 20; rid++)
        {
            for (int len = 1; len <= 20; len++)
            {
                byte[] buf = new byte[len];
                bool ok = HidD_SetFeature(h, (byte)rid, buf, len);
                if (ok)
                {
                    okIds.Add(rid + "/" + len);
                    Log("SetFeature ok: reportId=" + rid + " len=" + len);
                }
            }
        }
        // 只读方式也试一遍（有些设备只支持 GET_FEATURE）
        for (int rid = 0; rid <= 20; rid++)
        {
            for (int len = 1; len <= 20; len++)
            {
                byte[] buf = new byte[len];
                bool ok = HidD_GetFeature(h, (byte)rid, buf, len);
                if (ok)
                {
                    Log("GetFeature ok: reportId=" + rid + " len=" + len + "  " + Hex(buf, len));
                }
            }
        }
        if (okIds.Count == 0) { Log("no feature report id accepted"); h.Close(); return 1; }

        foreach (string spec in okIds)
        {
            string[] parts = spec.Split('/');
            byte rid = byte.Parse(parts[0]);
            int flen = int.Parse(parts[1]);
            for (int cmd = from; cmd <= to; cmd++)
            {
                byte[] tx = new byte[flen];
                tx[0] = (byte)cmd;      // 厂商 feature 传输：第 0 字节是请求码
                if (flen > 1) tx[1] = (byte)cmd;   // 猜测：第 1 字节是命令
                HidD_SetFeature(h, rid, tx, tx.Length);
                byte[] rx = new byte[flen];
                bool got = HidD_GetFeature(h, rid, rx, rx.Length);
                if (got)
                {
                    bool nonzero = false;
                    for (int i = 0; i < rx.Length; i++) if (rx[i] != 0) nonzero = true;
                    if (nonzero)
                    {
                        Log("HIT rid=" + rid + " len=" + flen + " cmd=" + cmd + " -> " + Hex(rx, rx.Length));
                    }
                }
            }
        }
        h.Close();
        Log("== ff04 sweep done ==");
        return 0;
    }

    // ---------- 0xFF06：48 字节载荷，Report ID = 9 ----------
    static int SweepFf06(int from, int to)
    {
        AtkDeviceInfo d = Find(0xFF06);
        if (d == null) { Log("NO 0xFF06 DEVICE（鼠标是否还插着 USB-C？）"); return 1; }
        Microsoft.Win32.SafeHandles.SafeFileHandle r = CreateFile(d.Path, GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        Microsoft.Win32.SafeHandles.SafeFileHandle w = CreateFile(d.Path, GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (r.IsInvalid || w.IsInvalid) { Log("open failed"); return 1; }
        Log("FF06 device: " + d.Product + "  in=" + d.InLen + " out=" + d.OutLen);

        bool running = true;
        Thread reader = new Thread(delegate()
        {
            byte[] buf = new byte[256];
            while (running)
            {
                uint got = 0;
                try
                {
                    if (!ReadFile(r, buf, (uint)buf.Length, out got, IntPtr.Zero)) break;
                }
                catch { break; }
                if (got < 2) continue;
                byte[] rep = new byte[got];
                Array.Copy(buf, rep, got);
                Interlocked.Increment(ref _rxCount);
                Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  RX len=" + got + "  " + Hex(rep, (int)got));
            }
        });
        reader.IsBackground = true;
        reader.Start();

        // 同时开一条 Compx(0xFF02) 通道做"探活"：
        // 鼠标在充电时会休眠，若 Compx 也没回应，说明是设备睡着而不是帧格式不对。
        AtkDeviceInfo cdev = Find(0xFF02);
        Microsoft.Win32.SafeHandles.SafeFileHandle cw = null;
        Microsoft.Win32.SafeHandles.SafeFileHandle cr = null;
        if (cdev != null)
        {
            cr = CreateFile(cdev.Path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            cw = CreateFile(cdev.Path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        }

        List<string> layouts = new List<string>();
        layouts.Add("compx85");    // [0]=cmd, 16 字节 Compx 帧的补数式校验
        layouts.Add("compxsum");
        layouts.Add("h114sum");
        layouts.Add("h114c85");
        layouts.Add("h115sum");
        layouts.Add("h113sum");
        layouts.Add("cmd1");
        layouts.Add("cmdlastsum");
        layouts.Add("h114len0");
        layouts.Add("cmd1raw");
        layouts.Add("cmdlastc85");
        layouts.Add("cmdlastsum2");
        layouts.Add("compxEnd");
        layouts.Add("compxEndSum");
        layouts.Add("hUsed");
        layouts.Add("hUsedC85");
        layouts.Add("hLen48");
        layouts.Add("compxEndId");
        layouts.Add("compxEndSumId");
        layouts.Add("hIdSum");
        layouts.Add("hIdC85");

        int compxAlive = 0;
        int compxDead = 0;
        foreach (string lay in layouts)
        {
            Log("---- layout " + lay + " ----");
            int before = _rxCount;
            for (int cmd = from; cmd <= to; cmd++)
            {
                byte[] payload = BuildFrame(lay, (byte)cmd);
                byte[] pkt = new byte[49];
                pkt[0] = 9;
                Array.Copy(payload, 0, pkt, 1, 48);
                uint wrote = 0;
                WriteFile(w, pkt, (uint)pkt.Length, out wrote, IntPtr.Zero);
                Thread.Sleep(12);

                // 每 16 帧探活一次 Compx
                if ((cmd % 16) == 0 && cw != null && !cw.IsInvalid)
                {
                    byte[] frame = AtkDongle.BuildFrame(4, null, 5);
                    byte[] cpack = new byte[AtkDongle.FRAME_SIZE + 1];
                    cpack[0] = AtkDongle.COMPX_REPORT_ID;
                    Array.Copy(frame, 0, cpack, 1, AtkDongle.FRAME_SIZE);
                    uint cw2 = 0;
                    WriteFile(cw, cpack, (uint)cpack.Length, out cw2, IntPtr.Zero);
                    if (WaitCompx(cr, 900)) { compxAlive++; Log("  compx ALIVE (cmd4 有回包)"); }
                    else { compxDead++; Log("  compx DEAD (cmd4 无回包 —— 鼠标可能在休眠)"); }
                }

                if (_rxCount > before)
                {
                    Log("HIT layout=" + lay + " cmd=" + cmd + " payload=" + Hex(payload, 12));
                    break;
                }
            }
            if (_rxCount > before) { Log("layout " + lay + " 有响应，停止本轮"); break; }
        }
        Log("compx 探活统计: alive=" + compxAlive + " dead=" + compxDead);
        running = false;
        Log("== ff06 sweep done, rx=" + _rxCount + " ==");
        return 0;
    }

    /// <summary>在 Compx 通道上等一帧 cmd4 回包（只认 cmd=4 的帧）</summary>
    static bool WaitCompx(Microsoft.Win32.SafeHandles.SafeFileHandle r, int timeoutMs)
    {
        if (r == null || r.IsInvalid) return false;
        byte[] buf = new byte[128];
        uint got = 0;
        DateTime end = DateTime.Now.AddMilliseconds(timeoutMs);
        while (DateTime.Now < end)
        {
            if (!ReadFile(r, buf, (uint)buf.Length, out got, IntPtr.Zero)) return false;
            if (got >= 3 && buf[1] == 4) return true;
            if (got >= 3 && buf[1] != 4) { /* 别的命令也算有响应 */ return true; }
        }
        return false;
    }

    /// <summary>按候选布局造 48 字节载荷</summary>
    static byte[] BuildFrame(string layout, byte cmd)
    {
        byte[] p = new byte[48];
        int sum = 0;
        switch (layout)
        {
            case "compx85":
                p[0] = cmd;
                for (int i = 0; i < 15; i++) sum += p[i];
                p[15] = (byte)(85 - ((sum + 9) & 255));
                break;
            case "compxsum":
                p[0] = cmd;
                for (int i = 0; i < 15; i++) sum += p[i];
                p[15] = (byte)(sum & 255);
                break;
            case "h114sum":
            case "h114c85":
            case "h114len0":
                p[1] = 114; p[3] = 1; p[4] = 0; p[5] = cmd;
                p[6] = (byte)(layout == "h114len0" ? 0 : 1);
                p[2] = (byte)(layout == "h114len0" ? 0 : 2);
                for (int i = 1; i < 48; i++) sum += p[i];
                p[0] = layout == "h114c85" ? (byte)(85 - (sum & 255)) : (byte)(sum & 255);
                break;
            case "h115sum":
                p[1] = 115; p[2] = 2; p[3] = 1; p[4] = 0; p[5] = cmd; p[6] = 1;
                for (int i = 1; i < 48; i++) sum += p[i];
                p[0] = (byte)(sum & 255);
                break;
            case "h113sum":
                p[1] = 113; p[2] = 2; p[3] = 1; p[4] = 0; p[5] = cmd; p[6] = 1;
                for (int i = 1; i < 48; i++) sum += p[i];
                p[0] = (byte)(sum & 255);
                break;
            case "cmd1":
                p[0] = cmd; p[1] = 1;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(sum & 255);
                break;
            case "cmdlastsum":
                p[0] = cmd;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(sum & 255);
                break;
            default: // cmd1raw
                p[0] = cmd;
                break;
            case "cmdlastc85":
                // 命令在 [0]，校验和放在**最后一字节**（Compx 的习惯是校验和在末尾）
                p[0] = cmd;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(85 - (sum & 255));
                break;
            case "cmdlastsum2":
                p[0] = cmd;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(sum & 255);
                break;
            case "compxEnd":
                // Compx 帧头（cmd/dataLen）但校验和挪到 48 字节帧的末尾
                p[0] = cmd;
                p[4] = 0;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(85 - (sum & 255));
                break;
            case "compxEndSum":
                p[0] = cmd;
                p[4] = 0;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(sum & 255);
                break;
            case "hUsed":
            case "hUsedC85":
                // H 帧头，但校验和只按"声明长度"算（cmdLen 之后的部分不参与）
                p[1] = 114; p[2] = 2; p[3] = 1; p[4] = 0; p[5] = cmd; p[6] = 1;
                for (int i = 1; i <= 6; i++) sum += p[i];
                p[0] = layout == "hUsedC85" ? (byte)(85 - (sum & 255)) : (byte)(sum & 255);
                break;
            case "hLen48":
                // H 帧头 + 声明长度填满 48（cmdLen=41）
                p[1] = 114; p[2] = 42; p[3] = 1; p[4] = 0; p[5] = cmd; p[6] = 41;
                for (int i = 1; i < 48; i++) sum += p[i];
                p[0] = (byte)(sum & 255);
                break;
            case "compxEndId":
                // Compx 风格 48 字节帧：校验和覆盖**整个报告（含 Report ID 9）**
                // （Compx 那边就是 85-(8+sum[0..14])，固件把 Report ID 也算进去）
                p[0] = cmd;
                p[4] = 0;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)(85 - ((sum + 9) & 255));
                break;
            case "compxEndSumId":
                p[0] = cmd;
                p[4] = 0;
                for (int i = 0; i < 47; i++) sum += p[i];
                p[47] = (byte)((sum + 9) & 255);
                break;
            case "hIdSum":
                // H 帧头，校验和在 [0]，覆盖整个报告（含 Report ID 9）
                p[1] = 114; p[2] = 2; p[3] = 1; p[4] = 0; p[5] = cmd; p[6] = 1;
                for (int i = 1; i < 48; i++) sum += p[i];
                p[0] = (byte)((sum + 9) & 255);
                break;
            case "hIdC85":
                p[1] = 114; p[2] = 2; p[3] = 1; p[4] = 0; p[5] = cmd; p[6] = 1;
                for (int i = 1; i < 48; i++) sum += p[i];
                p[0] = (byte)(85 - ((sum + 9) & 255));
                break;
        }
        return p;
    }
}
