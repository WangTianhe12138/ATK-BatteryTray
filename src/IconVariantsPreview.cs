// IconVariantsPreview.cs —— 渲染所有候选风格，供用户挑选
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

namespace AtkTray
{
    static class IconVariantsPreview
    {
        class State
        {
            public int Percent;
            public bool Charging;
            public bool Offline;
            public string Label;
            public State(int p, bool c, bool o, string l) { Percent = p; Charging = c; Offline = o; Label = l; }
        }

        static readonly State[] States = new State[]
        {
            new State(100, false, false, "100%"),
            new State(75,  false, false, "75%"),
            new State(40,  false, false, "40%"),
            new State(15,  false, false, "15%"),
            new State(5,   false, false, "5%"),
            new State(60,  true,  false, "充电"),
            new State(0,   false, true,  "离线"),
        };

        static void Main(string[] args)
        {
            string dir = args.Length > 0 ? args[0] : "preview_variants";
            Directory.CreateDirectory(dir);

            int cell = 72, pad = 10, labelH = 22;

            for (int st = 0; st < BatteryIconVariants.StyleCount; st++)
            {
                using (Bitmap sheet = StyleSheet(st, cell, pad, labelH))
                {
                    string tag = BatteryIconVariants.StyleNames[st].Split(' ')[0];
                    sheet.Save(Path.Combine(dir, "style_" + tag + ".png"), ImageFormat.Png);
                }
            }

            using (Bitmap cmp = CompareSheet(cell, pad, labelH))
                cmp.Save(Path.Combine(dir, "compare_all.png"), ImageFormat.Png);

            using (Bitmap b1 = CompareRange(new int[] { 0, 1, 2, 3, 4, 5 }, 80, 12, 26))
                b1.Save(Path.Combine(dir, "compare_batch1.png"), ImageFormat.Png);

            using (Bitmap dome = DomeSheet(90, 12, 26))
                dome.Save(Path.Combine(dir, "compare_dome.png"), ImageFormat.Png);

            Console.WriteLine("已输出到 " + Path.GetFullPath(dir));
        }

        // 指定风格集合的对比图
        static Bitmap CompareRange(int[] ids, int cell, int pad, int labelH)
        {
            int left = 190;
            int w = left + States.Length * (cell + pad) + pad;
            int h = 34 + ids.Length * (labelH + cell + pad) + 40 + ids.Length * (36 + 12) + 10;

            Bitmap sheet = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.White);
                using (Font hf = new Font("Microsoft YaHei", 11f, FontStyle.Bold))
                using (Font sf = new Font("Microsoft YaHei", 9f))
                {
                    int hx = left;
                    foreach (State s in States)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(70, 70, 70)))
                            g.DrawString(s.Label, sf, tb, hx + 2, 10);
                        hx += cell + pad;
                    }
                    int y = 34;
                    foreach (int st in ids)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                            g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, 6, y + cell / 2 - 8);
                        int x = left;
                        foreach (State s in States)
                        {
                            using (Bitmap b = BatteryIconVariants.Render(st, s.Percent, s.Charging, s.Offline, cell))
                                g.DrawImage(b, x, y);
                            x += cell + pad;
                        }
                        y += labelH + cell + pad;
                    }
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                        g.DrawString("32px 实际托盘尺寸", hf, tb, 6, y + 8);
                    y += 32;
                    foreach (int st in ids)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                            g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, 6, y + 10);
                        int x = left;
                        using (Bitmap b1 = BatteryIconVariants.Render(st, 40, false, false, 32))
                            g.DrawImage(b1, x, y);
                        x += 42;
                        using (Bitmap b2 = BatteryIconVariants.Render(st, 60, true, false, 32))
                            g.DrawImage(b2, x, y);
                        y += 48;
                    }
                }
            }
            return sheet;
        }

        // 只对比拱形系（6~9），放大展示
        static Bitmap DomeSheet(int cell, int pad, int labelH)
        {
            int[] ids = new int[] { 6, 7, 8, 9 };
            int left = 190;
            int w = left + States.Length * (cell + pad) + pad;
            int h = 34 + ids.Length * (labelH + cell + pad) + 40 + ids.Length * (36 + 12) + 10;

            Bitmap sheet = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.White);
                using (Font hf = new Font("Microsoft YaHei", 11f, FontStyle.Bold))
                using (Font sf = new Font("Microsoft YaHei", 9f))
                {
                    int hx = left;
                    foreach (State s in States)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(70, 70, 70)))
                            g.DrawString(s.Label, sf, tb, hx + 2, 10);
                        hx += cell + pad;
                    }
                    int y = 34;
                    foreach (int st in ids)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                            g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, 6, y + cell / 2 - 8);
                        int x = left;
                        foreach (State s in States)
                        {
                            using (Bitmap b = BatteryIconVariants.Render(st, s.Percent, s.Charging, s.Offline, cell))
                                g.DrawImage(b, x, y);
                            x += cell + pad;
                        }
                        y += labelH + cell + pad;
                    }
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                        g.DrawString("32px 实际托盘尺寸", hf, tb, 6, y + 8);
                    y += 32;
                    foreach (int st in ids)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                            g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, 6, y + 10);
                        int x = left;
                        using (Bitmap b1 = BatteryIconVariants.Render(st, 40, false, false, 32))
                            g.DrawImage(b1, x, y);
                        x += 42;
                        using (Bitmap b2 = BatteryIconVariants.Render(st, 60, true, false, 32))
                            g.DrawImage(b2, x, y);
                        y += 48;
                    }
                }
            }
            return sheet;
        }

        // 单个风格：浅色底一行 + 深色底一行
        static Bitmap StyleSheet(int st, int cell, int pad, int labelH)
        {
            int w = States.Length * (cell + pad) + pad;
            int h = labelH + cell + pad * 2 + cell + pad * 2;
            Bitmap sheet = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.White);
                using (SolidBrush dark = new SolidBrush(Color.FromArgb(32, 32, 32)))
                    g.FillRectangle(dark, 0, labelH + cell + pad, w, cell + pad * 2);

                using (Font hf = new Font("Microsoft YaHei", 11f, FontStyle.Bold))
                using (Font sf = new Font("Microsoft YaHei", 8.5f))
                {
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                        g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, pad, 4);

                    int x = pad;
                    foreach (State s in States)
                    {
                        using (Bitmap b = BatteryIconVariants.Render(st, s.Percent, s.Charging, s.Offline, cell))
                        {
                            g.DrawImage(b, x, labelH);
                            g.DrawImage(b, x, labelH + cell + pad);
                        }
                        using (SolidBrush tb2 = new SolidBrush(Color.FromArgb(90, 90, 90)))
                            g.DrawString(s.Label, sf, tb2, x + 2, labelH + cell - 2);
                        x += cell + pad;
                    }
                }
            }
            return sheet;
        }

        // 总对比：行=风格（64px），底部再给每种风格的 32px 实际托盘尺寸
        static Bitmap CompareSheet(int cell, int pad, int labelH)
        {
            int n = BatteryIconVariants.StyleCount;
            int left = 140;
            int small = 34;
            int w = left + States.Length * (cell + pad) + pad;
            int h = 34 + n * (labelH + cell + pad) + 40 + n * (small + 10) + 10;

            Bitmap sheet = new Bitmap(w, h);
            using (Graphics g = Graphics.FromImage(sheet))
            {
                g.Clear(Color.White);

                using (Font hf = new Font("Microsoft YaHei", 10f, FontStyle.Bold))
                using (Font sf = new Font("Microsoft YaHei", 8.5f))
                {
                    int hx = left;
                    foreach (State s in States)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(70, 70, 70)))
                            g.DrawString(s.Label, sf, tb, hx + 2, 10);
                        hx += cell + pad;
                    }

                    int y = 34;
                    for (int st = 0; st < n; st++)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                            g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, 6, y + cell / 2 - 8);
                        int x = left;
                        foreach (State s in States)
                        {
                            using (Bitmap b = BatteryIconVariants.Render(st, s.Percent, s.Charging, s.Offline, cell))
                                g.DrawImage(b, x, y);
                            x += cell + pad;
                        }
                        y += labelH + cell + pad;
                    }

                    // 分隔
                    using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                        g.DrawString("实际托盘尺寸 32px：40% / 充电", hf, tb, 6, y + 6);
                    y += 30;

                    for (int st = 0; st < n; st++)
                    {
                        using (SolidBrush tb = new SolidBrush(Color.FromArgb(30, 30, 30)))
                            g.DrawString(BatteryIconVariants.StyleNames[st], hf, tb, 6, y + small / 2 - 8);
                        int x = left;
                        using (Bitmap b1 = BatteryIconVariants.Render(st, 40, false, false, small))
                            g.DrawImage(b1, x, y);
                        x += small + 10;
                        using (Bitmap b2 = BatteryIconVariants.Render(st, 60, true, false, small))
                            g.DrawImage(b2, x, y);
                        y += small + 10;
                    }
                }
            }
            return sheet;
        }
    }
}
