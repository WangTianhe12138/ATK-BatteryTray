v1.1.0

Windows 系统托盘显示 **ATK / VXE 2.4G 接收器**所连鼠标的电量。
免安装、无需管理员权限，只依赖系统自带的 .NET Framework 4.x。

**下载**：`ATKBatteryTray-1.1.0.zip` —— 解压后直接运行 `AtkBatteryTray.exe` 即可。

### 功能

- 托盘胶囊图标：按电量变绿 / 橙 / 红，充电时叠加金色闪电
- 型号自动识别：`cid/mid` → 内置 176 条 ATK / VXE 型号表
- 设备主动推送（cmd4 电量 / cmd3 在线 / cmd10 状态）即时刷新
- 接收器热插拔自动检测：拔出即释放失效 HID 通道，插回约 10 秒恢复读数
- USB 层充电判据（有线枚举 / 描述符读取失败节点）+ 2 秒快速监视器
- Windows 11 原生通知横幅：AppUserModelID 注册 + `Windows.UI.Notifications`
- 开机自启，exe 被挪动后自动修复注册表指向

### 环境要求

- Windows 10 / 11（系统自带 .NET Framework 4.x，**无需另装运行库**）
- ATK / VXE 2.4G 接收器（VID_373B）；蓝牙模式不适用

### 使用提示

- 托盘图标可能被折叠进系统托盘的 `^` 溢出区，点开即可看到
- 首次运行会在开始菜单注册一个「ATK 电池托盘」快捷方式 —— 这是 Windows 通知
  所必需的 AppUserModelID 载体，**请勿删除，也不要给它加"隐藏"属性**，
  否则通知会被系统静默丢弃

完整的协议逆向笔记、实测数据与踩坑记录见仓库里的 `NOTES.md`。
