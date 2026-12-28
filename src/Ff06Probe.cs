// Ff06Probe.cs -- 探针：摸清鼠标本体的 0xFF06 新协议通道。
//
// 两步：
//   1) 列出所有 ATK HID 接口，并 dump 每个集合的**报告描述符**（raw hex）。
//      描述符里能看到 Report ID、Input/Output/Feature 的长度，这是猜协议的前提。
//   2) 对 0xFF06 集合尝试发送候选帧，把收到的输入报告原样 dump 出来。
//      候选帧覆盖两种已知帧格式（Compx 16 字节 / 厂商 H 协议 63 字节），
//      以及"把请求原样放在报告头"的裸帧，用来判断设备到底认哪种格式。
//
// 用法: Ff06Probe.exe [desc|probe] [秒数]
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AtkTray;

static class Ff06Probe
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
    static extern bool HidD_GetReportDescriptor(
        Microsoft.Win32.SafeHandles.SafeFileHandle HidDeviceObject, byte[] ReportDescriptor);

    static string LogPath = "";
    static object logLock = new object();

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

    static string Descriptor(AtkDeviceInfo d)    {
        try
        {
            Microsoft.Win32.SafeHandles.SafeFileHandle h = CreateFile(
                d.Path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) return "open failed";
            byte[] buf = new byte[4096];
            int n = 0;
            if (!HidD_GetReportDescriptor(h, buf)) { h.Close(); return "HidD_GetReportDescriptor failed"; }
            // hid.dll 不会写长度，靠描述符自身的结束符 0x00 收尾：取到第一个 0x00 之前的部分
            for (int i = 0; i < buf.Length; i++) { if (buf[i] == 0) { n = i; break; } }
            if (n == 0) n = buf.Length;
            h.Close();
            return Hex(buf, n);
        }
        catch (Exception e) { return "err " + e.Message; }
    }

    class Channel
    {
        public string Label;
        public Microsoft.Win32.SafeHandles.SafeFileHandle Read;
    }

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "desc";
        int seconds = args.Length > 1 ? int.Parse(args[1]) : 20;
        LogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ff06probe.log");
        if (File.Exists(LogPath)) File.Delete(LogPath);

        Log("== ff06 probe mode=" + mode + " " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==");

        List<AtkDeviceInfo> devices = new List<AtkDeviceInfo>();
        foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
        {
            devices.Add(d);
            Log(string.Format("dev pid=0x{0:x4} page=0x{1:x4} usage=0x{2:x4} in={3} out={4} feat={5} '{6}'",
                d.Pid, d.UsagePage, d.Usage, d.InLen, d.OutLen, d.FeatLen, d.Product));
        }

        foreach (AtkDeviceInfo d in devices)
        {
            Log("desc pid=0x" + d.Pid.ToString("x4") + " page=0x" + d.UsagePage.ToString("x4") +
                " usage=0x" + d.Usage.ToString("x4") + " -> " + Descriptor(d));
        }

        if (mode == "desc") return 0;

        // ---- listen 模式：只被动监听所有 ATK 集合的自发上报 ----
        // 鼠标休眠/唤醒、DPI 切换、profile 切换都会主动推一帧，
        // 这些"已知明文"是反推 0xFF06 帧格式最好的素材。
        if (mode == "listen")
        {
            // 设备集合会随插拔变化（鼠标插/拔 USB-C、接收器插/拔），
            // 所以每 2 秒重新枚举一次，集合变了就关掉旧句柄重挂新的。
            int waitSec = args.Length > 2 ? int.Parse(args[2]) : 600;
            DateTime listenEnd = DateTime.Now.AddSeconds(seconds);
            DateTime waitEnd = DateTime.Now.AddSeconds(waitSec);
            List<Channel> chans = new List<Channel>();
            string sig = "";

            while (DateTime.Now < listenEnd)
            {
                List<Channel> found = new List<Channel>();
                StringBuilder sb = new StringBuilder();
                foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
                {
                    if (d.InLen <= 0) continue;
                    if (d.UsagePage != 0xFF02 && d.UsagePage != 0xFF03 &&
                        d.UsagePage != 0xFF05 && d.UsagePage != 0xFF06) continue;
                    Channel ch = new Channel();
                    ch.Label = "pid0x" + d.Pid.ToString("x4") + " page0x" + d.UsagePage.ToString("x4") +
                               " usage0x" + d.Usage.ToString("x4") + " in=" + d.InLen;
                    ch.Read = CreateFile(d.Path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (ch.Read.IsInvalid) continue;
                    sb.Append(ch.Label).Append(';');
                    found.Add(ch);
                }

                string newSig = sb.ToString();
                if (newSig != sig)
                {
                    sig = newSig;
                    foreach (Channel old in chans) { try { old.Read.Close(); } catch { } }
                    chans = found;
                    Log("=== 通道集合变化，重挂: " + (sig.Length > 0 ? sig : "(无)"));
                    foreach (Channel c in chans)
                    {
                        Channel cc = c;
                        Thread t = new Thread(delegate()
                        {
                            byte[] buf = new byte[256];
                            while (true)
                            {
                                uint got = 0;
                                try
                                {
                                    if (!ReadFile(cc.Read, buf, (uint)buf.Length, out got, IntPtr.Zero)) break;
                                }
                                catch { break; }
                                if (got < 2) continue;
                                byte[] rep = new byte[got];
                                Array.Copy(buf, rep, got);
                                Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  RX [" + cc.Label + "] len=" +
                                    got.ToString().PadLeft(3) + "  " + Hex(rep, (int)got));
                            }
                        });
                        t.IsBackground = true;
                        t.Start();
                    }
                }
                else
                {
                    foreach (Channel c in found) { try { c.Read.Close(); } catch { } }
                }

                if (sig.Length == 0 && DateTime.Now > waitEnd) { Log("等待超时，没有 ATK 通道"); break; }
                Thread.Sleep(2000);
            }
            foreach (Channel c in chans) { try { c.Read.Close(); } catch { } }
            Log("== listen end ==");
            return 0;
        }

        AtkDeviceInfo target = null;
        foreach (AtkDeviceInfo d in devices)
            if (d.UsagePage == 0xFF06) { target = d; break; }
        if (target == null) { Log("NO 0xFF06 DEVICE"); return 1; }

        // ---- 扫描 0xFF06 的 Report ID ----
        // HidP_GetCaps 报的 49 字节是**含 Report ID 字节**的长度（0xFF02 那条已验证：
        // 实际写 1 字节 ID + 16 字节载荷，读回来也以 0x08 开头）。
        // 所以先试遍所有可能的 ID，看哪个 WriteFile 不报错。
        if (mode == "ids")
        {
            Microsoft.Win32.SafeHandles.SafeFileHandle w = CreateFile(target.Path, GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (w.IsInvalid) { Log("open write failed"); return 1; }
            for (int rid = 0; rid <= 40; rid++)
            {
                byte[] p = new byte[49];
                p[0] = (byte)rid;
                for (int i = 1; i < p.Length; i++) p[i] = (byte)(i + rid);
                uint n = 0;
                bool ok = WriteFile(w, p, (uint)p.Length, out n, IntPtr.Zero);
                Log("reportId=" + rid + " write ok=" + ok + " err=" +
                    (ok ? 0 : Marshal.GetLastWin32Error()) + " written=" + n);
                Thread.Sleep(120);
            }
            return 0;
        }

        // ---- 探针阶段：打开 0xFF06 集合，轮发候选帧 ----

        Microsoft.Win32.SafeHandles.SafeFileHandle read = CreateFile(target.Path, GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        Microsoft.Win32.SafeHandles.SafeFileHandle write = CreateFile(target.Path, GENERIC_WRITE,
            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        Log("ff06 open read=" + (!read.IsInvalid) + " write=" + (!write.IsInvalid));
        if (read.IsInvalid || write.IsInvalid) return 1;

        bool running = true;
        Thread reader = new Thread(delegate()
        {
            byte[] buf = new byte[256];
            while (running)
            {
                uint got = 0;
                try
                {
                    if (!ReadFile(read, buf, (uint)buf.Length, out got, IntPtr.Zero))
                    {
                        Log("read failed err=" + Marshal.GetLastWin32Error());
                        break;
                    }
                }
                catch { break; }
                if (got < 2) continue;
                byte[] rep = new byte[got];
                Array.Copy(buf, rep, got);
                Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  RX len=" + got.ToString().PadLeft(3) +
                    "  " + Hex(rep, (int)got));
            }
        });
        reader.IsBackground = true;
        reader.Start();

        DateTime end = DateTime.Now.AddSeconds(seconds);
        List<byte[]> cands = Candidates();
        int idx = 0;
        int round = 0;
        while (DateTime.Now < end)
        {
            byte[] payload = cands[idx % cands.Count];
            byte[] pkt = new byte[49];
            pkt[0] = 9;                       // 已扫描确认：0xFF06 的 Report ID = 9
            Array.Copy(payload, 0, pkt, 1, 48);
            uint w = 0;
            bool ok = WriteFile(write, pkt, (uint)pkt.Length, out w, IntPtr.Zero);
            Log(DateTime.Now.ToString("HH:mm:ss.fff") + "  TX r" + round + " #" + (idx % cands.Count) +
                " ok=" + ok + "  " + Hex(pkt, 8) + " ...");
            idx++;
            if (idx % cands.Count == 0) round++;
            Thread.Sleep(600);
        }

        running = false;
        Log("== ff06 probe end ==");
        return 0;
    }

    /// <summary>
    /// 候选帧生成器。
    /// 已知：厂商 JS 里两套帧格式（H / od）的帧头布局一致：
    ///   [0]=checksum  [1]=cmdCode  [2]=paramLen/status  [3]=cmdSn
    ///   [4]=target    [5]=commandId  [6]=cmdLen  [7..]=数据(baseOffset=7)
    /// 只是长度 63 字节，而 0xFF06 的输出载荷只有 48 字节 —— 假设是同一套头截短。
    /// 这里枚举 cmdCode × commandId × 校验和算法，看看设备认不认。
    /// </summary>
    static List<byte[]> Candidates()
    {
        List<byte[]> list = new List<byte[]>();
        byte[] cmdCodes = new byte[] { 114, 115, 113, 0 };
        byte[] cmdIds = new byte[] { 7, 74, 137, 174, 173, 35 };
        foreach (byte cc in cmdCodes)
        {
            foreach (byte cid in cmdIds)
            {
                list.Add(HFrame(cc, cid, 1, 2, 1));     // 校验和 = sum(bytes[1..])
                list.Add(HFrame(cc, cid, 1, 2, 2));     // 校验和 = 85 - sum（Compx 风格）
            }
        }
        // 全 0 / 全 FF / 只有 commandId 落在 [5] 的裸帧
        list.Add(new byte[48]);
        byte[] ff = new byte[48];
        for (int i = 0; i < ff.Length; i++) ff[i] = 0xFF;
        list.Add(ff);
        byte[] bare = new byte[48];
        bare[5] = 7;
        list.Add(bare);
        return list;
    }

    /// <summary>按 H 帧头拼一帧（payload 48 字节，不含 Report ID）</summary>
    static byte[] HFrame(byte cmdCode, byte commandId, byte cmdLen, byte paramLen, int checksumMode)
    {
        byte[] p = new byte[48];
        p[1] = cmdCode;
        p[2] = paramLen;
        p[3] = 1;          // cmdSn
        p[4] = 0;          // target
        p[5] = commandId;
        p[6] = cmdLen;
        int sum = 0;
        for (int i = 1; i < p.Length; i++) sum += p[i];
        p[0] = checksumMode == 1 ? (byte)(sum & 255) : (byte)(85 - (sum & 255));
        return p;
    }
}
