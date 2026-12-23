// FrameDiff.cs —— 记录电量帧快照，用于插线前后对比找出充电标志位
// 用法: FrameDiff.exe snap <文件名>   存一帧
//       FrameDiff.exe watch <秒数>     持续记录所有帧到文件
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace AtkTray
{
    static class FrameDiff
    {
        static void Main(string[] args)
        {
            string mode = args.Length > 0 ? args[0] : "watch";
            AtkDongle d = AtkDongle.Open();
            if (d == null) { Console.WriteLine("未打开通道"); return; }
            Console.WriteLine("通道: " + (d.IsDirectMouse ? "鼠标本体(USB-C 直连)" : "2.4G 接收器"));

            if (mode == "snap")
            {
                string file = args.Length > 1 ? args[1] : "snap.txt";
                List<string> lines = new List<string>();
                for (int i = 0; i < 40; i++)
                {
                    byte[] r = d.Command(AtkDongle.CMD_GET_BATTERY_LEVEL, 1500);
                    if (r != null) lines.Add(AtkDongle.Hex(r));
                    Thread.Sleep(300);
                }
                File.WriteAllLines(file, lines.ToArray());
                Console.WriteLine("已保存 " + lines.Count + " 帧到 " + file);
            }
            else
            {
                int seconds = args.Length > 1 ? int.Parse(args[1]) : 120;
                string file = @"F:\workspace\atk-tray\build\frames.log";
                StreamWriter w = new StreamWriter(file, false, Encoding.UTF8);
                w.AutoFlush = true;
                Console.WriteLine("持续记录 " + seconds + " 秒到 " + file);
                DateTime end = DateTime.Now.AddSeconds(seconds);
                while (DateTime.Now < end)
                {
                    byte[] r = d.Command(AtkDongle.CMD_GET_BATTERY_LEVEL, 1500);
                    if (r != null)
                        w.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + AtkDongle.Hex(r));
                    Thread.Sleep(200);
                }
                w.Close();
                Console.WriteLine("记录结束。");
            }
            d.Dispose();
        }
    }
}
