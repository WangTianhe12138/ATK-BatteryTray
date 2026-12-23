// ChargeWatch.cs —— 双通道并行监测 ATK 设备的插拔 / 电量 / 充电状态
// 用法: ChargeWatch.exe [秒数]
//
// 背景：鼠标插 USB-C 充电线时，Windows 可能让它以独立设备枚举（usagePage 0xFF04），
// 而 2.4G 接收器是另一条通道（usagePage 0xFF02）。两条通道必须同时打开才能确定
// "充电状态到底能从哪条链路读出来"，否则会漏掉一半证据。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace AtkTray
{
    static class ChargeWatch
    {
        static string LogPath = @"F:\workspace\atk-tray\build\chargewatch.log";
        static StreamWriter _w;
        static volatile int _gen;

        static void W(string s)
        {
            string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] " + s;
            Console.WriteLine(line);
            Console.Out.Flush();
            try
            {
                if (_w != null) { _w.WriteLine(line); _w.Flush(); }
            }
            catch { }
        }

        static string Tag(ushort usagePage)
        {
            if (usagePage == AtkDongle.COMPX_MOUSE_USAGE_PAGE) return "直连鼠标(0xFF04)";
            if (usagePage == AtkDongle.COMPX_USAGE_PAGE) return "2.4G接收器(0xFF02)";
            return "0x" + usagePage.ToString("x4");
        }

        // 每条通道一个工作线程：各自轮询自己的电量，互不阻塞
        static void Worker(int gen, string tag, AtkDongle dg, bool isReceiver)
        {
            string lastRaw = "";
            int lastPct = -1;
            bool lastChg = false;
            DateTime lastLog = DateTime.MinValue;
            DateTime lastOnline = DateTime.MinValue;
            DateTime lastTimeline = DateTime.MinValue;
            DateTime lastStatus = DateTime.MinValue;
            string lastStatusFrame = "";

            while (_gen == gen)
            {
                Stopwatch sw = Stopwatch.StartNew();
                BatteryInfo b;
                try { b = dg.GetBatteryCached(); }
                catch { break; }
                sw.Stop();

                if (b.Raw.Length > 0 && b.Raw != lastRaw)
                {
                    W(tag + " 电量帧=" + b.Raw +
                      "  -> " + b.Percent + "%  充电位[6]=" + (b.Charging ? "1(充电中)" : "0(未充电)") +
                      "  " + b.VoltageMv + "mV  " + sw.ElapsedMilliseconds + "ms");
                    if (b.Percent != lastPct || b.Charging != lastChg)
                    {
                        W("    >>> 变化! [" + tag + "] " + lastPct + "%/" + (lastChg ? "充电中" : "放电中") +
                          "  ->  " + b.Percent + "%/" + (b.Charging ? "充电中" : "放电中"));
                        lastPct = b.Percent;
                        lastChg = b.Charging;
                    }
                    lastRaw = b.Raw;
                }
                else if (b.Raw.Length == 0 && (DateTime.Now - lastLog).TotalSeconds > 10)
                {
                    W(tag + " 无响应 (" + sw.ElapsedMilliseconds + "ms)，该通道暂时不回电量帧");
                    lastLog = DateTime.Now;
                }

                // 连续时间线：即使数值没变也每 10 秒记一行，方便画充电位随时间的变化
                if (b.Raw.Length > 0 && (DateTime.Now - lastTimeline).TotalSeconds >= 10)
                {
                    lastTimeline = DateTime.Now;
                    W(tag + " [时间线] " + b.Percent + "%  充电位[6]=" + (b.Charging ? "1" : "0") +
                      "  " + b.VoltageMv + "mV");
                }

                // cmd10 ReportMouseStatus：状态位掩码，可能藏有独立的充电状态位
                if ((DateTime.Now - lastStatus).TotalSeconds >= 8)
                {
                    lastStatus = DateTime.Now;
                    try
                    {
                        byte[] sf = dg.Command(AtkDongle.CMD_REPORT_MOUSE_STATUS, 400);
                        if (sf != null)
                        {
                            string hex = AtkDongle.Hex(sf);
                            if (hex != lastStatusFrame)
                            {
                                W(tag + " 鼠标状态帧(cmd10)=" + hex);
                                lastStatusFrame = hex;
                            }
                        }
                    }
                    catch { }
                }

                // 接收器额外确认鼠标是否还在线（2.4G 链路是否活着）
                if (isReceiver && (DateTime.Now - lastOnline).TotalSeconds > 15)
                {
                    lastOnline = DateTime.Now;
                    int status; string rf;
                    try
                    {
                        if (dg.GetMouseOnline(out status, out rf))
                            W(tag + " 鼠标在线: status=" + status + " RF=" + rf);
                        else
                            W(tag + " 鼠标离线（2.4G 链路无响应）");
                    }
                    catch { }
                }

                Thread.Sleep(500);
            }
            W(tag + " 通道线程结束");
        }

        static void Main(string[] args)
        {
            int seconds = args.Length > 0 ? int.Parse(args[0]) : 600;
            try { _w = new StreamWriter(LogPath, false, Encoding.UTF8); _w.AutoFlush = true; } catch { }

            W("=== 充电状态监测开始，" + seconds + " 秒 ===");
            W("请在此期间插拔鼠标的 USB-C 充电线 / 2.4G 接收器，任何变化都会立刻记录。");

            Dictionary<string, AtkDongle> chans = new Dictionary<string, AtkDongle>();
            string lastSig = "";
            DateTime end = DateTime.Now.AddSeconds(seconds);

            while (DateTime.Now < end)
            {
                string sig = AtkDongle.DevicesSignature();
                if (sig != lastSig)
                {
                    lastSig = sig;
                    _gen++;
                    foreach (KeyValuePair<string, AtkDongle> kv in chans)
                    {
                        try { kv.Value.Dispose(); } catch { }
                    }
                    chans.Clear();

                    W("### 设备集合变化 gen=" + _gen);
                    if (sig.Length == 0) W("  (当前没有任何 ATK 设备在线)");

                    foreach (AtkDeviceInfo d in AtkDongle.EnumerateAll())
                    {
                        string key = "0x" + d.UsagePage.ToString("x4");
                        if (d.UsagePage != AtkDongle.COMPX_USAGE_PAGE &&
                            d.UsagePage != AtkDongle.COMPX_MOUSE_USAGE_PAGE) continue;
                        if (d.Usage != AtkDongle.COMPX_USAGE) continue;
                        if (d.OutLen < 17 || d.InLen < 17) continue;
                        if (chans.ContainsKey(key)) continue;

                        AtkDongle dg = AtkDongle.Open(d.Path);
                        if (dg == null) { W("  打开失败: " + key); continue; }

                        chans[key] = dg;
                        string tag = Tag(d.UsagePage);
                        int gen = _gen;
                        Thread th = new Thread(delegate() { Worker(gen, tag, dg, d.UsagePage == AtkDongle.COMPX_USAGE_PAGE); });
                        th.IsBackground = true;
                        th.Start();
                        W(">>> 打开通道: " + tag + "  pid=0x" + d.Pid.ToString("x4") +
                          "  in=" + d.InLen + " out=" + d.OutLen + "  产品=" + d.Product);
                    }
                    if (chans.Count == 0) W("  (没有可用的 Compx 通道)");
                    W("");
                }
                Thread.Sleep(1000);
            }

            _gen++;
            foreach (KeyValuePair<string, AtkDongle> kv in chans)
            {
                try { kv.Value.Dispose(); } catch { }
            }
            W("=== 监测结束 ===");
            if (_w != null) { _w.Flush(); _w.Close(); }
        }
    }
}
