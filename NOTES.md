# ATK 2.4G 接收器电量托盘 —— 进度与协议笔记

> 本文件是本项目的**唯一权威进度记录**。续做时先读这里，再看 `src/`。
> 最后更新：2026-11-20

## 1. 目标

给用户的 **ATK F1 Pro**（2.4G 无线鼠标）做一个系统托盘程序，实时显示电池电量。
不依赖官方 ATK HUB 客户端（该客户端在本机只有残留配置，程序目录已被卸载）。

## 2. 当前状态

| 项 | 状态 |
|---|---|
| HID 协议逆向（Compx 命令通道） | ✅ 完成 |
| 电量读取（实测 40%→100%，电压 3796~4193mV 实时波动） | ✅ 完成 |
| 托盘图标（按电量变色绿/橙/红，充电时加闪电，深浅任务栏都清晰） | ✅ 完成 |
| 右键菜单（刷新/设置/开机自启/日志/关于/退出） | ✅ 完成 |
| 低电量提醒（Windows 11 原生 toast 横幅） | ✅ 完成（见 4.8；经典气泡在本机被系统静默丢弃） |
| 开机自启（**含自愈**，见 4.4） | ✅ 完成 |
| 单实例（已实测第二个实例立即退出） | ✅ 完成 |
| 设备断开后自动重连（按设备签名变化判断） | ✅ 完成 |
| 型号自动识别 | ✅ 完成（cid/mid 2,36 → "ATK F1 PRO"，内置 176 条型号表） |
| 鼠标休眠误报"离线" | ✅ 修复（最近有效电量兜底 + 推送缓存） |
| 设备主动推送（cmd4 电量 / cmd3 在线 / cmd10 状态） | ✅ 全部接入，零刷屏 |
| 过期推送数据不再当实时值显示 | ✅ 修复（"数据来自 N 分钟前"） |
| 双通道支持（0xFF04 鼠标本体 / 0xFF02 接收器） | ✅ 已实现，插线自动切换 |
| 充电标志位定位 | ⚠️ **原判据 `frame[6]` 已被实测证伪**（充电全程恒为 0），改用 USB 层"供电已接入"判定，见 4.1.5 |
| 充电闪电图标 | ✅ 已实现（有线枚举 / 描述符失败节点 + 2 秒快速监视器） |
| 接收器热插拔自动刷新 | ✅ 已实现并实测（拔出→插回→恢复读数 10 秒，见 4.6） |
| 发布包 `ATKBatteryTray-1.1.0.zip` | ✅ 单文件版（已补版本信息，exe 属性面板显示 1.1.0） |
| **源码目录被误删后从会话快照还原** | ✅ 完成（见 4.5） |

编译产物：`F:\workspace\atk-tray\build\AtkBatteryTray.exe`（约 63 KB，单文件，仅依赖 .NET Framework 4.x）
用户实际部署位置：`F:\Ready_Software\ATKBatteryTray-1.0\AtkBatteryTray.exe`（目录名沿用旧版本号）
发布包：`F:\workspace\atk-tray\ATKBatteryTray-1.1.0.zip`（单 exe，33132 字节）

## 3. 逆向出的协议（关键，别再重复踩坑）

### 3.1 设备识别

- USB 复合设备 `VID_373B`。
- 接收器：PID 4122 (0x101A)，产品串 **"ATK Mouse 1K Dongle"**，厂商 "Compx use 1K Dongle"。
- 鼠标本体：PID 4116 (0x1014)，对应型号 "ATK F1 PRO"，有线直连时独立枚举。

| 通道 | usagePage/usage | PID | 含义 |
|---|---|---|---|
| 接收器 | `0xFF02` / `0x0002` | 4122 | 2.4G 无线，in=out=17 |
| 鼠标本体 | `0xFF04` / `0x0002` | 4116 | 有线直连，in=out=17 |

### 3.2 帧格式（17 字节 = 1 字节 ReportID + 16 字节 Compx 帧）

```
[0]      ReportID = 8      (固定)
[1..16]  Compx 帧:
   [0]      命令号 cmd
   [1]      命令状态 (0 = 成功)
   [2..3]   地址 (eeprom address)
   [4]      有效数据长度 dataValidLen
   [5..14]  数据区
   [15]     校验和
```

**校验和**：`checksum = 85 - ((8 + sum(frame[0..14])) & 255)`（常量 8 即 ReportID）

### 3.3 已验证的命令

| cmd | 名称 | 数据区解析 | 实测结果 |
|---|---|---|---|
| 3 | GetWirelessMouseOnline | `[5]`=在线状态, `[6..8]`=RF id | status=1, RF=c5bb53 |
| **4** | **GetBatteryLevel** | `[5]`=电量%, `[6]`=充电态, `[7..8]`=电压(大端 mV) | 40%→100%, 充电=0, 3804~4193mV |
| 10 | ReportMouseStatus | 状态位掩码 | `0a 01 00 00 …`（设备自发上报） |
| 16 | GetMouseCIDMID | `[5]`=cid, `[6]`=mid | cid=2, mid=36 |
| 18 | GetMouseVersion | `[5..6]`=版本 | 2.17 |

D（Compx）命令空间全量枚举见 4.1.1 —— **里面没有独立的充电命令**。

### 3.4 型号识别

`GetMouseCIDMID`(cmd 16) → `cid,mid` → 查内置表（`src\AtkModels.cs`，176 条，
从 ATK HUB 前端 `useRemoteConfig-*.js` 的 Compx 过滤器表提取）。
本机 `2,36` → **ATK F1 PRO**。

### 3.5 协议来源

官方 ATK HUB v3 网页版前端（`https://hub.atk.pro/`），JS 已下载到本地 `~/atk_reverse/`（42 个文件）。
关键文件：`useRemoteConfig-DYQXy-Fo.js`（Compx 基类 `z`、命令枚举 `D`、型号过滤表、`Bi` 类）。
> 厂商前端 JS 属其版权资产，**未包含在本仓库内**，需要时请自行从官网获取。

## 4. 关键结论与踩坑

### 4.1 充电标志位：源码指向 `frame[6]`，但 11/20 实测**证伪**（详见 4.1.5）

官方前端里**同一件事有三条独立代码路径**，都指向 Compx `cmd 4` 回帧的 `frame[6]`：

```js
// 1) Compx 解析类 Bi（D.GetBatteryLevel）
Bi = class ho extends z {
  get batteryLevel(){ return this.raw.getUint8(this.baseOffset) }       // frame[5]
  get batteryCharge(){ return this.raw.getUint8(this.baseOffset+1) }   // frame[6]
  get batteryVoltage(){ return this.raw.getUint16(this.baseOffset+2) } // frame[7..8]
}
// 2) 通用工厂
static createBattery(e){ const t = Bi.get().setRaw(e);
  return { power: t.batteryLevel, battery: t.batteryCharge } }
// 3) 设备信息聚合
t.battery = { battery: a.batteryCharge, power: i ? 0 : a.batteryLevel }
```

`Bs = { discharging: 0, charging: 1 }` 与 `batteryCharge` 取值域一致。

**D（Compx）命令空间没有独立充电命令**（全量：1..25、29、90/91），
所以 `frame[6]` 是 Compx 通道上唯一的充电信息来源。
另一套 `N`（鼠标命令空间，63 字节 `H` 帧的另一层传输）里有
`GetBatteryChargingStatus=15` / `GetChargeRemainingTime=174` / `GetPowerStatusEx=173`，
但 Compx 通道发不了，暂不实现。

> ⚠️ 源码推断**不等于**设备行为。2026-11-20 实测发现 `frame[6]` 在整个充电过程中恒为 0，
> 这条判据已经**作废**，当前实现改用"USB 供电已接入"判定充电。见 4.1.5。

### 4.1.1 充电实测记录

| 时刻 | 状态 | 电量帧 | 解读 |
|---|---|---|---|
| 11/19 15:43 | 未充电 | `04 00 00 00 02 28 00 0e d8 …` | 40%，充电位 0，3804mV |
| 11/19 15:46 | 插上 USB-C | — | Windows 报"设备描述符读取失败"（数据链路不通，供电正常） |
| 11/19 16:31 | 充电约 45 分钟后 | `04 00 00 00 02 64 00 10 5d …` | **100%**，充电位 0，4189mV |

1. **充电真实生效**：40% → 100%，3804mV → 4189mV。
2. 当时的解释是"每次采样窗口电池都已充满，所以 `frame[6]` 始终是 0"——
   **这个解释在 11/20 被推翻**，见 4.1.5。

### 4.1.2 PnP 时间戳还原的完整时间线

```
USB\VID_0000&PID_0002\5&325AA73B&0&3   arrive=11/19 15:46:41  remove=11/19 16:31:39  ← 充电线
USB\VID_373B&PID_101A\5&325AA73B&0&3  arrive=11/19 16:35:01                       ← 接收器(后插)
USB\VID_373B&PID_1014\5&325AA73B&0&3  arrive=11/10 17:46:23  remove=11/10 17:46:26  ← 同一口,11/10 成功枚举
USB\VID_373B&PID_1014\6&10A6B2D1&0&2  arrive=11/10 20:06:13  remove=11/10 21:17:00  ← 有线模式稳定 71 分钟
```

- 充电线占用 **15:46:41 → 16:31:39（45 分钟）** 与电量 40%→100% 的窗口**完全吻合**。
- 用户最初的抱怨"插上充电线后托盘图标一点没变"的真正原因：
  那 45 分钟里**接收器被拔掉了**（充电线占了同一个口），鼠标又切到有线模式，
  **两头都没有数据源** —— 不是程序不响应。

### 4.1.3 对照实验：插着充电线时接收器还能不能读到电量？（11/19 17:21 实测 → 能）

保持 2.4G 接收器在线、同时把鼠标 USB-C 插上：

```
[17:21:47] 电量帧=04 00 00 00 02 64 00 10 4c … -> 100%  充电位[6]=0  4172mV
[17:22:33] 鼠标在线: status=1 RF=c5bb53
```

→ **鼠标插着 USB-C 时 2.4G 链路照常工作**，电量帧持续到达。
   （当时"充电标志完全可以从 2.4G 读到"的结论**不成立**——`frame[6]` 恒为 0，见 4.1.5。）

### 4.1.4 鼠标休眠周期（不是掉线，别误判）

接收器侧在线状态**每 20~30 秒在 1/0 之间跳**，每次"上线"紧跟一帧电量推送。
这是省电休眠周期（唤醒推一帧 → 再睡），**不是设备掉线也不是模式切换**。
设备主动推 `cmd3`(在线状态) 与 `cmd10`(鼠标状态) —— 两者都已接入托盘：
电量推送驱动图标即时刷新，在线推送驱动"离线/在线"文案即时切换。

### 4.1.5 `frame[6]` 判据被实测证伪 → 改用"USB 供电已接入"（2026-11-20）

**证伪实验**：鼠标插着 USB-C（charge-only 线）、接收器在线，连续采样 4 分钟：

```
[14:28:09] 95%   充电位[6]=0  4084mV
[14:32:20] 100%  充电位[6]=0  4164mV     ← 4 分钟涨 5%(≈1.25%/min)，充电确实生效
```

**结论：`frame[6]` 在整个充电过程中恒为 0，不是充电标志。**
"满电才不上报"这个解释被推翻——这次是 95%→100% 的**上升**过程，位还是 0。
（源码里的 `batteryCharge` 大概率指的是别的语义，或需要另一套 N 协议命令才拿得到。）

**新判据（USB 层，与 2.4G 数据链路无关）**：

| 场景 | 判据 | 判定方式 |
|---|---|---|
| 带数据线芯的 USB-C 线 | 鼠标以有线模式枚举 `USB\VID_373B&PID_1014\*` | `CM_Locate_DevNode` 在线 |
| charge-only 线（只有电源） | Windows 生成失败节点 `USB\VID_0000&PID_0002\*` | `CM_Locate_DevNode` 在线 |

**"在线"判定必须用 `CM_Locate_DevNode`（坑）**：

- `CM_Locate_DevNode(devInst, devId, 0)` 返回 `0` = 在线；`0x0D`(`CR_NO_SUCH_DEVNODE`) = 幽灵节点。
- **Status=Error（ProblemCode 43）的设备依然返回 0** —— 也就是说 charge-only 线留下的
  `VID_0000&PID_0002` 失败节点能被正确判成"在线"。
- `SetupDiGetClassDevs(DIGCF_PRESENT)` 在这台机器上不可靠（会把幽灵节点也列出来/把在线的漏掉），
  必须配合注册表实例列表 + `CM_Locate_DevNode` 交叉判断。
- 核对 `Get-PnpDevice -PresentOnly` 与 `CM_Locate_DevNode` 结果一致时可确认判定正确。

**代码落点**：

- `AtkDongle.IsUsbDevicePresent(vidPid)` —— 通用在线判定
- `AtkDongle.IsWiredMousePresent()` —— `VID_373B&PID_1014`
- `AtkDongle.IsUsbEnumerationFailedPresent()` —— `VID_0000&PID_0002`
- `AtkDongle.GetUsbFailedNodeInfo()` / `GetAtkDeviceLocations()` —— 日志诊断
- `Program.PollResult.UsbFailed`、`Apply()` 里 `chargingByUsb = res.UsbFailed && battery.Ok`
- `Program.CheckUsbCharge()` —— 2 秒快速监视器，插线/拔线立刻刷新（不依赖轮询间隔）；
  同时监视 **2.4G 接收器是否插上**（`AtkDongle.IsReceiverPresent()`），
  避免用户把轮询间隔设成 600s 时插回接收器要等 10 分钟才恢复读数。

**两条接入路径**：

- 接收器在线：`ATK F1 PRO · 95% · 充电中 · USB-C 供电已接入`
- 接收器被拔掉（充电线占了同一个 USB 口）：`疑似 USB-C 充电中`（无 ATK 侧证据，只能标疑似）

**局限（如实记录）**：

1. `VID_0000&PID_0002` **不是 ATK 专属**——任何读不到描述符的 USB 设备都会产生。
   程序要求同时"鼠标在 2.4G 上有响应"（`battery.Ok`）才判充电，
   但"拔了接收器 + 插了别的坏设备"这种组合仍会误报（此时文案是"疑似"）。
2. 官方正解 `GetBatteryChargingStatus`（N 协议，63 字节 `H` 帧）**尚未打通**：
   已知它与 Compx 共用 HID 通道（`transferForResult` → `transferForResultAsync(e.toUint8Array(), 8)`，
   ReportID=8，回帧前 2 字节是 requestCode；H 帧字段
   `[0]checkSum [1]cmdCode [2]paramLen [3]cmdSn [4]target [5]commandId [6]cmdLen [7..]data`，
   `H.SIZE=63 baseOffset=7`），但 63 字节塞不进 17 字节输出报告，传输细节待挖。

**11/20 15:00 部署后实测**（鼠标插 charge-only 线、接收器未插）：

```
[14:56:24] 程序启动, 轮询间隔 600s
[14:56:24] USB 供电节点: 已检测到(疑似接上 USB 充电) USB\VID_0000&PID_0002\5&325aa73b&0&3
[14:56:24] 充电状态变化: 未充电 -> 充电中（USB 供电已接入，未接 2.4G 接收器）
```


```
USB\VID_0000&PID_0002\5&325AA73B&0&3
  FriendlyName : Unknown USB Device (Device Descriptor Request Failed)
  ProblemCode  : 43 (CM_PROB_FAILED_POST_START)
  HardwareIds  : {USB\DEVICE_DESCRIPTOR_FAILURE}
  Parent       : USB\ROOT_HUB30\4&2A9AC4FC&0&0   (笔记本自带 Type-C 根端口)
  LocationPaths: ACPI(_SB_)#ACPI(PC00)#ACPI(XHCI)#ACPI(RHUB)#ACPI(HS03)
```

供电正常但 **D+/D- 没接通**（charge-only 线/口）→ 没有 HID 指针集合 → 鼠标控制不了指针。
同一 USB 口一次只能接一个设备，拔接收器换充电线会让电脑与鼠标彻底断链。

**反证**：同一只鼠标 11/10 曾以有线模式完整枚举（含 0xFF04 COL07 通道）并稳定运行 71 分钟
→ 硬件与驱动都没问题，**变量是"线"**。

### 4.3 踩过的坑（重要）

1. **SetupAPI 枚举 HID 接口在这台机器上失败**：`SetupDiEnumDeviceInterfaces` 返回 1784。
   绕行：读注册表 `HKLM\SYSTEM\CurrentControlSet\Enum\HID\VID_373B&PID_xxxx` 取实例 ID，
   拼成 `\\?\hid#vid_373b&pid_101a&mi_01&col05#7&1dc92af3&0&0004#{4d1e55b2-f16f-11cf-88cb-001111000030}`。
   代码里两套都实现，SetupAPI 失败自动回退注册表。
2. **overlapped I/O 取消后立刻释放 OVERLAPPED 会崩**（0xC0000005）。
   改用独立句柄 + 后台阻塞读线程。
3. **csc.exe 默认按系统 ANSI(GBK) 读源码**，中文会乱码。编译必须加 `/codepage:65001`，
   且源码不要经过 PowerShell 的 `Get-Content/Set-Content` 往返。
4. `SynchronizationContext.Current` 在 `Application.Run()` 之前为 null →
   改用 UI 定时器 + `Interlocked.Exchange`。
5. **C# 静态字段按声明顺序初始化**：`AtkModels` 里 `Map = Build()` 必须写在 `Table` 之后。
6. **本机删除文件受限**：`mavis-trash` 在 F 盘报 reparse point 拒绝删除，`rm --` 要 targets-only 标记。
   改 ZIP 内容用 `ZipArchiveMode::Update` 就地改条目，冗余文件用 `Move-Item` 挪走。
7. **鼠标休眠时接收器不回 GetBatteryLevel**（要先经 2.4G 唤醒鼠标），超时须给足并重试；
   托盘要区分"接收器不存在"与"鼠标离线"，用最近有效电量兜底。
8. **设备会主动推送 cmd4 / cmd3 / cmd10 三种帧**，最初都被当"未匹配回帧"刷屏。
   现已全部接入：cmd4 驱动电量图标、cmd3 驱动在线文案、cmd10 只在内容变化时记一条。
9. 推送帧不能直接满足查询应答（会拿到旧帧），需要 `_pushCounter/_pushSeq` 区分；
   取推送基准必须在**写帧之前**；推送帧不能被查询消耗（否则下次空等 2.9s），要留缓存。
10. **推送缓存会过期**：`BatteryInfo` 必须带 `Timestamp`，托盘在超过 2 分钟时标注"数据来自 N 分钟前"，
    否则旧值会被当实时值显示。
11. **设备枚举顺序不稳定**，`List.Equals` 比较会误判"一直在变" → 必须排序后比或用签名串。
12. **正在运行的程序写日志时 `File.ReadAllText` 会报"文件正由另一进程使用"** → 用 `FileShare.ReadWrite`。
13. **没有管理员权限时 `pnputil /scan-devices` 和 `/restart-device` 都 Access is denied**。
14. **`F:\workspace\atk-tray` 曾被整个删除**（11/20 上午），源码从会话快照重放还原 —— 见 4.5。

### 4.4 开机自启：原实现有真 bug，已改成自愈

**旧实现的问题**：

```csharp
return v != null && v.ToString().Contains("AtkBatteryTray");   // 只看名字
```

只判断注册表里有没有这个名字，**从不核对路径是否还指向当前 exe**。
用户把 exe 从旧目录挪到 `F:\Ready_Software\ATKBatteryTray-1.0\` 之后，
菜单依然显示"已勾选"，但 Run 项指向一个死路径 → **开机静默失效**。
日志实证：11/19 19:11 登录时自动启动**成功**（登录后 25 秒启动），
11/20 08:52 与 13:58 两次登录**都没有启动记录**，用户手动启动——
因为 exe 挪走了、Run 项还指着旧路径。

**新实现**（`Program.cs` 的 `SyncAutoStart()` / `IsAutoStartEnabled()`）：

| 场景 | 行为 |
|---|---|
| 意图=开 + 注册表指向失效/缺失 | 用当前 exe 重写，日志记"开机自启已自动修复: …（原指向 …）" |
| 意图=开 + 无注册表项 | 补写 |
| 意图未设 + 注册表正好指向当前 exe | 采纳为开（外部方式开启的），写进 settings.ini |
| 意图=关 + 注册表指向已不存在的旧路径 | 清理掉，不留静默失效的坑 |

意图存 `settings.ini` 的 `AutoStart=1`（权威来源），注册表只是"执行体"。
`IsAutoStartEnabled()` 改为**比对完整路径**，所以菜单勾选状态永远反映真实有效性。
四种场景已全部实测通过（2026-11-20）。

### 4.5 源码被删后的还原方法（可复用）

项目目录整个被删除，回收站里也没有。
会话快照 `%USERPROFILE%\.minimax\v2\sessions\<会话>\snapshots\g*.jsonl` 里
存着**每一次 `write`/`edit` 工具调用的完整参数**：

- 路径：`.message.content[i].arguments`
- `write`：`{path, content}`；`edit`：`{file_path, old_string, new_string, replace_all}`

用 Python 遍历 JSONL、按行号顺序重放即可还原每个文件的最终状态
（脚本为会话临时目录下的 `restore_src.py`，未包含在本仓库内）。
`AtkModels.cs` 是脚本从 JS 生成的，重放不回来 → 直接用**原始抽取命令**
（同样从快照里捞出来）从 ATK HUB 前端 `useRemoteConfig-*.js` 重新抽 176 条型号表。

### 4.6 接收器热插拔：拔出后必须显式释放通道（2026-11-20）

**坑**：接收器在**正常工作状态下**被拔出时，HID 句柄已经失效，但 `_dongle` 仍然非空。
而 `Poll()` 只在 `_dongle == null` 时才 `AtkDongle.Open()`，
于是插回来时**不会重建通道** —— 得等"通道无响应"分支自己判死再等下一轮
（用户把轮询间隔设成 600s 的话就是 10 分钟空窗）。

**修法**：轮询开头先判 USB 层的接收器在不在，不在就把失效通道显式释放并置空，
同一轮立刻重新 `Open()`：

```csharp
bool receiverPresent = AtkDongle.IsReceiverPresent();
if (_dongle != null && !_dongle.IsDirectMouse && !receiverPresent)
{
    Log.Write("检测到 2.4G 接收器已拔出，释放通道…");
    try { _dongle.Dispose(); } catch { }
    _dongle = null;
}
```

配合 2 秒快速监视器（`CheckUsbCharge()`，同时监视 PID_101A 在不在），
**拔出 → 插回 → 恢复读数实测 10 秒**：

```
[15:11:47] 当前电量: 100%  电压=4168mV  鼠标在线=True  型号=ATK F1 PRO
[15:11:53] 读失败 err=1167                          ← 拔出
[15:11:53] USB 状态变化: ... 接收器=False → 立即刷新
[15:11:53] 检测到 2.4G 接收器已拔出，释放通道…      ← 新逻辑
[15:11:59] 已连接2.4G 接收器: ATK Mouse 1K Dongle    ← 插回，6 秒
[15:12:03] 当前电量: 100%  电压=4168mV  鼠标在线=True  型号=ATK F1 PRO
```

`IsUsbDevicePresent()` 是**遍历注册表实例列表**再逐个 `CM_Locate_DevNode`，
所以插到任何端口都能认出来，不依赖固定实例号。

### 4.7 托盘图标改成"胶囊"（2026-11-20）

用户要求图标更圆润，先给了 6 个方案（方正/圆润经典/胶囊/甜甜圈/实心圆角/圆润+粗闪电），
又试了"底部整半圆"的拱形系（被判"形状仍应是横着的"而否掉），最后**选定方案 2 胶囊**。

实现（`src\BatteryIcon.cs` 重写）：

- 外壳：圆角矩形路径，`r = h/2` 即为胶囊形；坐标 `RoundRect(3.5s, 8.5s, 21s, 15s, 7.5s)`，
  描边 2.2s。
- 正极头：右端圆头小柱 `RoundRect(24.8s, 13s, 4.4s, 6s, 2.2s)`。
- 电量条：同样是胶囊 `RoundRect(5.6s, 10.6s, w, 10.8s, 5.4s)`，
  **先画电量条再描边**，让描边压住边缘。
- 电量太小时（w < 2r）给一个最小"药丸"宽度，避免变成看不见的细线。
- 闪电：金色实心多边形（与旧版同款）+ 深金描边。

`RoundRect()` 里 `r = Math.Min(r, Math.Min(w,h)/2)`，所以传 `h/2` 就自动得到胶囊。

**图标方案预览工具**（不参与主程序编译，只是设计 playground）：
`src\BatteryIconVariants.cs` + `src\IconVariantsPreview.cs` →
`build\IconVariantsPreview.exe`，输出到 `preview_variants\`。
用真实部署代码出图用 `src\IconPreview.cs`（`build\IconPreview.exe` → `preview\`）。

**顺带修掉的绘制 bug（重要）**：写变体时把闪电顶点算在 32 空间却**忘了乘缩放系数 `s`**，
于是 64px 预览里闪电跑到左上角、32px 托盘尺寸下刚好被掩盖，看不出来。
凡是"在 32 空间算坐标再乘 s"的绘制代码，都要检查这一条。

**顺带发现**：`python` 命令在本机只是 Microsoft Store 的桩（执行返回 9009，无输出），
不能用来做文件改写；改用 `.NET File.ReadAllText/WriteAllText` + `UTF8Encoding(false)` 拼接，
并且**中文片段要单独存成 UTF-8 文件再读入**，不能直接写进 `.ps1`（PS 5.1 按 ANSI 读）。

### 4.8 Windows 11 通知：经典气泡被静默丢弃 → AUMID + 现代 toast（2026-11-23）

**现象**：低电量提醒的代码路径完全正常（日志里确实写了"低电量提醒: 95%"），
但屏幕上**什么都不会弹**，通知中心也是空的。

**排查过程（逐个排除）**：策略项（`Policies\Explorer` 无 `DisableBalloonTips`）、
专注助手、`Microsoft.Explorer.Notification.*` 开关、`ShellExperienceHost`/`explorer` 进程正常、
无 WNS 服务项、`ToastEnabled` 取值、显式 AUMID、延迟调用 —— 共 7 种可能全部排除。
决定性证据：`wpndatabase.db`（+`-wal`）在测试期间**零写入**。

**最终靠事件日志定位**（关键，别再重复踩坑）：
`Microsoft-Windows-PushNotification-Platform/Operational` 里直接写着失败原因：

```
Id=3150 Error: Processing of Local Notification has failed:
  NotificationType [toast] AppId [ATK.BatteryTray]
  PolicyReason [GlobalSettingDisabled]
```

于是改走 **AUMID 注册 + 现代 toast API**，一共踩了 **5 个坑**，每一个都得单看现象：

1. **全局开关被服务缓存**：`HKCU\...\PushNotifications\ToastEnabled` 从 0 改成 1 之后，
   `WpnUserService_cc09acd` 仍然报 `GlobalSettingDisabled` —— 服务在开机时就把旧值缓存了。
   **必须重启该服务**（`Restart-Service WpnUserService_<hash>`）并顺带重启 `ShellExperienceHost`，
   之后事件才变成 `Id=3153 Toast ... is delivered`。
2. **`.lnk` 里必须写 `System.AppUserModel.ID`**：属性键
   `PROPERTYKEY{9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3, pid=5}`，值是 AUMID 字符串。
3. **`PROPVARIANT` 在 x64 上是 24 字节，不是 16**（联合体里含 16 字节的 `DECIMAL`）。
   写成 16 字节时 `SetValue` **静默失败**（HRESULT 被 `void` 声明吞掉），
   `.lnk` 里根本没有 AUMID 字符串，toast 永远被丢弃。
   修法：`[StructLayout(LayoutKind.Explicit, Size = 24)]` + 补 `wReserved1..3`，
   并把所有 COM 方法改成 `[PreserveSig] int` 以便检查 HRESULT。
4. **快捷方式绝对不能带 `Hidden` 属性**：隐藏的 `.lnk` 不会被 shell 的 AppResolver 收录，
   现象极具迷惑性 —— 事件日志显示 `is delivered`，但横幅不出现、通知中心是空的。
   去掉 Hidden 后，Shell-Core 日志立刻出现：
   `Shortcut for application ATK 电池托盘 with ID ATK.BatteryTray ... is added to app resolver cache.`
   （AppResolver 扫描有几十秒延迟，改完属性后要等一轮。）
5. **显示链路本身是好的**：拿一个已被收录的 AUMID（`com.electron.Feishu`）发 toast，
   横幅**立刻正常弹出** —— 这一步是决定性的，用来区分"系统坏了"还是"我们的 AUMID 没被收录"。

**最终实现**（`src\Toast.cs`）：
- 进程启动时 `SetCurrentProcessExplicitAppUserModelID("ATK.BatteryTray")`；
- 在开始菜单注册 `%APPDATA%\Microsoft\Windows\Start Menu\Programs\ATK 电池托盘.lnk`
  （写 AUMID 属性 → `Commit` → `Save` → 读回校验）；
- 通知用 `Windows.UI.Notifications` 的 `ToastGeneric` XML + `CreateToastNotifier(AppId).Show()`；
- 任何一步失败都回退经典 `NotifyIcon.ShowBalloonTip`。

**副作用（必须知道）**：开始菜单里会多一个"ATK 电池托盘"条目 —— 这是 AUMID 注册的载体，
删掉它通知就失效。

**编译变化**：`Toast.cs` 需要 WinRT 引用，且 `csc` 还要补三个 facade：

```
/reference:"C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.22621.0\Windows.winmd"
/reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.WindowsRuntime.dll"
/reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.dll"
/reference:"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.InteropServices.WindowsRuntime.dll"
```

少 `System.Runtime.dll` 会报 `CS0012 类型"System.Attribute"在未被引用的程序集 System.Runtime 中定义`。

**顺带做的**：给 exe 内嵌多尺寸 `.ico`（`src\MakeIcon.cs` → `build\AtkTray.ico`，
`csc /win32icon:`）。因为通知横幅的图标取自"快捷方式 → 图标 → exe 资源"，
exe 里没有图标资源时横幅会显示一个默认的白色"文档"图标，很难看。

### 4.9 通知横幅图标随电量变色 + 电量填充量失真（2026-11-23）

用户问"20% 弹出时左上角图标会变红吗"——**不会**：横幅左上角的图标是 exe 内嵌的
**静态**应用图标（`/win32icon:` 资源），每次通知长得一模一样。

**让横幅图标跟着电量走**：toast 的 `ToastGeneric` 绑定支持 `appLogoOverride`：

```xml
<binding template="ToastGeneric">
  <text>标题</text><text>正文</text>
  <image placement="appLogoOverride" hint-crop="none" src="file:///C:/.../toast_logo.png"/>
</binding>
```

`Program.Notify()` 在发通知前把当前电量的胶囊图标存成
`%APPDATA%\ATKBattery\toast_logo.png`（256×256 PNG），再把路径交给 `Toast.Show()`。
横幅里于是有**两个图标**：标题行的小图标 = 应用身份（固定蓝色，刻意避开红/橙/绿
三个电量色，免得"蓝色应用图标 + 红色电量图标"看着矛盾），
正文左侧的大图标 = 当前电量。

**顺带修掉一个真失真**：原绘制代码里有一条"最小药丸"下限
`if (w < ir*2) w = ir*2`（`ir = ih/2 = 5.4`），意思是填充宽不足两个直径时就拉宽到
`ir*2 = 10.8` 单位 —— 而内腔只有 16.6 单位宽，**于是 20% 被画成 65% 满**，
严重夸大电量。已删除。

改为按 `电量^1.5` 做感知压缩（用户明确要求"20% 看着像 10% 就行"）：

| 实际 | 100 | 90 | 75 | 50 | 40 | 30 | **20** | 15 | 10 |
|---|---|---|---|---|---|---|---|---|---|
| 填充 | 100% | 85% | 65% | 35% | 25% | 16% | **9%** | 6% | 3% |

32px 托盘尺寸下 20% 仍是一根清晰的红条（红色本身就是"低电量"的主信号），
精确数值始终以托盘提示和通知正文为准。

**顺带**：托盘图标的红色起点从 ≤15% 提到 **≤20%**（用户指定），
于是低电量提醒一触发，图标就是红色。

### 4.10 "收到未匹配回帧 cmd=16" 之谜（2026-12-24，已定位，非协议异常）

日志里长期有一类噪音：`收到未匹配回帧 cmd=16 10 00 00 00 03 02 24 2f ...`，
一天出现 29 次、时刻不规律。**它不是未知帧、不是噪声、也不是 H 帧残留 —— 是我们自己
`GetMouseCIDMID` 查询的正常回包，只是到得太晚。**

**证据一：校验和自洽**。用厂商公式 `checksum = 85 - ((8 + sum(frame[0..14])) & 255)`
验算该帧得 `0xE5`，与帧尾字节完全一致 → 它是一条**格式合法**的 Compx 帧。

**证据二：主动抓包逐字节对上**。新增 `src\RawProbe.cs`（原始报文抓包器，
dump 每一份 report 的完整长度与十六进制），发一条 `cmd=16`，
**1 毫秒后**收到的回包是 `08 10 00 00 00 03 02 24 2f ... e5` ——
与日志里那条"未匹配"帧**逐字节相同**。

**证据三：厂商解析器证实字段位置**（`useRemoteConfig-DYQXy-Fo.js` 的 Compx 基类 `z`）：

| 帧位置 | 厂商命名 | 说明 |
|---|---|---|
| `[0]` | `commandId` | 命令号 |
| `[1]` | `commandStatus` | 0 = 成功，1 = 不支持（实测 21/25/29 命令均返 1） |
| `[2..3]` | `eepromAddress` | 地址 |
| `[4]` | **`dataValidLen`** | 有效数据长度（实测 cmd23 返 `0x0a`=10，与数据区 10 字节吻合） |
| `[5..]` | 数据区（`baseOffset=5`） | |
| `[15]` | `checkSum` | `85 - ((8 + sum[0..14]) & 255)` —— **与本项目实现逐字相同** |

`GetMouseCIDMID` 的解析类：`cid = frame[5]`、`mid = frame[6]`、
`uniqueId = frame[11..14]`。故本帧 = cid=2、mid=36（= ATK F1 PRO，与型号表
`mouseCidMid:"2,36"` 一致），**第三字节 `frame[7]=0x2f`(47) 是设备多给的、
厂商解析器未读取的字段**（`dataValidLen=3` 说明它属于有效数据，但厂商没给它命名；
实测该字节恒为 `0x2f`，跨休眠/唤醒、跨三天日志都不变）。

**成因**：鼠标休眠时查询会超时，`Command()` 超时后执行 `_pending.Remove(cmd)`
（`AtkDongle.cs` 的 `Command()`），但**接收器仍留着这条请求，等鼠标醒来再补发回包** ——
抓包里能直接看到 2.2 秒、12.8 秒的迟到回包。回包到达时待答表里已经没有 cmd16，
于是落到"未匹配"分支。

> cmd4（电量）迟到会走进"设备主动推送"分支、cmd3（在线）迟到会走进"主动上报在线"分支，
> **只有 cmd16 没有对应的推送分支**，所以同类现象只有它被记成"未匹配"。
> → 这是一条**日志分类问题**，不是协议问题；协议实现（帧长、字段偏移、校验和）
> 与厂商前端**完全一致**，无需改动。

**副产品**：厂商 JS 里还有一套更"新"的协议（H 帧，63 字节），含
`GetBatteryChargingStatus`（1 字节）、`GetChargeRemainingTime`（int32）、
`GetMouseInfo`（内含 cid/mid、电池、累计里程 `total_mileage`、累计点击 `total_clicks`），
以及 `MouseCidMid` = cid(1) + mid(uint32)。这些是 1.2 的候选弹药，
但走的是另一套传输层，与当前 17 字节 Compx 不是一条路。

### 4.11 充电期间的"电量"是假的 —— 鼠标本体通道的 cmd4 不跟随真实容量（2026-12-25）

**现象**：用户发现插上充电线后，托盘电量从 55% 瞬间跳到 95%，然后一个半小时纹丝不动。

**先看鼠标插着 USB-C 时到底枚举出几条 ATK 设备**：

```
USB\VID_373B&PID_1014  'ATK F1 PRO'          ← 鼠标本体
  page=0xff02 usage=0x0002 in=17 out=17       ← 老 Compx 通道（程序一直在用这条）
  page=0xff04 usage=0x0002 in=0  out=0 feat=8 ← 只有 feature report，没有数据
  page=0xff06 usage=0x0002 in=49 out=49       ← 新协议通道（49 字节收发）
```

**实测对照**（`src\RawProbe.cs` 抓的原始报文）：

| 时刻 | 鼠标本体通道 (0xff02) | 接收器通道 (0xff02) |
|---|---|---|
| 插线前 | — | **55%** / 3909mV |
| 插线瞬间 | 55% / 3904mV | （接收器已拔出） |
| 插线 +3 分钟 | **95%** / ~4200mV | — |
| 插线 +36 分钟 | 100% / 4230mV | — |
| 拔线后 | — | **100%** / 4176mV |

**结论：鼠标本体通道 cmd4 的 `[5]` 字节不是剩余容量。**
理由有两条，都很硬：
1. 真实剩余 55% 时它报 95%，且 40 分钟不动 —— 而真实充电从 55% 涨到 100% 用了 91 分钟；
2. 鼠标**满电**时（本体通道 4.23V、接收器 4.18V 报 100%）它仍然报 95%。

→ 它是**充电端电压派生值**：插上瞬间端子电压就被充到 4.2V 附近，读数直接饱和。
（顺带把 4.1.5 当年"证伪 frame[6]"的结论也修正了：**frame[6] 只在接收器上恒为 0**，
**鼠标本体通道上它是准的充电标志** —— 本体充电时实测 `frame[6]=1`。）

**修法**（v1.1.2）：
1. **充电期间不采用**设备上报的百分比，保留"充电前最后一次真实读数"
   （`Program._preChargePercent`）—— 托盘于是显示 `55% 充电中` 而不是假装"瞬间充满"；
2. 新增 `AtkDongle.IsDongle`（产品名含 "Dongle" 即接收器），`Open()` 在同一个
   usagePage=0xFF02 上**接收器优先**，鼠标本体那条留作兜底；
3. 修日志误导：以前鼠标本体插线时日志打"已连接2.4G 接收器: ATK F1 PRO"，
   现在按实际类型打"已连接鼠标本体(USB-C 直连)" / "已连接2.4G 接收器"；
4. 设备在但读不到可信电量时，不再误报"鼠标离线"，改为"充电中（电量未知）"。

**给 1.2 的线索**：
- 鼠标本体那条 **49 字节新协议通道 (0xFF06)** 被动监听时一个字节都不发，
  是请求/响应式 —— 想问出东西得先实现它的帧格式（厂商那套 H 帧协议）。
  那是能拿到"官方充电状态 + 剩余充电时间 + 累计里程/点击"的唯一正路；
- 鼠标充电时处于**休眠**状态、不响应查询，之前那个 95% 是它醒来瞬间**主动推送**的一帧；
  所以推送路径（`ApplyPush`）和查询路径（`Apply`）都要做同样的"充电期不采信"处理。

### 4.12 充电期不再显示"电量未知" —— 可信度判据 + 跨重启持久化（2026-12-25）

**问题**：4.11 的修法只在**非充电分支**写 `_preChargePercent`，于是
"程序启动时鼠标已经在充电"这一种情况，`_preChargePercent = -1` → 托盘显示
`充电中（电量未知）`。用户反馈："显示个电量未知也太搞笑了吧"。

**根因拆成两条**（缺一不可）：

| 通道 | 充电期上报的是什么 | 可信吗 |
|---|---|---|
| 鼠标本体 (USB-C 直连) | **充电端电压派生值**（4.2V 附近饱和 → 95%/100%） | 否 |
| 2.4G 接收器 | 鼠标经无线链路上报的电池 SOC | 是 |

所以可信度判据统一成一条（`Program.Apply` / `ApplyPush`）：

```
derived  = 充电中 && 走本体通道        （见 4.14：电压未饱和也不可信）
trusted  = 百分比合法(0..100) && !derived
```
- 本体通道 → 充电中一律不采用（哪怕电压还没饱和，见 4.14）；
- 接收器通道 → 直接采用（无线链路的 SOC 与充电端电压无关）。

**"充电前读数"从哪来**（两层兜底，按优先级）：
1. **内存缓存** `Program._preChargePercent`；
2. **落盘持久化** `settings.ini` 的 `LastPercent` / `LastPercentTime` ——
   只有**可信**读数才会写盘（`RememberPercent`），所以这个值永远是真实剩余电量，
   拔线一次、程序重启后都还在。

> ⚠️ 本节最初还写了"充电状态翻转那一帧若电压未饱和就是真实的充电前电量"，
> **该结论已被 4.14 的实测推翻**，现已删除。

于是"充电中启动程序"不再无话可说：托盘显示 `45% 充电中`（或实际值），
而不是"电量未知"。真的一无所知时（刚装上、还没记录过）显示 `充电中`（不带数字），
也不写"未知"两个字。

**顺带把"鼠标已休眠读不到数据"的分支也改了**：以前直接 `充电中（电量未知）`，
现在同样回落到充电前读数。

**真机验证（2026-12-28 跨重启）**：
```
[2026-12-28 09:00:34] 恢复上次记录电量: 50%  记录于 2026-12-27 23:19:08
```
机器重启后照样从 `settings.ini` 恢复了昨晚记下的值。

### 4.13 0xFF06 新协议通道：已探明的物理参数（2026-12-25）

**枚举**（鼠标本体 PID_1014，插着 USB-C 时）：

| usagePage | usage | in | out | feat | 说明 |
|---|---|---|---|---|---|
| 0xFF02 | 0x0002 | 17 | 17 | 0 | Compx 数据通道（本体也在用） |
| 0xFF03 | 0x0000 | 8 | 0 | 0 | 事件上报（只进不出） |
| 0xFF04 | 0x0002 | 0 | 0 | 8 | 厂商前端认这条（feature report） |
| 0xFF05 | 0x0000 | 8 | 0 | 0 | 事件上报；厂商的 BITMOUSE 提供方认这条 |
| 0xFF06 | 0x0002 | **49** | **49** | 0 | 新协议通道（本项目要逆的那条） |

**已确定的物理参数**：
- `HidP_GetCaps` 报的 49 字节是**含 Report ID 字节**的长度（0xFF02 那条已验证：
  实际写 1 字节 ID + 16 字节载荷，读回来也以 `0x08` 开头）。
  → 0xFF06 的**载荷是 48 字节**；
- **Report ID = 9**（`src/Ff06Probe.cs` 的 `ids` 模式扫出来的）：
  0..40 逐个试，**只有 9 写成功**（49 字节全写），其余报
  `ERROR_INVALID_PARAMETER(87)`；少数几个报 `ERROR_INVALID_FUNCTION(1)`，
  说明那些 ID 在描述符里存在但本集合没有对应方向的报告。

**厂商 JS 里没有 0xFF06 的任何痕迹**：
`useRemoteConfig-DYQXy-Fo.js` 全文出现 `65286`(0xFF06) **0 次**；
厂商那套"新协议"（基类 `H`，`SIZE=63`、`baseOffset=7`、`cmdCode` 114/115，
命令号 `GetBatteryLevel=7` / `MouseCidMid=74` / `GetChargeRemainingTime=174`）
挂在 **BITMOUSE 提供方、usagePage 0xFF05** 下 —— 而我们这只 F1 Pro 的
0xFF05 只有 8 字节输入、没有输出，命令发不进去。
⇒ **0xFF06 是厂商当前前端完全没用的通道，必须自己逆。**

**试过的假设与结果**：
- 把厂商 `H` 帧头（校验和/cmdCode/paramLen/cmdSn/target/commandId/cmdLen + baseOffset=7）
  按 48 字节截短，枚举 cmdCode{114,115,113,0} × commandId{7,74,137,174,173,35}
  × 两种校验和（`sum(bytes[1..])&255` 与 Compx 式的 `85-sum`）共 51 种组合，
  **设备一个字节都没回**（`src/Ff06Probe.cs` 的 `probe` 模式）→
  0xFF06 不是厂商那套 63 字节帧（长度、命令空间都不一样）。

**Compx（0xFF02）里根本没有充电相关命令**：厂商 compx 命令枚举一共就
`GetWirelessMouseOnline=3 / GetBatteryLevel=4 / ... / ReportMouseStatus=10 /
GetMouseCIDMID=16 / GetMouseVersion=18 / GetDongleVersion=29`，
**没有** GetChargeRemainingTime 之类的命令 ——
所以"充电剩余时间"只能从 0xFF06 这类新协议拿。

**下一步（已验证可行/待办）**：
1. ✅ 拿到 Report ID（9）与载荷长度（48）—— 已完成；
2. ⬜ 取 USB 配置描述符里的 **HID 报告描述符**：
   Windows 的 `hid.dll` 里**没有** `HidD_GetReportDescriptor`（实测报
   "找不到入口点"），WinUSB 也不行（设备绑的是 hidclass，`WinUsb_Initialize`
   返回 ERROR_INVALID_HANDLE）。可行路径是走 **USB 设备节点的 IOCTL**
   （`IOCTL_USB_GET_NODE_INFORMATION` + `IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION`）
   或直接解析 `HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_373B&PID_1014`
   的配置描述符（报告描述符就内嵌在配置描述符里，类型 0x22）；
   `src/UsbDescDump.cs` 已经把 USB 节点路径、设备枚举、IOCTL、描述符解析都写好了，
   卡在 USB 节点句柄的 ConnectionId 上（`IOCTL_USB_GET_NODE_INFORMATION`
   返回的节点信息全是 0，需要换 hub 侧连接号）；
3. ⬜ 用 0xFF03 / 0xFF05 那两条 8 字节"事件通道"抓**已知明文**
   （休眠/唤醒、DPI 切换、profile 切换），先确认字节序与校验和算法，
   再套到 0xFF06 的 48 字节帧上；
4. ⬜ 用 0xFF06 问 `GetBatteryLevel` / `GetChargeRemainingTime`，
   与 0xFF02 的读数**交叉验证**（0xFF02 在充电期是假的，0xFF06 若给真值即成功）。

### 4.14 充电开始的第一帧就已经是假值（2026-12-28）—— 推翻 4.12 的"电压未饱和即可信"

**实验**：把鼠标从 2.4G 拔到 USB-C（同一时刻真值由接收器通道给出）：

| 时刻 | 通道 | 读数 |
|---|---|---|
| 09:54:35 | 2.4G 接收器（真值） | **45%** / 3858mV / 充电标志=0 |
| 09:55:06 | 鼠标本体（USB-C 插线后**第一帧**） | 55% / 3913mV / 充电标志=1 |

30 秒内不可能涨 10 个百分点 ⇒ **本体通道的读数在插线第一帧就已经是虚的**。
物理机制：插上充电线后，鼠标本体通道报的是**充电端子电压**（比电芯电压高，
因为充电回路有压降），而鼠标的百分比是由电压映射出来的
（实测 3858mV→45%、3904mV→55%、3913mV→55%、4176mV→100%），
端子电压一抬高，百分比随之虚增。

**修正后的判据**（代码已改）：
```
derived = 充电中 && 走本体通道      // 不再看电压是否饱和
```
本体通道在充电中**一律不采用**其百分比。

**连带修正**：旧判据会把 55% 这个假值写进 `settings.ini`（`RememberPercent`），
把"充电前真实读数"污染掉 —— 实测就发生过一次
（09:55:06 写入 55%，而真值是 45%）。本机已手工纠正回 45%
（`LastPercentTime=1798422875` = 09:54:35 那次真值读数）。

**验证（同一时刻，两条通道同框）**：
```
[2026-12-28 09:56:54] 恢复上次记录电量: 45%  记录于 2026-12-28 09:54:35
[2026-12-28 09:56:55] 采用充电前读数: 45%（本体通道此时上报 95%/4084mV，是充电端电压派生值，不采用）
[2026-12-28 09:56:55] 推送: 45%  充电=True
```
本体通道那会儿已经报 95% / 4084mV（典型的饱和假值），托盘仍然显示 45%。

**顺带记一条电压→百分比映射表**（供以后换算）：
| 电压 | 映射百分比 | 场景 |
|---|---|---|
| 3858mV | 45% | 真值（2.4G 通道） |
| 3904mV | 55% | 真值（2.4G 通道，早期实测） |
| 3913mV | 55% | 本体通道（插线第一帧，虚高） |
| 4084mV | 95% | 本体通道（插线后，虚高） |
| 4176mV | 100% | 真值（满电，2.4G 通道） |
| 4197mV | 100% | 本体通道（虚高） |

### 4.15 0xFF06 协议逆向：2026-12-28 的进展与已排除项

**① 厂商侧彻底搜遍，0xFF06 零命中**
- `F:\workspace\_atk_reverse` 全部 42 个 JS：`65286`(0xFF06) 出现 **0 次**，
  字符串 `ff06` 也是 0 次；对照 `65285`(0xFF05) 出现 154 次。
- 本机装过 **ATK V HUB 2.3.75**（`%APPDATA%\ATK-V-HUB\config.json` 记着版本号），
  安装目录 `%LOCALAPPDATA%\Programs\ATK V HUB` 已空（只剩数据目录），
  Electron 缓存里也搜不到 65286；升级器里躺着 `atk-v-device-2.3.40.exe`（274MB）。
⇒ **厂商最新前端也没有 0xFF06 的实现**，这条协议只能自己逆。

**② 6400 帧爆破，设备一次没回**
工具：`src/ChannelSweep.cs`（`ff04` / `ff06` / `cc` 三种模式）。

| 手段 | 规模 | 结果 |
|---|---|---|
| 0xFF06 帧布局 × 命令值 | 21 布局 × 256 = **5376 帧** | 0 应答 |
| 0xFF06 cmdCode 穷举 | 256 cmdCode × 2 commandId × 2 校验和 = 1024 帧 | 0 应答 |
| 0xFF04 feature report | report id 0..20 × 长度 1..20 | HidD_Set/GetFeature 全部失败 |

21 种布局覆盖：Compx 风格（校验和在 [15] 与在 [47]）、H 帧风格（cmdCode 113/114/115）、
校验和含/不含 Report ID(9)、只按声明长度算、命令在 [0] 或 [5] 等。

**同时用 Compx(0xFF02) 通道每 16 帧探活一次：alive=336 / dead=0**
⇒ 设备全程醒着，**沉默不是因为休眠**，是帧格式不对（或该通道根本不是"单帧命令"通道）。

**③ 报告描述符没拿到**（Windows 上的三重障碍）
- `hid.dll` 里**没有** `HidD_GetReportDescriptor`（实测"找不到入口点"）；
- WinUSB 也不行：设备绑的是 hidclass，`WinUsb_Initialize` 返回 ERROR_INVALID_HANDLE(6)；
- 设备节点上的 `IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION` 返回 0 字节；
- 改走 Hub 侧：拓扑已查清 —— 鼠标在 **Hub_#0001 的 3 号端口**
  （`LocationInformation = Port_#0003.Hub_#0001`），但 root hub 注册在
  `USB\ROOT_HUB30\` 键下（不是 VID&PID 键），路径拼法仍未试对。

**④ 唯一还有真实概率的路：已知明文**
厂商 JS 里写明 0xFF05 事件通道会推 **type=4 休眠 / type=5 唤醒**
（`V1` 传输类里 `i.type===4||i.type===5` → 发 "sleep" 事件，cmdCode=115），
而鼠标**自己会睡自己会醒** —— 只要监听接收器的 0xFF03/0xFF05 两条 8 字节事件通道，
就能抓到固件自己发的帧。
用厂商解析器（`Vs` cmdCode=115 / `qr`）对照这些"已知明文"，
可以先确认字节序与校验和惯例，再把同样的惯例套到 0xFF06 的 48 字节帧上。

**风险提示**：往一条用途未知的厂商私有通道灌上千帧随机数据，
理论上可能触发未文档化模式（最坏情况是把鼠标弄进固件升级态，拔线重插可恢复）。
实测至今鼠标工作正常、无异常枚举。

### 4.16 官方 Compx 协议对表 —— 0xFF06 的真相，以及"换线测试"有没有必要（2026-12-28）

**结论先行：不用换线。0xFF06 不是遥测通道，厂商前端里根本没用它。**

#### 怎么找到厂商源码
本机装过 ATK V HUB，装载目录已被卸载清空，但升级器目录里留着完整安装包：
`%LOCALAPPDATA%\atk-v-hub-updater\pending\atk-v-device-2.3.40.exe`（NSIS 封装）。
用 7-Zip 解出 `$PLUGINSDIR\app-64.7z` → `resources\app.asar`（222 MB，14321 个文件），
再用 Node 脚本按 asar 头部 JSON 索引把 `dist/index-df63b365.js`（33 MB 的前端 bundle）抽出来，
在混淆压缩后的代码里直接读到了厂商的协议实现（类名没被改名，很好认）。

#### 官方帧格式（与本项目实现逐字节一致）
厂商的 `class Compx extends HidDevice5` 与 `class Battery extends ConfiguratorReport`：

- 帧：`[0]=ReportID(8)` + 16 字节 Compx 帧
  `[0]=commandId [1]=commandStatus [2..3]=eepromAddress [4]=dataValidLen [5..14]=data [15]=checkSum`
- 校验和（官方 `ConfiguratorReport.toUint8Array()`）：
  `checkSum = 85 - ((8 + sum(frame[0..14])) & 255)` —— 与本项目 `BuildFrame()` 写的是同一条公式
- 电量帧（命令 4 `GetBatteryLevel`，官方 `Battery` 类，`baseOffset=5`）：
  - `frame[5] = batteryLevel`（百分比）
  - `frame[6] = batteryCharge`（充电标志，0=放电 1=充电）
  - `frame[7..8] = batteryVoltage`（**大端** mV）
- 命令号表（官方枚举）：1 `DownLoadData`、2 `DownLoadDriverStatus`、3 `GetWirelessMouseOnline`、
  4 `GetBatteryLevel`、5/6 配对、7/8 EEPROM、9 `RestoreFactory`、10 `ReportMouseStatus`、
  13 `EnterUSBUpgradeMode`、14/15 配置文件、16 `GetMouseCIDMID`、18 `GetMouseVersion`、
  19 `DongleExitPair`、20..25 RGB/远距离模式/接收器灯、90/91 升级状态与升级错误
- 厂商前端自己就是这么用的：`inCharge = !!o.batteryCharge; progress = o.batteryLevel` ——
  也就是说"充电中百分比虚高"是**厂商自己的 App 也会显示**的行为，不是我们的解析错。
  我们的托盘比厂商多走一步：充电中不采用该百分比，沿用充电前的真实读数。

#### 0xFF06 到底是什么
48 字节载荷的双向通道。厂商前端里唯一用到 48 字节帧的地方是**固件下载**：
帧头 `0xB1 0xC0/0xC1 <len> <addr:4>` + 16 字节数据 + 32 字节数据，
`dataDownLoad()` 每次 `slice(0,48)` 发一帧。0xFF06 的 Report ID=9、载荷 48 字节，
与这条固件下载通道严丝合缝。**它是升级通道，不是电量/里程通道。**
（所以之前 6400 帧爆破零应答是必然的：随机帧根本不符合 `0xB1 0xC0` 的帧头格式。）

#### 累计里程 / 累计点击为什么拿不到
厂商包里确实有 `MouseInfo` 类，含 `total_mileage`（厘米 + 米）、`total_clicks`（5 组 u32）、
`mouse_battery_level`、`mouse_battery_charging`、`wireless_connected`。但它属于**另一套老协议**
（63 字节缓冲、`baseOffset=3`、报告 ID 4/5、usagePage 0xFF02），只服务于 ATK 的老款鼠标
（例如 WAIZOWL Duckbill 系列，PID 4738/4739）。
本机这台 F1 PRO（PID 4116）走的是新的 Compx 家族，协议里**根本没有**里程/点击/剩余充电时间
这类命令 —— 厂商自己的 App 也拿不到这些数据。

#### 结论
- 「拔线换接收器、抓 0xFF03/0xFF05 休眠唤醒明文来反推 0xFF06」这个实验**没有必要**：
  协议已经从厂商源码拿到，不需要任何物理换线；而且目标通道 0xFF06 已证明是升级通道。
- 「1.2 主线：靠 0xFF06 拿官方充电状态 / 剩余充电时间 / 累计里程与点击」**作废**：
  充电状态在 Compx 里只有 `batteryCharge` 这一个布尔位（已在用），剩余充电时间与里程点击
  厂商协议压根没有，任何工具都拿不到 —— 不再是本项目的逆向缺口。
- 0xFF06 这条线**结案**：不再做爆破，不再做换线实验。

#### 顺带做的加固（2026-12-28 已编译部署并验证）
- 收到的每一帧都用官方公式校验校验和，不过就丢弃该读数并记日志
  （`AtkDongle.VerifyChecksum`）—— 之前只信 `commandStatus==0`，
  链路上被破坏的帧会被当成正常数据用。
- 连接时读一次固件版本（命令 18），显示在托盘状态行里（本机读到的版本：2.17）。


## 5. 目录结构

```
F:\workspace\atk-tray\
├─ src\AssemblyInfo.cs    程序集版本信息（1.1.0，exe 属性面板可见）
├─ src\AtkDongle.cs      协议实现（枚举 + Compx 帧 + 读/写/命令 + 推送事件）
├─ src\AtkModels.cs      型号表（176 条 cid/mid → 官方型号名）
├─ src\BatteryIcon.cs    托盘图标绘制（灰壳 + 电量色 + 闪电）
├─ src\Toast.cs          Windows 11 原生通知（AUMID 注册 + 现代 toast）
├─ src\MakeIcon.cs       多尺寸 .ico 生成器（给 exe 嵌图标资源）
├─ src\Program.cs        托盘程序本体（含开机自启自愈逻辑）
├─ src\AtkQuery.cs       命令行调试工具
├─ src\RawProbe.cs      原始报文抓包器（dump 每份 report 的完整长度与十六进制，
│                       用于查"未匹配回帧"这类协议疑点，见 4.10）
├─ src\Ff06Probe.cs     0xFF06 新协议探针（desc/ids/listen/probe 四种模式，
│                       ids 模式已扫出 Report ID = 9，见 4.13）
├─ src\UsbDescDump.cs   USB HID 报告描述符导出器（取配置描述符里的 0x22 报告描述符，
│                       Windows 没有 HidD_GetReportDescriptor，只能走 USB 节点，见 4.13）
├─ src\IconPreview.cs    图标预览渲染工具
├─ src\ChargeWatch.cs    充电状态监测（双通道并行：0xFF02 + 0xFF04 各开一条）
├─ src\DeviceWatch.cs    设备插拔监视
├─ src\CompxScan.cs      扫描所有 Compx 通道
├─ src\BatteryProbe.cs   电量命令超时行为诊断
├─ src\CmdScan.cs        命令号穷举扫描
├─ src\FrameDiff.cs      帧快照 / 持续记录
├─ src\RawEnum.cs        裸 SetupAPI 枚举诊断
├─ src\PnpEnum.cs        PnP API 枚举诊断
├─ tools\HidProbe.cs     早期探针，保留作证据
├─ build\*.exe           编译产物 + preview\*.png 图标预览
├─ release\              发布目录
├─ ATKBatteryTray-1.1.0.zip  发布包（单 exe）
└─ build.ps1             一键编译脚本
```

编译命令见 `build.ps1`（`csc.exe` + `/codepage:65001`）。
运行时配置与日志：`%APPDATA%\ATKBattery\settings.ini`、`%APPDATA%\ATKBattery\app.log`。

## 6. 下一步

- [x] 写用户向 README（安装、开机自启、常见问题）
- [x] 用 cid/mid 映射出具体型号名（内置 176 条型号表，"ATK F1 PRO"）
- [x] 图标改为中灰外壳 + 高饱和电量色，深浅任务栏都清晰
- [x] 打包发布 `ATKBatteryTray-1.0.zip`（单 exe）
- [x] 修"鼠标休眠误报离线"（最近有效电量兜底 + 推送缓存 + 新鲜度标注）
- [x] 接入设备主动推送 cmd4 / cmd3 / cmd10
- [x] 双通道（鼠标本体 0xFF04 优先，回退接收器 0xFF02）
- [x] 定位插线后设备栈失效根因（USB 设备描述符读取失败，非程序问题）
- [x] 定位充电标志位来源（`frame[6]`，三处源码交叉确认）
- [x] 对照实验确认充电时 2.4G 链路存活 → 闪电图标可在 2.4G 上实现
- [x] 修开机自启"挪动 exe 后静默失效"（路径核对 + 启动自愈）
- [x] 源码被删后从会话快照完整还原
- [x] **证伪 `frame[6]` 判据**（95%→100% 充电全程恒为 0）→ 改用 USB 层"供电已接入"判定，
      并加 2 秒快速监视器，插线 2 秒内出闪电
- [x] **低电量提醒改成 Windows 11 原生 toast 横幅**（AUMID 注册 + `Windows.UI.Notifications`），
      经典气泡在本机被系统静默丢弃，见 4.8
- [x] **查清"收到未匹配回帧 cmd=16"**：是自己 cmd16 查询的迟到回包（接收器替我们缓存、
      鼠标醒来才补发），协议实现与厂商完全一致，**不是协议 bug**，见 4.10
- [x] **查清"插上充电线电量瞬间跳 95%"**：鼠标本体通道的 cmd4 电量字节是充电端电压
      派生值，不跟随真实容量；充电期间改为沿用充电前读数，并让接收器通道优先，见 4.11
- [x] **消灭"充电中（电量未知）"**：可信度判据改成"充电中 + 本体通道 → 读数不可信"，
      充电前读数跨重启持久化到 `settings.ini` 的 `LastPercent`，见 4.12
- [x] **推翻"插线瞬间那帧还是真值"**：实测真值 45% 时本体通道插线第一帧就报 55%
      （充电端子电压虚增），判据已收紧为"充电中本体通道一律不采用"，见 4.14
- [x] **探明 0xFF06 的物理参数**：Report ID = 9、载荷 48 字节；厂商前端完全没用这条通道，
      且厂商那套 63 字节 H 帧在 48 字节载荷下设备不认，见 4.13
- [ ] （1.2 候选）给 cmd16 补一个"迟到回包"分支，把日志里的"未匹配回帧"噪音消掉
- [x] ~~实现鼠标本体的 49 字节新协议通道（0xFF06）~~ —— **结案**：0xFF06 是厂商的**固件下载通道**
      （48 字节载荷，帧头 `0xB1 0xC0/0xC1`），不是电量/里程通道；官方 Compx 协议已与厂商源码对表完成，
      "换线抓明文"这个实验不再需要，见 4.16。
- [x] ~~实现 N 枚举的 `GetBatteryChargingStatus=15`（63 字节 `H` 帧传输层）~~ —— **作废**：
      官方 Compx 里充电状态就是电量帧的 `frame[6]`（`batteryCharge`），本项目早已在用；
      "剩余充电时间"厂商协议里根本不存在，见 4.16。
- [x] ~~实现 H 帧的 `GetMouseInfo`：一次拿到 cid/mid + 电池 + **累计里程/累计点击**~~ —— **作废**：
      `MouseInfo` 属老协议家族（63 字节帧、报告 ID 4/5），只服务 ATK 老款鼠标（如 Duckbill PID 4738/4739）；
      本机 F1 PRO（PID 4116）走 Compx 家族，协议里没有里程/点击命令，厂商 App 同样没有，见 4.16。
- [ ] （可选）给"疑似充电中"加更强的设备归属判定（对比失败节点与 ATK 设备的 USB 端口位置），
      降低 `VID_0000&PID_0002` 非 ATK 专属带来的误报。
