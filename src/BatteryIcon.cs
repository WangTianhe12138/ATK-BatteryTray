// BatteryIcon.cs —— 托盘电量图标绘制
// 设计要点: 胶囊形外壳(两端全圆) + 中灰描边 + 内部留空, 深浅任务栏上都清晰;
// 电量条同样是胶囊形(两端全圆), 用高饱和度填充色 (绿/橙/红);
// 充电时叠加金色闪电(实心多边形, 带深金描边)。
// 2026-11-20 从"方正长方形"改为"胶囊", 见 NOTES.md 4.7。

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace AtkTray
{
    public class BatteryIcon
    {
        static readonly Dictionary<string, Icon> Cache = new Dictionary<string, Icon>();

        /// <summary>取托盘图标。percent=电量, charging=充电中, offline=设备不在线</summary>
        public static Icon Get(int percent, bool charging, bool offline)
        {
            string key = offline ? "off" : (percent + (charging ? "c" : ""));
            lock (Cache)
            {
                if (Cache.ContainsKey(key)) return Cache[key];
                Icon ic = Render(percent, charging, offline, 32);
                Cache[key] = ic;
                return ic;
            }
        }

        /// <summary>渲染成 Bitmap（供预览/测试用）</summary>
        public static Bitmap RenderBitmap(int percent, bool charging, bool offline, int size)
        {
            return RenderBitmapCore(percent, charging, offline, size, false);
        }

        /// <summary>
        /// 应用图标（exe 资源 / 通知横幅标题行的小图标）用的固定蓝色版本。
        /// 刻意避开红/橙/绿这三个电量色，免得横幅上"蓝色应用图标 + 红色电量图标"看着矛盾。
        /// </summary>
        public static Bitmap RenderAppBitmap(int size)
        {
            return RenderBitmapCore(100, false, false, size, true);
        }

        static Bitmap RenderBitmapCore(int percent, bool charging, bool offline, int size, bool appIcon)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                float s = size / 32f;
                Color shell = offline ? Color.FromArgb(150, 150, 150) : Color.FromArgb(154, 160, 166);
                Color fill = offline ? Color.FromArgb(185, 185, 185)
                          : (appIcon ? Color.FromArgb(66, 133, 244) : LevelColor(percent));

                // 正极头：右端的圆头小柱
                using (SolidBrush b = new SolidBrush(shell))
                using (GraphicsPath nub = RoundRect(24.8f * s, 13f * s, 4.4f * s, 6f * s, 2.2f * s))
                    g.FillPath(b, nub);

                // 电量条：胶囊形，两端全圆
                if (!offline)
                {
                    int p = Math.Max(0, Math.Min(100, percent));
                    float ix = 5.6f * s, iy = 10.6f * s, iw = 16.6f * s, ih = 10.8f * s;
                    float ir = ih / 2f;
                    // 填充量用 p^1.5 做感知压缩：低电量区"看起来更空"，
                    // 20% → 约 9%（看着像 10%），90% → 约 85%，100% → 100%。
                    // 同时不能再套"最小药丸"下限 —— 那会把 20% 直接画成 65% 满，
                    // 严重夸大电量，是失真。
                    float ratio = (float)Math.Pow(p / 100.0, 1.5);
                    float w = (float)Math.Round(iw * ratio);
                    if (w > 0)
                    {
                        // 至少留一丝可见的量，别整根消失
                        if (w < 1.2f * s) w = 1.2f * s;
                        using (SolidBrush b = new SolidBrush(fill))
                        using (GraphicsPath fp = RoundRect(ix, iy, w, ih, ir))
                            g.FillPath(b, fp);
                    }
                }

                // 外壳：胶囊形描边（后画，压住电量条边缘）
                using (GraphicsPath path = RoundRect(3.5f * s, 8.5f * s, 21f * s, 15f * s, 7.5f * s))
                using (Pen pen = new Pen(shell, 2.2f * s))
                using (SolidBrush brush = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
                {
                    g.FillPath(brush, path);
                    g.DrawPath(pen, path);
                }

                // 充电闪电
                if (charging && !offline) DrawBolt(g, s);
            }
            return bmp;
        }

        /// <summary>充电标志：金色实心闪电 + 深金描边</summary>
        static void DrawBolt(Graphics g, float s)
        {
            PointF[] bolt = new PointF[]
            {
                new PointF(18.4f * s, 6.6f * s),
                new PointF(10.8f * s, 17.2f * s),
                new PointF(15.6f * s, 17.2f * s),
                new PointF(12.8f * s, 27f * s),
                new PointF(21.6f * s, 14.6f * s),
                new PointF(16.6f * s, 14.6f * s)
            };
            using (SolidBrush b = new SolidBrush(Color.FromArgb(255, 193, 7)))
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddPolygon(bolt);
                g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(120, 90, 0), 1f * s))
                    g.DrawPath(pen, p);
            }
        }

        /// <summary>圆角矩形路径；r 取到 h/2 即为胶囊形</summary>
        static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            r = Math.Min(r, Math.Min(w, h) / 2f);
            GraphicsPath p = new GraphicsPath();
            p.AddArc(x, y, r, r, 180, 90);
            p.AddArc(x + w - r, y, r, r, 270, 90);
            p.AddArc(x + w - r, y + h - r, r, r, 0, 90);
            p.AddArc(x, y + h - r, r, r, 90, 90);
            p.CloseFigure();
            return p;
        }

        static Icon Render(int percent, bool charging, bool offline, int size)
        {
            using (Bitmap bmp = RenderBitmap(percent, charging, offline, size))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon tmp = Icon.FromHandle(hIcon))
                        return (Icon)tmp.Clone();
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        static Color LevelColor(int percent)
        {
            if (percent <= 20) return Color.FromArgb(234, 67, 53);    // 红
            if (percent <= 40) return Color.FromArgb(255, 167, 38);   // 橙
            return Color.FromArgb(52, 168, 83);                       // 绿
        }
    }

    static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);
    }
}
