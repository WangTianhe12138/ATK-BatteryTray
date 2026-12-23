// CmdScan.cs —— 在 Compx 通道上扫描命令号，找出会返回电量/充电信息的命令
// 用法: CmdScan.exe [超时ms]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace AtkTray
{
    static class CmdScan
    {
        static void Main(string[] args)
        {
            int timeout = args.Length > 0 ? int.Parse(args[0]) : 1200;

            AtkDongle d = AtkDongle.Open();
            if (d == null) { Console.WriteLine("未打开通道"); return; }
            Console.WriteLine("通道: " + (d.IsDirectMouse ? "鼠标本体(USB-C 直连)" : "2.4G 接收器"));
            Console.WriteLine("扫描命令号 0..200，查找返回数据且含非零状态的帧\n");

            List<string> hits = new List<string>();
            for (int cmd = 0; cmd <= 200; cmd++)
            {
                Stopwatch sw = Stopwatch.StartNew();
                byte[] r = d.Command((byte)cmd, timeout);
                sw.Stop();
                if (r == null) continue;
                // 只关注有实际数据返回的命令
                bool anyNonZero = false;
                for (int i = 5; i < r.Length; i++) if (r[i] != 0) { anyNonZero = true; break; }
                if (!anyNonZero) continue;
                string line = string.Format("cmd={0,3}  {1}  ({2}ms)", cmd, AtkDongle.Hex(r), sw.ElapsedMilliseconds);
                Console.WriteLine(line);
                hits.Add(line);
            }
            Console.WriteLine("\n=== 命中 " + hits.Count + " 条 ===");
            Console.WriteLine("关注点: 数据区含 40 (0x28 电量) 或含充电标志的命令");
            d.Dispose();
        }
    }
}
