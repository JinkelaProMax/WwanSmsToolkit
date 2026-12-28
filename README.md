# WWAN SMS Toolkit `v1.0.3`

<p align="center">
  <b>Native ARM64 &amp; x64 Windows 11 WWAN SMS Manager &amp; Qualcomm 5G CPE Console</b><br/>
  <b>原生 ARM64 / x64 Windows 11 移动宽带短信与高通 5G CPE 高级管理工具</b>
</p>

<p align="center">
  <a href="#中文介绍">中文介绍</a> •
  <a href="#界面预览--screenshots">界面预览 / Screenshots</a> •
  <a href="#english-introduction">English</a> •
  <a href="https://github.com/JinkelaProMax/WwanSmsToolkit/releases">Releases / 下载</a>
</p>

---

<a id="中文介绍"></a>
## 中文介绍

**WWAN SMS Toolkit** 是一款基于 **.NET 10 + WPF (Windows 11 Fluent Design)** 打造的轻量级移动宽带（WWAN）桌面管理工具，原生编译支持 **Windows on ARM (ARM64)**（如高通骁龙 8 Elite / X Elite 笔记本）与 **x64** 平台，彻底告别旧版 x86 模拟器的性能与续航损耗。

> 已在 **Qualcomm Snapdragon 8 Elite + Dell DW5932e-eSIM (Snapdragon X62 5G)** 实机验证通过。

### 核心特性

* **100% 原生 ARM64 / x64 + Win11 现代化外观 & 双语界面**
  * 零模拟损耗、约 2.3 MB 极简绿色单文件，全新 **Liquid Glass 液态玻璃图标**，自带 `.NET 10 Desktop Runtime` 缺失检测与微软官网下载引导。
  * 原生 Windows 11 **Mica 云母 / Mica Alt / Acrylic 亚克力**毛玻璃背景、圆角窗口、自动跟随系统深浅色模式，支持**自定义程序图标**、**自定义软件背景图（实时不透明度/高斯模糊预览）**及**简体中文 / English 实时切换**。
* **完整 WWAN 短信与通讯录管理**
  * 直接对接 Windows 原生 `wwanapi.dll` (MBN COM API)，内置完整 **3GPP TS 23.040 PDU 编解码器**，支持 GSM-7 / UCS-2 中文短信及长短信自动拆分重组。
  * **验证码自动识别一键复制**、系统托盘常驻、新短信实时通知、开机默认自启设定。
  * **绿色便携存储与原版数据库兼容**：所有数据保存在软件根目录 `DB\` 文件夹下；支持一键备份至 `backups\`，并**无缝兼容导入原版 `MbnSms_zhcn.db`** 数据库。
* **可扩展模块架构 + 内置「5G CPE 高级控制台」（高通 QMI-over-MBIM）**
  * 通过双探针安全校验后解锁，支持在「设置 → 扩展模块」随时开关加载。
  * **5G / 4G 实时射频与波形图**：Cellular-Z 风格布局，实时监控 5G SA/NSA 与 LTE 频段 (Band)、ARFCN/频率、RSRP、RSRQ、SINR、PCI/TAC/NCI、APN、IP/MTU、协商速率与 **QCI / 5QI**；附带双纵轴交互式实时波形图（鼠标悬停吸附精确数值）与基站切换日志。
  * **制式与频段锁定**：支持切换自动 (5G+4G) / 仅 5G / 仅 4G、锁定常用 NR / LTE 频段（支持 `TLV 0x2F`/`0x30`），并提供基于硬件频段能力的一键恢复全频段默认。
  * **硬件级 GPS / 北斗卫星定位 (`QMI LOC`)**：独立调用基带 GNSS 接收器，支持**实时极坐标卫星天空图（高清矢量国旗标注 GPS/北斗/Galileo/GLONASS/QZSS）**、8 列卫星明细表、经纬度、海拔、速度、精度与地图直达。
  * **SIM / eSIM 与硬件监控 (`QMI UIM / SAR / TS / DMS / VOICE`)**：多卡槽状态与切换、芯片温度与 SAR 发射功率监控、FCC 锁与硬件特征检测、SIM 运营商网络锁检测，以及 QMI VOICE 拨号/接听/挂断测试。
  * **短信自动转发**：支持通过 Webhook（企业微信 / 钉钉 / 飞书 / Bark / 自定义 JSON POST）自动转发新短信，支持关键词过滤。

### 下载与使用

前往 [Releases 页面](https://github.com/JinkelaProMax/WwanSmsToolkit/releases) 下载对应架构的单文件绿色版：
* **骁龙 ARM64 笔记本**：`WwanSmsToolkit-v1.0.3-win-arm64.exe`
* **Intel / AMD 64 位电脑**：`WwanSmsToolkit-v1.0.3-win-x64.exe`

> 运行需要 [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)（未安装时双击程序会自动弹窗引导下载对应架构版本）。

### 从源码编译

```powershell
# 编译原生 ARM64
dotnet publish src\WwanSmsToolkit\WwanSmsToolkit.csproj -c Release -r win-arm64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish\win-arm64

# 编译原生 x64
dotnet publish src\WwanSmsToolkit\WwanSmsToolkit.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish\win-x64
```

---

<a id="界面预览--screenshots"></a>
## 界面预览 / Screenshots

| 短信收件箱 (SMS Inbox) | WWAN 设备与网络状态 (Device & Network Status) |
| :---: | :---: |
| ![SMS Inbox](docs/screenshots/01_inbox.png) | ![Device Status](docs/screenshots/02_status.png) |

| 设备详细信息 (Device Diagnostics) | 程序运行日志 (Application Log) |
| :---: | :---: |
| ![Device Diagnostics](docs/screenshots/03_device.jpg) | ![Application Log](docs/screenshots/04_log.png) |

| 5G / 4G 实时射频与波形图 (Live RF & Waveform) | 制式与频段锁定 (RAT & Band Lock) |
| :---: | :---: |
| ![5G Live RF](docs/screenshots/05_cpe_rf.png) | ![RAT & Band Lock](docs/screenshots/06_cpe_bandlock.png) |

<p align="center">
  <b>GPS / 北斗卫星天空图与明细表 (GNSS Skyplot & Satellite Table)</b><br/>
  <img src="docs/screenshots/07_cpe_gnss.jpg" alt="GNSS Skyplot" width="760"/>
</p>

---

<a id="english-introduction"></a>
## English Introduction

**WWAN SMS Toolkit** is a lightweight, modern Windows 11 desktop utility for Mobile Broadband (WWAN) SMS management and Qualcomm 5G CPE diagnostics, built with **.NET 10 + WPF (Fluent Design)**. Compiled natively for both **Windows on ARM (ARM64)** (e.g., Snapdragon 8 Elite / X Elite laptops) and **x64**, eliminating x86 emulation overhead and battery drain.

> Verified on **Qualcomm Snapdragon 8 Elite + Dell DW5932e-eSIM (Snapdragon X62 5G)**.

### Key Features

* **Native ARM64 & x64 + Modern Windows 11 UI & Bilingual Support**
  * Zero emulation overhead in a ~2.3 MB portable single-file executable with a new **Liquid Glass icon**, built-in `.NET 10 Desktop Runtime` prompt, and official download redirect.
  * Native Windows 11 **Mica / Mica Alt / Acrylic** backdrop materials, rounded corners, Light/Dark system theme sync, **custom app icon**, **custom background image (live opacity & blur preview)**, and live **Simplified Chinese / English** switching.
* **Full WWAN SMS & Contacts Management**
  * Directly interfaces with native Windows `wwanapi.dll` (MBN COM API) with a full **3GPP TS 23.040 PDU codec** supporting GSM-7, UCS-2 Unicode, and multipart long SMS reassembly/splitting.
  * **One-click OTP / verification code copy**, native Win32 system tray, real-time notifications, and Windows startup integration.
  * **Portable Storage & Legacy DB Import**: Stores data under `<AppRoot>\DB\`, one-click backup to `backups\`, and **seamless import from legacy `MbnSms_zhcn.db`**.
* **Modular Architecture + Built-in "5G CPE Console" (Qualcomm QMI-over-MBIM)**
  * Protected by a two-step read-only probe unlock mechanism and toggleable under **Settings → Extension Modules**.
  * **Live 5G/4G RF Telemetry & Interactive Chart**: Cellular-Z inspired layout displaying real-time 5G SA/NSA & LTE Band, ARFCN/Frequency, RSRP, RSRQ, SINR, PCI/TAC/NCI, APN, IP/MTU, negotiated link speed, and **QCI/5QI**, paired with a dual-axis live waveform chart (hover crosshair tooltip) and handover log.
  * **RAT & Band Locking**: Switch between Auto (5G+4G), 5G Only, and 4G Only; lock NR/LTE bands (`TLV 0x2F`/`0x30`) with hardware-capability-aware one-click reset to defaults.
  * **Hardware GNSS Locator (`QMI LOC`)**: Direct GPS / BeiDou / Galileo / GLONASS / QZSS positioning with a **live polar Skyplot (crisp vector country flags)**, detailed satellite table, altitude, speed, accuracy, and map viewer.
  * **SIM / eSIM & Hardware Diagnostics (`QMI UIM / SAR / TS / DMS / VOICE`)**: Multi-slot status & switching, modem temperature sensors, SAR RF state & Tx power, FCC Lock & hardware whitelist profile checker, SIM Carrier Lock detector, and QMI VOICE dial/answer/hangup test panel.
  * **Automatic SMS Forwarding**: Forward incoming SMS via Webhook (JSON POST) with optional keyword filtering.

### Download & Usage

Download the single-file portable binary for your platform from [Releases](https://github.com/JinkelaProMax/WwanSmsToolkit/releases):
* **Windows on ARM64**: `WwanSmsToolkit-v1.0.3-win-arm64.exe`
* **Windows x64**: `WwanSmsToolkit-v1.0.3-win-x64.exe`

> Requires [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (if missing, launching the app automatically prompts and opens the matching official download page).

### License

Licensed under the [MIT License](LICENSE). Designed by Jinkela with Gemini Neon.
