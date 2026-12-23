// BatteryProbe.cs —— 诊断电量命令在不同超时/重试下的响应情况
using System;
using System.Diagnostics;
using System.Threading;

namespace AtkTray
{
    static class BatteryProbe
    {
        static void Main(string[] args)
        {
            int timeout = args.Length > 0 ? int.Parse(args[0]) : 1500;
            int rounds = args.Length > 1 ? int.Parse(args[1]) : 5;

            AtkDongle d = AtkDongle.Open();
            if (d == null) { Console.WriteLine("未打开设备"); return; }
            d.Log += delegate(string s) { Console.WriteLine("  [log] " + s); };

            for (int i = 0; i < rounds; i++)
            {
                Stopwatch sw = Stopwatch.StartNew();
                byte[] r = d.Command(AtkDongle.CMD_GET_BATTERY_LEVEL, timeout);
                sw.Stop();
                int status = 0; string rf = "";
                bool okOnline = d.GetMouseOnline(out status, out rf);
                Console.WriteLine("轮次 " + i +
                    "  电量帧=" + (r == null ? "<超时/无响应>" : AtkDongle.Hex(r)) +
                    "  耗时=" + sw.ElapsedMilliseconds + "ms" +
                    "  在线=" + (okOnline ? status.ToString() : "n/a") + " rf=" + rf);
                Thread.Sleep(500);
            }
            d.Dispose();
        }
    }
}
