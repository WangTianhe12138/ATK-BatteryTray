// IconPreview.cs —— 把托盘图标渲染成 PNG，便于人工检查外观
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace AtkTray
{
    static class IconPreview
    {
        static void Main(string[] args)
        {
            string dir = args.Length > 0 ? args[0] : "preview";
            Directory.CreateDirectory(dir);

            int[] levels = { 100, 75, 40, 15, 5 };
            foreach (int lv in levels)
            {
                using (Bitmap b = BatteryIcon.RenderBitmap(lv, false, false, 64))
                    b.Save(Path.Combine(dir, "level_" + lv + ".png"), ImageFormat.Png);
            }
            using (Bitmap b = BatteryIcon.RenderBitmap(40, true, false, 64))
                b.Save(Path.Combine(dir, "charging.png"), ImageFormat.Png);
            using (Bitmap b = BatteryIcon.RenderBitmap(0, false, true, 64))
                b.Save(Path.Combine(dir, "offline.png"), ImageFormat.Png);

            // 拼一张对比图（浅色底 + 深色底各一行）
            using (Bitmap sheet = new Bitmap(400, 160))
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.White);
                g.FillRectangle(new SolidBrush(Color.FromArgb(32, 32, 32)), 0, 80, 400, 80);
                int x = 10;
                foreach (int lv in levels)
                {
                    using (Bitmap b = BatteryIcon.RenderBitmap(lv, false, false, 64))
                    {
                        g.DrawImage(b, x, 8);
                        g.DrawImage(b, x, 88);
                    }
                    x += 74;
                }
                using (Bitmap b = BatteryIcon.RenderBitmap(40, true, false, 64))
                {
                    g.DrawImage(b, x, 8);
                    g.DrawImage(b, x, 88);
                }
                x += 74;
                using (Bitmap b = BatteryIcon.RenderBitmap(0, false, true, 64))
                {
                    g.DrawImage(b, x, 8);
                    g.DrawImage(b, x, 88);
                }
            }
            using (Bitmap sheet = new Bitmap(400, 160))
            {
                using (Graphics g = Graphics.FromImage(sheet))
                {
                    g.Clear(Color.White);
                    using (SolidBrush dark = new SolidBrush(Color.FromArgb(32, 32, 32)))
                        g.FillRectangle(dark, 0, 80, 400, 80);
                    int x = 10;
                    foreach (int lv in levels)
                    {
                        using (Bitmap b = BatteryIcon.RenderBitmap(lv, false, false, 64))
                        {
                            g.DrawImage(b, x, 8);
                            g.DrawImage(b, x, 88);
                        }
                        x += 74;
                    }
                    using (Bitmap b = BatteryIcon.RenderBitmap(40, true, false, 64))
                    {
                        g.DrawImage(b, x, 8);
                        g.DrawImage(b, x, 88);
                    }
                    x += 74;
                    using (Bitmap b = BatteryIcon.RenderBitmap(0, false, true, 64))
                    {
                        g.DrawImage(b, x, 8);
                        g.DrawImage(b, x, 88);
                    }
                }
                sheet.Save(Path.Combine(dir, "sheet.png"), ImageFormat.Png);
            }
            Console.WriteLine("已输出到 " + Path.GetFullPath(dir));
        }
    }
}
