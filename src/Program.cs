// Program.cs —— ATK 2.4G 接收器电量托盘程序
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace AtkTray
{
    #region 设置 / 日志

    static class Settings
    {
        public static string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ATKBattery");
        public static string FilePath = Path.Combine(Dir, "settings.ini");

        /// <summary>轮询间隔（秒）。默认 180：鼠标电量变化很慢，
        /// 短间隔只会多占接收器通道；设备主动推送与 2 秒 USB 监视器不受它影响。</summary>
        public static int PollSeconds = 180;
        public static int LowThreshold = 20;
        public static string DeviceLabel = "";   // 留空 = 自动识别
        public static bool NotifyLow = true;
        /// <summary>用户是否开启了开机自启（意图，权威来源）</summary>
        public static bool AutoStart = false;
        /// <summary>最近一次"可信"电量百分比（-1=还没有）。
        /// 可信 = 非充电派生值。充电期间鼠标本体通道报的是充电端电压派生值（假），
        /// 不能存进来；这个值用于充电中托盘显示"充电前真实电量"，并跨重启保留。</summary>
        public static int LastPercent = -1;
        /// <summary>LastPercent 的记录时刻（unix 秒，0=未知）</summary>
        public static long LastPercentTime = 0;

        /// <summary>日期时间转 unix 秒（.NET 4.0 没有 DateTimeOffset.ToUnixTimeSeconds）</summary>
        public static long UnixSeconds(DateTime t)
        {
            return (long)(t.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        /// <summary>unix 秒转本地时间</summary>
        public static DateTime FromUnixSeconds(long s)
        {
            if (s <= 0) return DateTime.MinValue;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(s).ToLocalTime();
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim();
                    string v = line.Substring(i + 1).Trim();
                    try
                    {
                        if (k == "PollSeconds") PollSeconds = Math.Max(10, int.Parse(v));
                        else if (k == "LowThreshold") LowThreshold = Math.Max(1, Math.Min(99, int.Parse(v)));
                        else if (k == "DeviceLabel") DeviceLabel = v;
                        else if (k == "NotifyLow") NotifyLow = v == "1";
                        else if (k == "AutoStart") AutoStart = v == "1";
                        else if (k == "LastPercent") LastPercent = (int)Math.Max(-1, Math.Min(100, long.Parse(v)));
                        else if (k == "LastPercentTime") LastPercentTime = long.Parse(v);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new string[]
                {
                    "PollSeconds=" + PollSeconds,
                    "LowThreshold=" + LowThreshold,
                    "DeviceLabel=" + DeviceLabel,
                    "NotifyLow=" + (NotifyLow ? "1" : "0"),
                    "AutoStart=" + (AutoStart ? "1" : "0"),
                    "LastPercent=" + LastPercent,
                    "LastPercentTime=" + LastPercentTime,
                });
            }
            catch (Exception e) { Log.Write("保存设置失败: " + e.Message); }
        }
    }

    static class Log
    {
        static readonly object Sync = new object();
        static string LogPath = Path.Combine(Settings.Dir, "app.log");

        public static void Write(string s)
        {
            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(Settings.Dir);
                    File.AppendAllText(LogPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + s + Environment.NewLine);
                    var fi = new FileInfo(LogPath);
                    if (fi.Length > 512 * 1024)
                    {
                        string old = File.ReadAllText(LogPath);
                        File.WriteAllText(LogPath, old.Substring(old.Length / 2));
                    }
                }
                catch { }
            }
        }
    }

    #endregion

    #region 托盘主体

    class TrayApp : ApplicationContext
    {
        NotifyIcon _tray;
        ContextMenuStrip _menu;
        ToolStripMenuItem _statusItem;
        ToolStripMenuItem _autoStartItem;
        System.Windows.Forms.Timer _timer;
        System.Windows.Forms.Timer _uiTimer;
        System.Windows.Forms.Timer _fastTimer;   // 每 2 秒检查 USB 供电接入，插线即时刷新
        int _pollBusy;                          // 轮询防重入标记
        AtkDongle _dongle;
        PollResult _pendingResult;
        int _percent = -1;
        bool _charging;
        /// <summary>最近一次"非充电状态下"读到的电量（充电期间设备报的百分比不可信，见 Apply()）</summary>
        int _preChargePercent = -1;
        /// <summary>充电前真实电量的记录时刻</summary>
        DateTime _preChargeTime = DateTime.MinValue;
        /// <summary>当前显示的百分比是不是"实时读数"（false = 充电中沿用充电前的读数）</summary>
        bool _chargingValueLive;
        /// <summary>当前通道是不是 2.4G 接收器（它报的是真实 SOC）</summary>
        bool _isDongleChannel;

        /// <summary>
        /// 充电期间**鼠标本体(USB-C)通道**的百分比一律不可信。
        /// 2026-12-25 首次实测：真实 55% 时本体通道插线 3 分钟内跳到 95%（充电端电压饱和）；
        /// 2026-12-28 补充实测：真值 45%（接收器通道 3858mV）时，本体通道插线**第一帧**
        /// 就报 55%（3913mV）—— 充电端子电压一被抬高，电压→百分比映射就跟着虚增。
        /// 所以本体通道在充电中一律不采用其百分比，改用"充电前最后一次真实读数"。
        /// （2.4G 接收器通道走无线链路，报的是真实 SOC，不受此影响。）
        /// </summary>
        const int ChargeSaturationMv = 4150;   // 保留作日志参照：≥该电压即已明显被充到充电端电压
        bool _online;
        bool _lowNotified;
        string _modelName = "";
        string _fwVersion = "";      // 鼠标固件版本（命令 18，连接时查一次）
        string _devicesSig = "";
        BatteryInfo _pushedBattery;
        int _pushedOnline = -1;   // -1=无推送, 0=离线, 1=在线
        int _lastKnownPercent = -1;
        DateTime _lastKnownTime = DateTime.MinValue;
        bool _wasConnected;            // 上一轮是否连上了设备（用于状态迁移日志）
        bool _wiredPresent;            // 鼠标是否处于 USB-C 直连（= 充电中）
        bool _lastWired;
        bool _usbFailedPresent;        // 是否存在"USB 已插入但读不到描述符"的节点（charge-only 线在充电）
        bool _lastUsbFailed;
        bool _receiverPresentHint;     // 快速监视器缓存：2.4G 接收器是否在线
        DateTime _noDeviceSince = DateTime.MinValue;   // 开始找不到设备的时间
        DateTime _lastNoDeviceNote = DateTime.MinValue; // 上次"仍未找到设备"提示时间

        class PollResult
        {
            public BatteryInfo Battery;
            public bool Online;
            public int Status;
            public string Rf = "";
            public string Model = "";
            public int Cid, Mid;
            public bool ReceiverPresent;
            public bool Direct;
            /// <summary>当前通道连的是 2.4G 接收器（电量权威）还是鼠标本体</summary>
            public bool IsDongle;
            /// <summary>鼠标是否以 USB-C 直连模式枚举出来（= 正在充电）</summary>
            public bool Wired;
            /// <summary>是否存在"USB 已插入但读不到描述符"的节点（charge-only 线接鼠标时会出现）</summary>
            public bool UsbFailed;
            /// <summary>上述失败节点的诊断信息（实例号 @ 端口），仅日志用</summary>
            public string UsbFailedInfo = "";
        }

        public TrayApp()
        {
            _statusItem = new ToolStripMenuItem("正在连接...");
            _statusItem.Enabled = false;
            _autoStartItem = new ToolStripMenuItem("开机自动启动");
            _autoStartItem.Checked = IsAutoStartEnabled();
            _autoStartItem.CheckOnClick = false;
            _autoStartItem.Click += delegate { ToggleAutoStart(); };

            ToolStripMenuItem refresh = new ToolStripMenuItem("立即刷新");
            refresh.Click += delegate { Poll(); };
            ToolStripMenuItem label = new ToolStripMenuItem("设置...");
            label.Click += delegate { Configure(); };
            ToolStripMenuItem logItem = new ToolStripMenuItem("打开日志目录");
            logItem.Click += delegate
            {
                try { Directory.CreateDirectory(Settings.Dir); System.Diagnostics.Process.Start(Settings.Dir); }
                catch (Exception e) { Log.Write("打开日志目录失败: " + e.Message); }
            };
            ToolStripMenuItem about = new ToolStripMenuItem("关于");
            about.Click += delegate { ShowAbout(); };
            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { ExitApp(); };

            _menu = new ContextMenuStrip();
            _menu.Items.Add(_statusItem);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(refresh);
            _menu.Items.Add(label);
            _menu.Items.Add(_autoStartItem);
            _menu.Items.Add(logItem);
            _menu.Items.Add(about);
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(exit);

            _tray = new NotifyIcon();
            _tray.Icon = BatteryIcon.Get(0, false, true);
            _tray.Text = "ATK 电量";
            _tray.ContextMenuStrip = _menu;
            _tray.Visible = true;
            _tray.DoubleClick += delegate { Poll(); };

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = Settings.PollSeconds * 1000;
            _timer.Tick += delegate { Poll(); };
            _timer.Start();

            // 快速监视 USB 供电状态：插上/拔掉充电线时立刻刷新图标，
            // 不用等一整个轮询周期（用户可能把间隔设成 600s，那样反馈太慢）
            _fastTimer = new System.Windows.Forms.Timer();
            _fastTimer.Interval = 2000;
            _fastTimer.Tick += delegate { CheckUsbCharge(); };
            _fastTimer.Start();

            // UI 泵：后台线程把结果放进队列，由 UI 线程取用并刷新图标
            _uiTimer = new System.Windows.Forms.Timer();
            _uiTimer.Interval = 500;
            _uiTimer.Tick += delegate
            {
                // 先处理设备主动推送的电量（插线充电的即时反馈）
                BatteryInfo pushed = Interlocked.Exchange(ref _pushedBattery, null);
                if (pushed != null) ApplyPush(pushed);

                // 再处理设备主动推送的在线状态（鼠标睡眠/唤醒时设备会推 cmd3）
                int pushedOnline = Interlocked.Exchange(ref _pushedOnline, -1);
                if (pushedOnline >= 0) ApplyOnline(pushedOnline == 1);

                PollResult r = Interlocked.Exchange(ref _pendingResult, null);
                if (r != null) Apply(r);
            };
            _uiTimer.Start();

            Log.Write("程序启动, 轮询间隔 " + Settings.PollSeconds + "s");
            if (Settings.LastPercent >= 0)
            {
                // 恢复上一次记录的可信电量：万一启动时鼠标正在充电，
                // 托盘也能显示"充电前真实电量"而不是"电量未知"
                _preChargePercent = Settings.LastPercent;
                _preChargeTime = Settings.FromUnixSeconds(Settings.LastPercentTime);
                Log.Write("恢复上次记录电量: " + _preChargePercent + "%  记录于 " +
                          (_preChargeTime == DateTime.MinValue ? "未知时间" : _preChargeTime.ToString("yyyy-MM-dd HH:mm:ss")));
            }
            Poll();
        }

        void Poll()
        {
            // 防重入：轮询是后台线程，快速监视器可能同时触发一次，避免两个线程抢同一个通道
            if (Interlocked.CompareExchange(ref _pollBusy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    // 先确认 2.4G 接收器还在不在：拔出后旧的 HID 句柄已经失效，
                    // 必须显式释放并置空，否则再插回来时 _dongle != null 不会重建通道。
                    bool receiverPresent = AtkDongle.IsReceiverPresent();
                    if (_dongle != null && !_dongle.IsDirectMouse && !receiverPresent)
                    {
                        Log.Write("检测到 2.4G 接收器已拔出，释放通道…");
                        try { _dongle.Dispose(); } catch { }
                        _dongle = null;
                        _wasConnected = false;
                        _devicesSig = "";
                    }

                    if (_dongle == null)
                    {
                        _dongle = AtkDongle.Open();
                        if (_dongle != null)
                        {
                            _dongle.Log += delegate(string s) { Log.Write(s); };
                            // 设备主动上报电量/充电变化时立刻刷新图标（插线充电能即时反馈）
                            _dongle.BatteryPushed += delegate(BatteryInfo b)
                            {
                                Interlocked.Exchange(ref _pushedBattery, b);
                            };
                            _dongle.OnlinePushed += delegate(bool online)
                            {
                                Interlocked.Exchange(ref _pushedOnline, online ? 1 : 0);
                            };
                            _devicesSig = AtkDongle.DevicesSignature();
                            Log.Write("已连接" + (_dongle.IsDongle ? "2.4G 接收器" : "鼠标本体(USB-C 直连)") +
                                     ": " + _dongle.Device.Product);
                            // 固件版本：连上时查一次（命令 18），之后复用
                            _fwVersion = _dongle.GetMouseVersion();
                            if (_fwVersion.Length > 0) Log.Write("鼠标固件版本: " + _fwVersion);
                            if (!_wasConnected)
                            {
                                Log.Write("设备状态: 未连接 -> 已连接");
                                _wasConnected = true;
                            }
                            _noDeviceSince = DateTime.MinValue;
                        }
                        else
                        {
                            // 没找到设备：只在状态变化和每 2 分钟提示一次，避免刷屏
                            if (_wasConnected)
                            {
                                Log.Write("设备状态: 已连接 -> 未连接（未找到 ATK 设备，图标显示未连接）");
                                _wasConnected = false;
                            }
                            if (_noDeviceSince == DateTime.MinValue) _noDeviceSince = DateTime.Now;
                            if ((DateTime.Now - _lastNoDeviceNote).TotalMinutes >= 2)
                            {
                                _lastNoDeviceNote = DateTime.Now;
                                Log.Write("仍未找到 ATK 设备（已等待 " +
                                          (int)(DateTime.Now - _noDeviceSince).TotalSeconds + " 秒）");
                            }
                        }
                    }
                    PollResult res = new PollResult();
                    res.Wired = AtkDongle.IsWiredMousePresent();
                    _wiredPresent = res.Wired;
                    if (res.Wired != _lastWired)
                    {
                        Log.Write("鼠标 USB-C 直连状态: " + (res.Wired ? "已连接(充电中)" : "未连接"));
                        _lastWired = res.Wired;
                    }
                    res.UsbFailed = AtkDongle.IsUsbEnumerationFailedPresent();
                    _usbFailedPresent = res.UsbFailed;
                    if (res.UsbFailed != _lastUsbFailed)
                    {
                        res.UsbFailedInfo = AtkDongle.GetUsbFailedNodeInfo();
                        Log.Write("USB 供电节点: " + (res.UsbFailed
                                ? "已检测到(疑似接上 USB 充电) " + res.UsbFailedInfo
                                : "无"));
                        _lastUsbFailed = res.UsbFailed;
                    }
                    if (_dongle != null)
                    {
                        res.ReceiverPresent = true;
                        res.Direct = _dongle.IsDirectMouse;
                        res.IsDongle = _dongle.IsDongle;
                        res.Battery = _dongle.GetBatteryCached();
                        _dongle.GetMouseOnline(out res.Status, out res.Rf);
                        res.Online = res.Status == 1;
                        res.Model = _dongle.GetMouseModel(out res.Cid, out res.Mid);

                        // 设备集合真的变了（插拔 / 模式切换）才重连，避免每轮都打断读操作
                        string sig = AtkDongle.DevicesSignature();
                        if (sig != _devicesSig)
                        {
                            Log.Write("设备集合变化，重连通道…");
                            _devicesSig = sig;
                            try { _dongle.Dispose(); } catch { }
                            _dongle = null;
                            _dongle = AtkDongle.Open();
                            if (_dongle != null)
                            {
                                _dongle.Log += delegate(string s) { Log.Write(s); };
                                Log.Write("重连成功: " + (_dongle.IsDongle ? "2.4G 接收器" : "鼠标本体(USB-C 直连)"));
                                _fwVersion = _dongle.GetMouseVersion();
                                if (_fwVersion.Length > 0) Log.Write("鼠标固件版本: " + _fwVersion);
                                res.Direct = _dongle.IsDirectMouse;
                                res.IsDongle = _dongle.IsDongle;
                                res.Battery = _dongle.GetBatteryCached();
                                _dongle.GetMouseOnline(out res.Status, out res.Rf);
                                res.Online = res.Status == 1;
                                res.Model = _dongle.GetMouseModel(out res.Cid, out res.Mid);
                            }
                        }
                        else if (!res.Direct && res.Battery == null && !res.Online)
                        {
                            // 通道还在但读不到数据：鼠标可能休眠，丢弃通道下次重连
                            Log.Write("通道无响应，释放通道下次重连…");
                            try { _dongle.Dispose(); } catch { }
                            _dongle = null;
                            _devicesSig = "";
                            _wasConnected = false;
                        }
                    }
                    Interlocked.Exchange(ref _pendingResult, res);
                }
                catch (Exception e)
                {
                    Log.Write("轮询异常: " + e.Message);
                    Interlocked.Exchange(ref _pendingResult, new PollResult());
                }
                finally
                {
                    Interlocked.Exchange(ref _pollBusy, 0);
                }
            });
        }

        /// <summary>
        /// 快速检查 USB 供电接入状态（每 2 秒）。
        /// 插上 charge-only 充电线时，Windows 会立刻生成 VID_0000&amp;PID_0002 失败节点，
        /// 这里一发现变化就立即重新轮询，让闪电图标第一时间出现。
        /// </summary>
        void CheckUsbCharge()
        {
            try
            {
                bool wired = AtkDongle.IsWiredMousePresent();
                bool failed = AtkDongle.IsUsbEnumerationFailedPresent();
                bool receiver = AtkDongle.IsReceiverPresent();
                if (wired == _wiredPresent && failed == _usbFailedPresent && receiver == _receiverPresentHint)
                    return;
                Log.Write("USB 状态变化: 直连=" + wired + " 供电节点=" + failed + " 接收器=" + receiver + " → 立即刷新");
                _receiverPresentHint = receiver;
                Poll();
            }
            catch (Exception e) { Log.Write("USB 状态检查失败: " + e.Message); }
        }

        /// <summary>
        /// 发一条系统通知。
        /// 优先走现代 toast（Windows 11 原生横幅，需 AUMID 注册），失败再回退经典气泡。
        /// 经典气泡在 Win11 26H2 上会被系统静默丢弃，所以只是兜底。
        /// </summary>
        void Notify(string title, string body, ToolTipIcon icon)
        {
            string logo = SaveToastLogo();
            try
            {
                if (Toast.Show(title, body, "ATK 电池托盘", logo))
                {
                    Log.Write("通知(现代toast): " + title + " — " + body +
                              (logo.Length > 0 ? "  [横幅图标=" + _percent + "%]" : ""));
                    return;
                }
            }
            catch (Exception e) { Log.Write("现代通知异常，回退气泡: " + e.Message); }
            try { _tray.ShowBalloonTip(5000, title, body, icon); }
            catch (Exception e) { Log.Write("气泡通知失败: " + e.Message); }
        }

        /// <summary>
        /// 把当前电量的胶囊图标存成 PNG，供通知横幅的 appLogoOverride 使用，
        /// 这样横幅左上角的图标会跟着电量变（红/橙/绿 + 充电闪电），和托盘一致。
        /// </summary>
        string SaveToastLogo()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ATKBattery");
                Directory.CreateDirectory(dir);
                string p = Path.Combine(dir, "toast_logo.png");
                int pct = _percent >= 0 ? _percent : 0;
                bool offline = _percent < 0;
                using (Bitmap bmp = BatteryIcon.RenderBitmap(pct, _charging && !offline, offline, 256))
                    bmp.Save(p, ImageFormat.Png);
                return p;
            }
            catch (Exception e)
            {
                Log.Write("横幅图标生成失败: " + e.Message);
                return null;
            }
        }

        /// <summary>
        /// 记住一次"可信"的电量读数并落盘。
        /// 充电中（鼠标本体通道报充电端电压派生值）的读数不会走到这里，
        /// 所以 settings.ini 里的 LastPercent 永远是真实的剩余电量，
        /// 用来在充电期间（甚至重启程序后）显示"充电前读数"，而不是"电量未知"。
        /// </summary>
        void RememberPercent(int pct)
        {
            if (pct < 0 || pct > 100) return;
            if (pct == Settings.LastPercent) return;     // 没变化就不写盘
            Settings.LastPercent = pct;
            Settings.LastPercentTime = Settings.UnixSeconds(DateTime.Now);
            Settings.Save();
        }

        /// <summary>设备主动推送电量时的即时刷新（插线充电能立刻看到闪电图标）</summary>
        void ApplyPush(BatteryInfo b)
        {
            try
            {
                if (b == null || !b.Ok) return;
                bool wasCharging = _charging;
                int oldPercent = _percent;

                // 充电判据与 Apply() 保持一致：设备自报的充电位 OR 鼠标处于 USB-C 直连模式
                // OR 出现"USB 已插入读不到描述符"节点（charge-only 线）—— 此时 b.Ok 已是 true，
                // 即鼠标在 2.4G 上确实有响应，两个条件组合才判充电。
                _charging = b.Charging || _wiredPresent || _usbFailedPresent;

                // 同 Apply()：走鼠标本体通道时，充电期间的百分比是充电端电压派生值
                // （2026-12-28 实测：真值 45% 时本体通道插线第一帧就报 55%），
                // 一律不采用；走 2.4G 接收器通道时，报的是无线链路上的真实 SOC，直接采用。
                bool bodyPath = !_isDongleChannel;
                bool derived = _charging && bodyPath;
                bool valid = b.Percent >= 0 && b.Percent <= 100;
                bool trusted = valid && !derived;
                if (trusted)
                {
                    _percent = b.Percent;
                    _preChargePercent = b.Percent;
                    _preChargeTime = DateTime.Now;
                    _chargingValueLive = _charging;
                    RememberPercent(b.Percent);
                }
                else
                {
                    _chargingValueLive = false;
                    if (_percent < 0)
                    {
                        _percent = _preChargePercent;
                        Log.Write("推送采用充电前读数: " + (_percent >= 0 ? _percent + "%" : "（本机还没有插线前的历史读数）") +
                                  "（设备上报 " + b.Percent + "%/" + b.VoltageMv + "mV，充电端电压派生值，不采用）");
                    }
                }

                _lastKnownPercent = _percent;
                _lastKnownTime = DateTime.Now;

                string name = Settings.DeviceLabel.Length > 0 ? Settings.DeviceLabel
                              : (_modelName.Length > 0 ? _modelName : "ATK 2.4G 接收器");

                _tray.Icon = BatteryIcon.Get(_percent, _charging, false);
                _tray.Text = Truncate(name + ": " + _percent + "%" + (_charging ? " 充电中" : ""), 63);

                string detail = name + " · " + _percent + "%";
                if (_charging) detail += _chargingValueLive ? " · 充电中（实时电量）" : " · 充电中（显示充电前读数）";
                _statusItem.Text = "状态：" + detail;

                if (wasCharging != _charging)
                {
                    Log.Write("推送: 充电状态 " + (wasCharging ? "充电中" : "未充电") + " -> " +
                              (_charging ? "充电中" : "未充电") + "  电量 " + _percent + "%" +
                              (_charging ? "  通道=" + (_isDongleChannel ? "2.4G 接收器" : "鼠标本体") +
                                           (_chargingValueLive ? "（实时）" : "（充电前读数）") : ""));
                    if (_charging)
                        Notify("ATK 鼠标", "检测到充电中，当前电量 " + _percent + "%。", ToolTipIcon.Info);
                }
                if (oldPercent >= 0 && oldPercent != _percent)
                    Log.Write("推送: 电量 " + oldPercent + "% -> " + _percent + "%");
            }
            catch (Exception e) { Log.Write("推送刷新失败: " + e.Message); }
        }

        /// <summary>设备推送的鼠标在线状态变化（睡眠/唤醒）时刷新提示文案</summary>
        void ApplyOnline(bool online)
        {
            try
            {
                if (_percent < 0) return;      // 设备本身不在，不用管
                if (_online == online) return;
                _online = online;

                string name = Settings.DeviceLabel.Length > 0 ? Settings.DeviceLabel
                              : (_modelName.Length > 0 ? _modelName : "ATK 2.4G 接收器");
                double ageMin = (DateTime.Now - _lastKnownTime).TotalMinutes;
                string stale = ageMin < 1 ? "刚刚" : ((int)ageMin) + " 分钟前";

                if (!online)
                {
                    _tray.Text = Truncate(name + ": " + _lastKnownPercent + "%（鼠标离线）", 63);
                    _statusItem.Text = "状态：" + name + " · " + _lastKnownPercent + "%" +
                                       " · 鼠标离线（休眠中，数据" + stale + "）";
                }
                else
                {
                    _tray.Text = Truncate(name + ": " + _lastKnownPercent + "%" + (_charging ? " 充电中" : ""), 63);
                    _statusItem.Text = "状态：" + name + " · " + _lastKnownPercent + "%" +
                                       (_charging ? " · 充电中" : "") + " · 鼠标在线" +
                                       (_fwVersion.Length > 0 ? " · 固件 " + _fwVersion : "");
                }
            }
            catch (Exception e) { Log.Write("在线状态刷新失败: " + e.Message); }
        }

        void Apply(PollResult res)
        {
            try
            {
                BatteryInfo battery = res.Battery;
                bool online = res.Online;
                string rf = res.Rf;

                // 设备本身在不在?
                if (!res.ReceiverPresent)
                {
                    _percent = -1;
                    if (res.Wired)
                    {
                        // 接收器没插，但鼠标插在 USB-C 上 —— 依然是"在充电"，别报未连接
                        _charging = true;
                        _tray.Icon = BatteryIcon.Get(0, true, false);
                        _tray.Text = "ATK 鼠标: USB-C 充电中";
                        _statusItem.Text = "状态：ATK F1 PRO · USB-C 直连充电中 · 未接 2.4G 接收器（电量需接收器读取）";
                        return;
                    }
                    if (res.UsbFailed)
                    {
                        // 接收器没插，但有"USB 已插入读不到描述符"的节点 —— 可能是 charge-only 线在充电。
                        // 这里没有任何 ATK 侧证据，只能标为"疑似"，避免误报。
                        bool wasChargingUsb = _charging;
                        _charging = true;
                        _tray.Icon = BatteryIcon.Get(0, true, false);
                        _tray.Text = "ATK 鼠标: 疑似 USB-C 充电中";
                        _statusItem.Text = "状态：ATK F1 PRO · 疑似 USB-C 供电已接入 · 未接 2.4G 接收器（电量需接收器读取）";
                        if (!wasChargingUsb)
                            Log.Write("充电状态变化: 未充电 -> 充电中（USB 供电已接入，未接 2.4G 接收器）");
                        return;
                    }
                    _charging = false;
                    _tray.Icon = BatteryIcon.Get(0, false, true);
                    _tray.Text = "ATK 接收器未连接";
                    _statusItem.Text = "状态：未找到 ATK 2.4G 接收器";
                    return;
                }

                // 型号名：优先用户自定义，其次官方型号表，最后回退到通用名
                if (res.Model.Length > 0 && _modelName.Length == 0) _modelName = res.Model;

                string name = Settings.DeviceLabel.Length > 0 ? Settings.DeviceLabel
                              : (_modelName.Length > 0 ? _modelName : "ATK 2.4G 接收器");

                // 直连鼠标(插着 USB-C)时读不到电量不算离线
                if (battery == null || !battery.Ok)
                {
                    // 鼠标休眠导致接收器不回数据 —— 显示上次已知电量（带时效标记），
                    // 而不是报"离线"，避免用户以为设备掉了
                    bool haveCache = _lastKnownPercent >= 0 &&
                                     (DateTime.Now - _lastKnownTime).TotalMinutes < 30;
                    if (haveCache)
                    {
                        _percent = _lastKnownPercent;
                        _tray.Icon = BatteryIcon.Get(_percent, _charging, false);
                        string stale = "（" + ((DateTime.Now - _lastKnownTime).TotalMinutes < 1
                                            ? "刚刚" : ((int)(DateTime.Now - _lastKnownTime).TotalMinutes) + " 分钟前") + "）";
                        _tray.Text = Truncate(name + ": " + _percent + "%" + (_charging ? " 充电中" : ""), 63);
                        _statusItem.Text = "状态：" + name + " · " + _percent + "%" +
                                           (_charging ? " · 充电中（电量为充电前读数）" : "") +
                                           (res.Direct ? " · USB-C 直连" : " · 鼠标休眠中，数据" + stale);
                        return;
                    }

                    _percent = -1;
                    // 插着 USB-C（正在充电）时读不到电量 ≠ 鼠标离线，别报"离线"
                    bool wiredNow = res.Wired || res.UsbFailed || _wiredPresent || _usbFailedPresent;
                    if (wiredNow)
                    {
                        _charging = true;
                        _chargingValueLive = false;
                        // 读不到新数据时仍显示"充电前最后一次真实读数"（跨重启从 settings.ini 恢复），
                        // 绝不用"电量未知"这种等于没信息的文案
                        if (_preChargePercent >= 0)
                        {
                            _percent = _preChargePercent;
                            _tray.Icon = BatteryIcon.Get(_percent, true, false);
                            _tray.Text = Truncate(name + ": " + _percent + "% 充电中", 63);
                            _statusItem.Text = "状态：" + name + " · " + _percent +
                                               "% · 充电中（显示充电前读数）· 鼠标已休眠，暂读不到实时数据";
                        }
                        else
                        {
                            _tray.Icon = BatteryIcon.Get(0, true, false);
                            _tray.Text = Truncate(name + ": 充电中", 63);
                            _statusItem.Text = "状态：" + name +
                                               " · 充电中 · 尚未记录到插线前的电量，拔线后自动刷新真实电量";
                        }
                        return;
                    }
                    _tray.Icon = BatteryIcon.Get(0, false, true);
                    if (res.Direct)
                    {
                        _tray.Text = Truncate(name + ": USB-C 已连接", 63);
                        _statusItem.Text = "状态：" + name + " · USB-C 直连 · 等待电量数据";
                    }
                    else
                    {
                        _tray.Text = Truncate(name + ": 鼠标离线", 63);
                        _statusItem.Text = "状态：" + name + " · 鼠标离线（休眠中，稍后自动重试）";
                    }
                    return;
                }

                bool wasCharging = _charging;
                int oldPercent = _percent;

                // 充电判据（可信度从高到低）：
                //   1) 设备自己报的充电位 —— 接收器上恒为 0，但**鼠标本体通道上是准的**
                //      （2026-12-25 实测：本体充电时 frame[6]=1，接收器上永远 0）
                //   2) 鼠标以 USB-C 有线模式枚举出来（插的是带数据线芯的线）
                //   3) 出现"USB 已插入但读不到描述符"的节点（charge-only 线）
                //      且鼠标在 2.4G 上有响应（battery.Ok）—— 两者组合才判充电，避免其它坏设备误报
                bool chargingByUsb = res.UsbFailed && battery.Ok;
                _charging = battery.Charging || res.Wired || chargingByUsb;

                // 充电期间设备报的"百分比"分两种情况，要区别对待（见 NOTES.md 4.11/4.14）：
                //   A. 鼠标本体(USB-C 直连)通道：报的是**充电端电压派生值**，
                //      插上瞬间端子电压就被充到 4.2V 附近，读数直接饱和
                //      （实测 55% → 3 分钟内跳到 95% → 40 分钟不动）；
                //      **而且从插线的第一帧起就已经被抬高**：
                //      2026-12-28 实测真值 45%（接收器通道 3858mV），
                //      插线后本体通道立刻报 55%（3913mV）—— 充电端子电压抬高，
                //      电压→百分比映射随之虚增。所以充电中本体通道的百分比**一律不采用**，
                //      哪怕电压还没到 4150mV。
                //   B. 2.4G 接收器通道：报的是鼠标经无线链路上报的电池 SOC，
                //      与充电端电压无关，是真值，可以直接用（还会随充电真实上涨）。
                bool bodyPath = !res.IsDongle;
                bool derived = _charging && bodyPath;
                bool valid = battery.Percent >= 0 && battery.Percent <= 100;
                bool trusted = valid && !derived;
                _isDongleChannel = res.IsDongle;

                if (trusted)
                {
                    _percent = battery.Percent;
                    _preChargePercent = battery.Percent;
                    _preChargeTime = DateTime.Now;
                    _chargingValueLive = _charging;
                    RememberPercent(battery.Percent);
                    if (_charging && !wasCharging)
                        Log.Write("充电中读到可信读数（接收器通道的真实 SOC）: " + battery.Percent +
                                  "%  电压=" + battery.VoltageMv + "mV");
                }
                else
                {
                    // 充电端电压派生值：不采用，保持充电前的真实读数
                    _chargingValueLive = false;
                    if (_percent < 0)
                    {
                        _percent = _preChargePercent;
                        Log.Write("采用充电前读数: " + (_percent >= 0 ? _percent + "%" : "（本机还没有插线前的历史读数）") +
                                  "（本体通道此时上报 " + battery.Percent +
                                  "%/" + battery.VoltageMv + "mV，是充电端电压派生值，不采用" +
                                  (battery.VoltageMv >= ChargeSaturationMv ? "；电压已明显被充到充电端电压区间" : "") + "）");
                    }
                }

                _lastKnownPercent = _percent;
                _lastKnownTime = DateTime.Now;
                _online = online;

                // 设备在，但拿不到可信百分比（例如刚插上充电、还没有"充电前"的读数可沿用）
                if (_percent < 0)
                {
                    _tray.Icon = BatteryIcon.Get(0, _charging, false);
                    if (_charging)
                    {
                        // 宁可不显示数字，也不用"电量未知"糊弄用户；
                        // 一旦拔线（恢复供电状态）就会自动刷新成真实电量。
                        _tray.Text = Truncate(name + ": 充电中", 63);
                        _statusItem.Text = "状态：" + name +
                                           " · 充电中 · 尚未记录到插线前的电量，拔线后自动刷新真实电量";
                        Log.Write("充电中但无可用读数：设备上报 " + battery.Percent + "%/" +
                                  battery.VoltageMv + "mV 属充电端电压派生值，且本机没有插线前的历史读数");
                    }
                    else
                    {
                        _tray.Text = Truncate(name + ": 电量未知", 63);
                        _statusItem.Text = "状态：" + name + " · 电量未知";
                    }
                    return;
                }

                _tray.Icon = BatteryIcon.Get(_percent, _charging, false);

                // 数据新鲜度：鼠标休眠时读到的是上一次推送的缓存，Ok=true 但可能已经过时，
                // 不能当成实时值糊弄用户 —— 超过 2 分钟就标出来。
                double ageMin = battery.Timestamp == DateTime.MinValue
                    ? 0 : (DateTime.Now - battery.Timestamp).TotalMinutes;
                bool dataStale = ageMin >= 2;

                _tray.Text = Truncate(name + ": " + _percent + "%" + (_charging ? " 充电中" : "") +
                                      (dataStale ? "（数据较旧）" : ""), 63);

                string detail = name + " · " + _percent + "%";
                if (_charging) detail += _chargingValueLive ? " · 充电中（实时电量）" : " · 充电中（显示充电前读数）";
                if (res.Wired || res.Direct) detail += " · USB-C 直连";
                else if (chargingByUsb) detail += " · USB-C 供电已接入";
                else if (!online) detail += " · 鼠标离线";
                if (dataStale) detail += " · 数据来自 " + ((int)ageMin) + " 分钟前";
                if (_fwVersion.Length > 0) detail += " · 固件 " + _fwVersion;
                _statusItem.Text = "状态：" + detail;

                if (Settings.NotifyLow && !_charging && _percent <= Settings.LowThreshold && _percent > 0 && !_lowNotified)
                {
                    _lowNotified = true;
                    Notify("ATK 鼠标电量偏低",
                        "剩余电量 " + _percent + "%，请及时充电或更换电池。", ToolTipIcon.Warning);
                    Log.Write("低电量提醒: " + _percent + "%");
                }
                if (_percent > Settings.LowThreshold + 5) _lowNotified = false;

                if (wasCharging != _charging)
                {
                    Log.Write("充电状态变化: " + (_charging ? "充电中" : "已停止充电") +
                              (_charging ? "（设备此时上报 " + battery.Percent + "%" +
                                           (trusted ? "，接收器通道的真实 SOC，采用为实时电量"
                                                    : "，是充电端电压派生值，不采用；显示充电前读数 " + _percent + "%") + "）" : ""));
                    if (_charging)
                        _tray.ShowBalloonTip(3000, "ATK 鼠标", "检测到充电中，当前电量 " + _percent + "%。", ToolTipIcon.Info);
                }
                Log.Write("推送: " + _percent + "%  充电=" + _charging + "  USB-C直连=" + _wiredPresent +
                          "  USB供电节点=" + _usbFailedPresent);
                if (oldPercent >= 0 && oldPercent != _percent)
                    Log.Write("电量: " + oldPercent + "% -> " + _percent + "%");
                else if (oldPercent < 0)
                    Log.Write("当前电量: " + _percent + "%  充电=" + _charging + "  电压=" + battery.VoltageMv +
                              "mV  鼠标在线=" + online + "  RF=" + rf + "  型号=" +
                              (_modelName.Length > 0 ? _modelName : "未知") +
                              "  cid/mid=" + res.Cid + "," + res.Mid);
            }
            catch (Exception e) { Log.Write("更新界面失败: " + e.Message); }
        }

        void Configure()
        {
            using (Form f = new Form())
            {
                f.Text = "ATK 电量托盘 - 设置";
                f.ClientSize = new Size(380, 190);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = false;
                f.StartPosition = FormStartPosition.CenterScreen;

                Label l1 = new Label { Text = "轮询间隔(秒)", Left = 20, Top = 25, Width = 100 };
                TextBox t1 = new TextBox { Left = 140, Top = 22, Width = 80, Text = Settings.PollSeconds.ToString() };
                Label l2 = new Label { Text = "低电量提醒阈值(%)", Left = 20, Top = 60, Width = 120 };
                TextBox t2 = new TextBox { Left = 140, Top = 57, Width = 80, Text = Settings.LowThreshold.ToString() };
                Label l3 = new Label { Text = "设备名称(可留空)", Left = 20, Top = 95, Width = 110 };
                TextBox t3 = new TextBox { Left = 140, Top = 92, Width = 200, Text = Settings.DeviceLabel };
                CheckBox c1 = new CheckBox { Text = "低电量时弹出气泡通知", Left = 20, Top = 130, Checked = Settings.NotifyLow };

                Button ok = new Button { Text = "保存", Left = 250, Top = 128, Width = 80 };
                Button cancel = new Button { Text = "取消", Left = 140, Top = 128, Width = 80, DialogResult = DialogResult.Cancel };
                ok.Click += delegate
                {
                    try
                    {
                        Settings.PollSeconds = Math.Max(10, int.Parse(t1.Text.Trim()));
                        Settings.LowThreshold = Math.Max(1, Math.Min(99, int.Parse(t2.Text.Trim())));
                        Settings.DeviceLabel = t3.Text.Trim();
                        Settings.NotifyLow = c1.Checked;
                        Settings.Save();
                        _timer.Interval = Settings.PollSeconds * 1000;
                        Log.Write("设置已保存: 间隔=" + Settings.PollSeconds + "s 阈值=" + Settings.LowThreshold + "% 名称=" + Settings.DeviceLabel);
                        f.DialogResult = DialogResult.OK;
                    }
                    catch { MessageBox.Show("请输入有效的数字", "提示"); }
                };
                f.Controls.AddRange(new Control[] { l1, t1, l2, t2, l3, t3, c1, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                f.ShowDialog();
            }
        }

        void ShowAbout()
        {
            string ver = "1.0";
            try { ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString(); } catch { }
            MessageBox.Show(
                "ATK 2.4G 接收器电量托盘 v" + ver + "\n\n" +
                "直接通过 USB HID 协议读取 ATK / Compx 接收器上报的电池电量，\n" +
                "不依赖官方 ATK HUB 客户端。\n\n" +
                "日志目录: " + Settings.Dir,
                "关于", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        static string Truncate(string s, int n)
        {
            return s.Length <= n ? s : s.Substring(0, n);
        }

        #region 开机自启

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValueName = "AtkBatteryTray";

        /// <summary>当前运行的 exe 绝对路径</summary>
        static string CurrentExePath()
        {
            try
            {
                string p = System.Reflection.Assembly.GetExecutingAssembly().Location;
                return p == null ? "" : p;
            }
            catch { return ""; }
        }

        /// <summary>读出注册表里当前的自启命令（去掉外层引号）</summary>
        static string ReadRunCommand()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (k == null) return "";
                    object v = k.GetValue(RunValueName);
                    if (v == null) return "";
                    return v.ToString().Trim().Trim('"');
                }
            }
            catch { return ""; }
        }

        static bool PathsEqual(string a, string b)
        {
            try
            {
                string x = System.IO.Path.GetFullPath(a).TrimEnd('\\');
                string y = System.IO.Path.GetFullPath(b).TrimEnd('\\');
                return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
            }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        /// <summary>写入自启项，指向当前 exe</summary>
        static bool WriteRunCommand()
        {
            try
            {
                string exe = CurrentExePath();
                if (exe.Length == 0) return false;
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return false;
                    k.SetValue(RunValueName, "\"" + exe + "\"");
                }
                return true;
            }
            catch { return false; }
        }

        static bool DeleteRunCommand()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return false;
                    k.DeleteValue(RunValueName, false);
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 自启是否真的有效：注册表里必须有一项，且指向"当前这个 exe"。
        /// （旧实现只判断字符串里有没有 "AtkBatteryTray"，exe 被挪走后依然显示已勾选，
        ///   但开机时指向死路径、静默失效——这正是用户遇到的"设置了却不自启"。）
        /// </summary>
        static bool IsAutoStartEnabled()
        {
            string cmd = ReadRunCommand();
            if (cmd.Length == 0) return false;
            string cur = CurrentExePath();
            if (cur.Length == 0)
                return cmd.IndexOf("AtkBatteryTray", StringComparison.OrdinalIgnoreCase) >= 0;
            return PathsEqual(cmd, cur);
        }

        /// <summary>
        /// 启动时对开机自启做自愈：
        ///   意图为开但注册表项缺失/指向旧路径 → 用当前 exe 重写；
        ///   意图未设置但注册表项正好指向当前 exe（外部方式开启的）→ 采纳为开；
        ///   注册表项指向一个已不存在的旧路径 → 清理掉，别留一个静默失效的坑。
        /// </summary>
        void SyncAutoStart()
        {
            try
            {
                string cur = CurrentExePath();
                string cmd = ReadRunCommand();
                bool cmdValid = cmd.Length > 0 && cur.Length > 0 && PathsEqual(cmd, cur);

                if (Settings.AutoStart)
                {
                    if (!cmdValid)
                    {
                        if (WriteRunCommand())
                            Log.Write("开机自启已自动修复: 指向 " + cur +
                                      (cmd.Length > 0 ? "（原指向 " + cmd + "）" : "（原无此项）"));
                        else
                            Log.Write("开机自启自动修复失败：无法写入注册表");
                    }
                }
                else if (cmdValid)
                {
                    // 注册表里正好是当前 exe，说明是别处（任务管理器/其它方式）开的，采纳为开
                    Settings.AutoStart = true;
                    Settings.Save();
                    Log.Write("检测到系统里已有开机自启项，已记录为开启");
                }
                else if (cmd.Length > 0 &&
                         cmd.IndexOf("AtkBatteryTray", StringComparison.OrdinalIgnoreCase) >= 0 &&
                         !System.IO.File.Exists(cmd))
                {
                    // 陈旧指向：目标文件已经不在了，清掉，避免开机时静默失败
                    if (DeleteRunCommand())
                        Log.Write("已清理失效的开机自启指向: " + cmd);
                }
            }
            catch (Exception e) { Log.Write("开机自启自愈异常: " + e.Message); }
        }

        /// <summary>供 Main 调用的自启自愈入口（同时刷新菜单勾选状态）</summary>
        public void SyncAutoStartPublic()
        {
            SyncAutoStart();
            if (_autoStartItem != null) _autoStartItem.Checked = IsAutoStartEnabled();
        }

        void ToggleAutoStart()
        {
            try
            {
                bool want = !IsAutoStartEnabled();
                if (want)
                {
                    if (!WriteRunCommand())
                    {
                        Log.Write("设置开机自启失败：无法写入注册表");
                        return;
                    }
                }
                else
                {
                    DeleteRunCommand();
                }
                Settings.AutoStart = want;
                Settings.Save();
                _autoStartItem.Checked = want;
                Log.Write("开机自启: " + (want ? "开启" : "关闭") + " → " + CurrentExePath());
            }
            catch (Exception e) { Log.Write("设置开机自启失败: " + e.Message); }
        }

        #endregion

        void ExitApp()
        {
            _timer.Stop();
            if (_uiTimer != null) _uiTimer.Stop();
            if (_dongle != null) { try { _dongle.Dispose(); } catch { } _dongle = null; }
            _tray.Visible = false;
            _tray.Dispose();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_timer != null) { _timer.Stop(); _timer.Dispose(); }
                if (_uiTimer != null) { _uiTimer.Stop(); _uiTimer.Dispose(); }
                if (_dongle != null) { try { _dongle.Dispose(); } catch { } }
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }

    #endregion

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // 单实例
            bool created;
            using (Mutex m = new Mutex(true, "Local\\AtkBatteryTray_SingleInstance", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Settings.Load();
                try
                {
                    // 注册 AppUserModelID + 开始菜单快捷方式，
                    // 否则 Windows 11 上所有通知都会被系统静默丢弃
                    Toast.Init();
                    TrayApp app = new TrayApp();
                    // 自愈：开机自启若因 exe 被挪动而指向死路径，这里自动改回当前 exe
                    app.SyncAutoStartPublic();
                    Application.Run(app);
                }
                catch (Exception e)
                {
                    Log.Write("启动失败: " + e);
                    MessageBox.Show("启动失败: " + e.Message, "ATK 电量托盘");
                }
                GC.KeepAlive(m);
            }
        }
    }
}
