// DeviceWatch.cs —— 监视 VID_373B 设备的插拔与集合变化
// 用法: DeviceWatch.exe [秒数]
using System;
using System.Collections.Generic;
using System.Threading;

namespace AtkTray
{
    static class DeviceWatch
    {
        static string Describe(AtkDeviceInfo d)
        {
            return "PID=0x" + d.Pid.ToString("x4") +
                   " up=0x" + d.UsagePage.ToString("x4") +
                   " u=0x" + d.Usage.ToString("x4") +
                   " in=" + d.InLen + " out=" + d.OutLen + " feat=" + d.FeatLen;
        }

        static void Main(string[] args)
        {
            int seconds = args.Length > 0 ? int.Parse(args[0]) : 60;
            Console.WriteLine("监视 VID_373B 设备 " + seconds + " 秒，插拔鼠标 USB-C 即可看到变化。");
            Console.WriteLine("(Ctrl+C 结束)\n");

            string last = "";
            DateTime lastChange = DateTime.Now;
            for (int i = 0; i < seconds * 2; i++)
            {
                List<AtkDeviceInfo> devs = AtkDongle.EnumerateAll();
                List<string> lines = new List<string>();
                foreach (AtkDeviceInfo d in devs)
                    lines.Add(Describe(d));
                lines.Sort();
                string cur = string.Join("\n", lines.ToArray());

                if (cur != last)
                {
                    Console.WriteLine("=== 变化 @" + DateTime.Now.ToString("HH:mm:ss.fff") + " ===");
                    Console.WriteLine(cur);
                    Console.WriteLine();
                    last = cur;
                    lastChange = DateTime.Now;
                }
                else if ((DateTime.Now - lastChange).TotalSeconds > 15)
                {
                    Console.WriteLine("[" + DateTime.Now.ToString("HH:mm:ss") + "] 无变化，当前 " + lines.Count + " 个集合");
                    lastChange = DateTime.Now;
                }
                Thread.Sleep(500);
            }
            Console.WriteLine("监视结束。");
        }
    }
}
