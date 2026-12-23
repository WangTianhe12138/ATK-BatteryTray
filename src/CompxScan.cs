// CompxScan.cs —— 扫描所有 ATK Compx 通道并逐个查询电量
// 用于确定"鼠标本体(0xFF04)"与"接收器(0xFF02)"各自的行为
using System;
using System.Collections.Generic;
using System.Threading;

namespace AtkTray
{
    static class CompxScan
    {
        static void Main(string[] args)
        {
            int timeout = args.Length > 0 ? int.Parse(args[0]) : 3000;

            List<AtkDeviceInfo> devs = AtkDongle.EnumerateAll();
            Console.WriteLine("共 " + devs.Count + " 个 VID_373B 集合\n");

            foreach (AtkDeviceInfo d in devs)
            {
                bool candidate = d.UsagePage == 0xFF02 || d.UsagePage == 0xFF04 || d.UsagePage == 0xFF05;
                string tag = "PID=0x" + d.Pid.ToString("x4") +
                             " up=0x" + d.UsagePage.ToString("x4") +
                             " u=0x" + d.Usage.ToString("x4") +
                             " in=" + d.InLen + " out=" + d.OutLen + " feat=" + d.FeatLen;
                Console.WriteLine(tag + (candidate ? "  <== 候选" : ""));
            }
            Console.WriteLine();

            // 只尝试 in/out 都 >= 17 的集合（Compx 命令通道特征）
            foreach (AtkDeviceInfo d in devs)
            {
                if (d.OutLen < 17 || d.InLen < 17) continue;
                Console.WriteLine("=== 尝试通道: PID=0x" + d.Pid.ToString("x4") +
                                  " up=0x" + d.UsagePage.ToString("x4") +
                                  " u=0x" + d.Usage.ToString("x4") + " ===");
                AtkDongle dongle = AtkDongle.Open(d.Path);
                if (dongle == null) { Console.WriteLine("  打开失败"); continue; }
                dongle.Log += delegate(string s) { Console.WriteLine("  [log] " + s); };
                try
                {
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    byte[] bat = dongle.Command(AtkDongle.CMD_GET_BATTERY_LEVEL, timeout);
                    sw.Stop();
                    Console.WriteLine("  电量帧: " + (bat == null ? "<无响应>" : AtkDongle.Hex(bat)) +
                                      "  (" + sw.ElapsedMilliseconds + "ms)");
                    if (bat != null && bat.Length > 8)
                    {
                        Console.WriteLine("    -> 电量%=" + bat[5] + "  充电位[6]=" + bat[6] +
                                          "  电压=" + ((bat[7] << 8) | bat[8]) + "mV");
                    }

                    byte[] onl = dongle.Command(AtkDongle.CMD_GET_WIRELESS_MOUSE_ONLINE, timeout);
                    Console.WriteLine("  在线帧: " + (onl == null ? "<无响应>" : AtkDongle.Hex(onl)));
                    if (onl != null && onl.Length > 8)
                        Console.WriteLine("    -> mouseStatus[5]=" + onl[5] + "  rf=" +
                                          onl[6].ToString("x2") + onl[7].ToString("x2") + onl[8].ToString("x2"));

                    byte[] cid = dongle.Command(AtkDongle.CMD_GET_MOUSE_CID_MID, timeout);
                    if (cid != null && cid.Length > 8)
                        Console.WriteLine("    -> cid=" + cid[5] + " mid=" + cid[6] +
                                          " 型号=" + AtkModels.Resolve(cid[5], cid[6]));
                }
                catch (Exception e) { Console.WriteLine("  异常: " + e.Message); }
                dongle.Dispose();
                Console.WriteLine();
            }
        }
    }
}
