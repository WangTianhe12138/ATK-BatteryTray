// BatteryIconVariants.cs —— 托盘图标的候选风格（仅用于预览选型，选定后再并入 BatteryIcon.cs）
using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace AtkTray
{
    public static class BatteryIconVariants
    {
        public const int StyleCurrent = 0;   // 现行版（方正）
        public const int StyleRounded = 1;   // 圆润经典：大圆角 + 圆头正极 + 圆头闪电
        public const int StyleCapsule = 2;   // 胶囊：两端全圆
        public const int StyleDonut = 3;     // 甜甜圈：圆形环 + 弧形电量
        public const int StyleFilled = 4;    // 实心圆角：灰壳实心 + 白色内胆
        public const int StyleBold = 5;      // 圆润 + 粗圆角闪电
        public const int StyleHullShallow = 6;  // 弧底·浅：微弧底，保持横长条
        public const int StyleHullMid = 7;      // 弧底·中：明显弧底
        public const int StyleHullDeep = 8;     // 弧底·深：弧度最大但仍横着
        public const int StyleHullPlain = 9;    // 弧底·船形：没有端子的一整块

        public static readonly string[] StyleNames = new string[]
        {
            "0 现行版（方正）", "1 圆润经典", "2 胶囊", "3 甜甜圈", "4 实心圆角", "5 圆润+粗闪电",
            "6 弧底·浅", "7 弧底·中", "8 弧底·深", "9 弧底·船形"
        };

        public static int StyleCount { get { return StyleNames.Length; } }

        public static Bitmap Render(int style, int percent, bool charging, bool offline, int size)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.Transparent);
                float s = size / 32f;

                Color shell = offline ? Color.FromArgb(150, 150, 150) : Color.FromArgb(154, 160, 166);
                Color fill = offline ? Color.FromArgb(185, 185, 185) : LevelColor(percent);
                Color gold = Color.FromArgb(255, 193, 7);
                Color goldEdge = Color.FromArgb(120, 90, 0);

                switch (style)
                {
                    case StyleRounded: DrawRounded(g, s, percent, charging, offline, shell, fill, gold, goldEdge, false); break;
                    case StyleCapsule: DrawCapsule(g, s, percent, charging, offline, shell, fill, gold, goldEdge); break;
                    case StyleDonut: DrawDonut(g, s, percent, charging, offline, shell, fill, gold, goldEdge); break;
                    case StyleFilled: DrawFilled(g, s, percent, charging, offline, shell, fill, gold, goldEdge); break;
                    case StyleBold: DrawRounded(g, s, percent, charging, offline, shell, fill, gold, goldEdge, true); break;
                    case StyleHullShallow: DrawHull(g, s, percent, charging, offline, shell, fill, gold, goldEdge, 2.5f, 2.5f, true); break;
                    case StyleHullMid: DrawHull(g, s, percent, charging, offline, shell, fill, gold, goldEdge, 4.5f, 3.5f, true); break;
                    case StyleHullDeep: DrawHull(g, s, percent, charging, offline, shell, fill, gold, goldEdge, 6.5f, 4.5f, true); break;
                    case StyleHullPlain: DrawHull(g, s, percent, charging, offline, shell, fill, gold, goldEdge, 4.5f, 4.5f, false); break;                    default: DrawCurrent(g, s, percent, charging, offline, shell, fill, gold, goldEdge); break;
                }
            }
            return bmp;
        }

        // ---------- 0 现行版 ----------
        static void DrawCurrent(Graphics g, float s, int percent, bool charging, bool offline,
                                Color shell, Color fill, Color gold, Color goldEdge)
        {
            using (GraphicsPath path = RoundRect(4 * s, 8 * s, 20 * s, 16 * s, 3 * s))
            using (Pen pen = new Pen(shell, 2f * s))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
            using (SolidBrush b = new SolidBrush(shell))
                g.FillRectangle(b, 25 * s, 13 * s, 4 * s, 6 * s);
            if (!offline)
            {
                int p = Math.Max(0, Math.Min(100, percent));
                float w = (float)Math.Round(16 * s * p / 100.0);
                if (w > 0) using (SolidBrush b = new SolidBrush(fill)) g.FillRectangle(b, 7 * s, 11 * s, w, 10 * s);
            }
            if (charging && !offline) DrawBolt(g, s, gold, goldEdge, 0, 1f);
        }

        // ---------- 1 / 5 圆润（5 = 粗闪电）----------
        static void DrawRounded(Graphics g, float s, int percent, bool charging, bool offline,
                                Color shell, Color fill, Color gold, Color goldEdge, bool boldBolt)
        {
            float bx = 4 * s, by = 8 * s, bw = 20 * s, bh = 16 * s;
            float r = boldBolt ? 7 * s : 6 * s;

            // 正极头：圆头小柱
            using (SolidBrush b = new SolidBrush(shell))
            using (GraphicsPath nub = RoundRect(24.2f * s, 12.6f * s, 5 * s, 6.8f * s, 2.4f * s))
                g.FillPath(b, nub);

            // 内部电量条（先画，随后描边盖住溢出部分）
            if (!offline)
            {
                int p = Math.Max(0, Math.Min(100, percent));
                float ix = 6.4f * s, iy = 10.4f * s, iw = 15.2f * s, ih = 11.2f * s, ir = 4.2f * s;
                float w = (float)Math.Round(iw * p / 100.0);
                if (w > 0)
                {
                    if (w < ir * 2) w = Math.Min(iw, ir * 2);
                    using (SolidBrush b = new SolidBrush(fill))
                    using (GraphicsPath fp = RoundRect(ix, iy, w, ih, ir))
                        g.FillPath(b, fp);
                }
            }

            // 外壳描边（后画，压住电量条边缘）
            using (GraphicsPath path = RoundRect(bx, by, bw, bh, r))
            using (Pen pen = new Pen(shell, 2.2f * s))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            if (charging && !offline) DrawBolt(g, s, gold, goldEdge, boldBolt ? 1 : 0, boldBolt ? 1.18f : 1f);
        }

        // ---------- 2 胶囊 ----------
        static void DrawCapsule(Graphics g, float s, int percent, bool charging, bool offline,
                                Color shell, Color fill, Color gold, Color goldEdge)
        {
            float bx = 3.5f * s, by = 8.5f * s, bw = 21 * s, bh = 15 * s;
            float r = bh / 2f;   // 两端全圆

            using (SolidBrush b = new SolidBrush(shell))
            using (GraphicsPath nub = RoundRect(24.8f * s, 13 * s, 4.4f * s, 6 * s, 2.2f * s))
                g.FillPath(b, nub);

            if (!offline)
            {
                int p = Math.Max(0, Math.Min(100, percent));
                float ix = 5.6f * s, iy = 10.6f * s, iw = 16.6f * s, ih = 10.8f * s, ir = ih / 2f;
                float w = (float)Math.Round(iw * p / 100.0);
                if (w > 0)
                {
                    if (w < ir * 2) w = Math.Min(iw, ir * 2);
                    using (SolidBrush b = new SolidBrush(fill))
                    using (GraphicsPath fp = RoundRect(ix, iy, w, ih, ir))
                        g.FillPath(b, fp);
                }
            }

            using (GraphicsPath path = RoundRect(bx, by, bw, bh, r))
            using (Pen pen = new Pen(shell, 2.2f * s))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
            {
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }

            if (charging && !offline) DrawBolt(g, s, gold, goldEdge, 0, 1f);
        }

        // ---------- 3 甜甜圈 ----------
        static void DrawDonut(Graphics g, float s, int percent, bool charging, bool offline,
                              Color shell, Color fill, Color gold, Color goldEdge)
        {
            float cx = 16 * s, cy = 16 * s, rad = 11 * s;
            Color track = Color.FromArgb(199, 203, 209);

            using (Pen pen = new Pen(offline ? track : shell, 3.2f * s))
                g.DrawEllipse(pen, cx - rad, cy - rad, rad * 2, rad * 2);

            if (!offline)
            {
                int p = Math.Max(0, Math.Min(100, percent));
                if (p > 0)
                {
                    using (Pen pen = new Pen(fill, 3.2f * s))
                    {
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        // 从 12 点顺时针
                        g.DrawArc(pen, cx - rad, cy - rad, rad * 2, rad * 2, -90, 360f * p / 100f);
                    }
                }
            }

            if (charging && !offline) DrawBolt(g, s, gold, goldEdge, 1, 0.52f);
        }

        // ---------- 4 实心圆角 ----------
        static void DrawFilled(Graphics g, float s, int percent, bool charging, bool offline,
                               Color shell, Color fill, Color gold, Color goldEdge)
        {
            float bx = 4 * s, by = 8.5f * s, bw = 20 * s, bh = 15 * s;

            using (SolidBrush b = new SolidBrush(shell))
            using (GraphicsPath nub = RoundRect(24.2f * s, 13 * s, 5 * s, 6 * s, 2.4f * s))
                g.FillPath(b, nub);

            using (SolidBrush b = new SolidBrush(shell))
            using (GraphicsPath body = RoundRect(bx, by, bw, bh, 6 * s))
                g.FillPath(b, body);

            // 白色内胆
            float ix = 6.2f * s, iy = 10.7f * s, iw = 15.6f * s, ih = 10.6f * s;
            using (SolidBrush b = new SolidBrush(Color.White))
            using (GraphicsPath inner = RoundRect(ix, iy, iw, ih, 4f * s))
                g.FillPath(b, inner);

            if (!offline)
            {
                int p = Math.Max(0, Math.Min(100, percent));
                float w = (float)Math.Round(iw * p / 100.0);
                if (w > 0)
                {
                    float ir = 4f * s;
                    if (w < ir * 2) w = Math.Min(iw, ir * 2);
                    using (SolidBrush b = new SolidBrush(fill))
                    using (GraphicsPath fp = RoundRect(ix, iy, w, ih, ir))
                        g.FillPath(b, fp);
                }
            }

            if (charging && !offline) DrawBolt(g, s, gold, goldEdge, 1, 0.88f);
        }

        // ---------- 闪电 ----------
        // mode: 0 = 现行版实心多边形 / 1 = 实心多边形 + 白色描边光晕 / 2 = 圆头粗折线
        static void DrawBolt(Graphics g, float s, Color gold, Color goldEdge, int mode, float scale, float cx = 16f, float cy = 16f)
        {
            if (scale <= 0) scale = 1f;
            PointF[] pts = new PointF[]
            {
                new PointF(18.4f, 6.6f), new PointF(10.8f, 17.2f), new PointF(15.6f, 17.2f),
                new PointF(12.8f, 27.0f), new PointF(21.6f, 14.6f), new PointF(16.6f, 14.6f)
            };
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF((float)((cx + (pts[i].X - 16) * scale) * s),
                                    (float)((cy + (pts[i].Y - 16) * scale) * s));

            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddLines(pts);
                if (mode == 2)
                {
                    using (Pen pen = new Pen(gold, 2.6f * s))
                    {
                        pen.LineJoin = LineJoin.Round;
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawPath(pen, p);
                    }
                    using (Pen pen = new Pen(goldEdge, 0.9f * s))
                    {
                        pen.LineJoin = LineJoin.Round;
                        pen.StartCap = LineCap.Round;
                        pen.EndCap = LineCap.Round;
                        g.DrawPath(pen, p);
                    }
                }
                else
                {
                    if (mode == 1)
                    {
                        // 白色光晕：保证闪电压在绿/橙/红填充上也清晰
                        using (Pen halo = new Pen(Color.FromArgb(235, 255, 255, 255), 3.4f * s))
                        {
                            halo.LineJoin = LineJoin.Round;
                            g.DrawPath(halo, p);
                        }
                    }
                    using (SolidBrush b = new SolidBrush(gold))
                        g.FillPath(b, p);
                    using (Pen pen = new Pen(goldEdge, (mode == 1 ? 1.2f : 1f) * s))
                    {
                        pen.LineJoin = LineJoin.Round;
                        g.DrawPath(pen, p);
                    }
                }
            }
        }

        // ---------- 6 / 7 / 8 / 9 弧底横条：形状仍是横的，只是底边由直线换成一道连续圆弧 ----------
        static void DrawHull(Graphics g, float s, int percent, bool charging, bool offline,
                             Color shell, Color fill, Color gold, Color goldEdge,
                             float sag, float topR, bool withTerminal)
        {
            float x = 4f * s, y = 9f * s, w = 22f * s, h = 12f * s;

            // 正极头（横条右端的小柱）
            if (withTerminal)
            {
                float nubH = 6f * s;
                using (SolidBrush b = new SolidBrush(shell))
                using (GraphicsPath nub = RoundRect(x + w + 0.6f * s, y + h / 2 - nubH / 2, 4f * s, nubH, 1.8f * s))
                    g.FillPath(b, nub);
            }

            using (GraphicsPath hull = HullPath(x, y, w, h, sag * s, topR * s))
            {
                // 电量：还是横条，从左往右涨；底边跟着弧线走
                if (!offline)
                {
                    int p = Math.Max(0, Math.Min(100, percent));
                    float fx = x + 2.2f * s, fy = y + 2.6f * s;
                    float fw = (w - 4.4f * s) * p / 100f;
                    float fh = h - 5.2f * s;
                    if (fw > 0)
                    {
                        using (GraphicsPath clip = HullPath(x, y, w, h, sag * s, topR * s))
                        {
                            GraphicsState st = g.Save();
                            g.SetClip(clip);
                            using (SolidBrush b = new SolidBrush(fill))
                                g.FillRectangle(b, fx, fy, fw, fh);
                            g.Restore(st);
                        }
                    }
                }
                using (Pen pen = new Pen(shell, 2.3f * s))
                    g.DrawPath(pen, hull);
            }

            if (charging && !offline)
                DrawBolt(g, s, gold, goldEdge, 1, 0.78f, 16f, 15f);
        }
        // ---------- 工具 ----------
        /// <summary>
        /// 弧底横条：平顶 + 顶部两角圆角 + 底部一道连续圆弧。
        /// sag = 圆弧的矢高（弧度大小），topR = 顶部两角的圆角半径。
        /// </summary>
        static GraphicsPath HullPath(float x, float y, float w, float h, float sag, float topR)
        {
            GraphicsPath p = new GraphicsPath();
            // 由"弦长 w、矢高 sag"反解半径：R = ((w/2)^2 + sag^2) / (2*sag)
            float R = (w * w / 4f + sag * sag) / (2f * sag);
            float cx = x + w / 2f;
            float cy = y + h + sag - R;              // 圆心在端点线之上
            double th = Math.Atan2(R - sag, w / 2f) * 180.0 / Math.PI;

            p.AddLine(x + topR, y, x + w - topR, y);
            p.AddArc(x + w - topR * 2, y, topR * 2, topR * 2, 270, 90);                 // 右上角
            p.AddLine(x + w, y + topR, x + w, y + h);
            p.AddArc(cx - R, cy - R, R * 2, R * 2, (float)th, (float)(180 - 2 * th));   // 底部圆弧
            p.AddLine(x, y + h, x, y + topR);
            p.AddArc(x, y, topR * 2, topR * 2, 180, 90);                               // 左上角
            p.CloseFigure();
            return p;
        }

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

        public static Color LevelColor(int percent)
        {
            if (percent <= 15) return Color.FromArgb(234, 67, 53);
            if (percent <= 40) return Color.FromArgb(255, 167, 38);
            return Color.FromArgb(52, 168, 83);
        }
    }
}
