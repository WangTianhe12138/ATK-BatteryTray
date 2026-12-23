// AtkQuery.cs —— 调试用命令行工具: 打印接收器/鼠标各项数据
using System;
using System.Threading;

namespace AtkTray
{
    static class AtkQuery
    {
        public static int Main(string[] args)
        {
            Console.WriteLine("== ATK 接收器查询 ==");
            foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
            {
                Console.WriteLine("PID=0x" + d.Pid.ToString("x4") +
                    "  usagePage=0x" + d.UsagePage.ToString("x4") + " usage=0x" + d.Usage.ToString("x4") +
                    "  in=" + d.InLen + " out=" + d.OutLen + " feat=" + d.FeatLen +
                    "  '" + d.Product + "' / '" + d.Manufacturer + "'");
            }

            AtkDongle dongle = AtkDongle.Open();
            if (dongle == null) { Console.WriteLine("未找到 ATK Compx 命令通道"); return 1; }
            dongle.Log += delegate(string s) { Console.WriteLine("  [log] " + s); };
            Console.WriteLine("已连接: " + dongle.Device.Product);

            for (int i = 0; i < 3; i++)
            {
                BatteryInfo b = dongle.GetBattery();
                int status; string rf;
                bool okOnline = dongle.GetMouseOnline(out status, out rf);
                Console.WriteLine("  电量 raw=" + b.Raw + "  levelCode=" + b.LevelCode +
                                  " percent=" + b.Percent + " mV=" + b.VoltageMv +
                                  " charging=" + b.Charging + " remain=" + b.RemainingMinutes +
                                  "  online=" + (okOnline ? status.ToString() : "n/a") + " rf=" + rf);
                Thread.Sleep(500);
            }
            Console.WriteLine("鼠标版本: " + dongle.GetMouseVersion());

            int cid, mid;
            string model = dongle.GetMouseModel(out cid, out mid);
            Console.WriteLine("鼠标型号: " + (model.Length > 0 ? model : "未知") + "   cid/mid=" + cid + "," + mid);

            byte[] raw = dongle.Command(AtkDongle.CMD_GET_MOUSE_CID_MID);
            Console.WriteLine("CID/MID raw: " + AtkDongle.Hex(raw));
            raw = dongle.Command(AtkDongle.CMD_REPORT_MOUSE_STATUS);
            Console.WriteLine("状态上报 raw: " + AtkDongle.Hex(raw));

            dongle.Dispose();
            return 0;
        }
    }
}
