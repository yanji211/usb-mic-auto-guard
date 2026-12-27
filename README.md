# USB Mic Auto Guard

> 自动盯守 USB 麦克风，一旦「用着用着突然没声、设备静默掉线」就自动执行 USB 端口电源循环（等价于软件拔插），无需手动重插或重启电脑。
>
> 零硬编码：自动识别并跟随 Windows **当前默认输入设备**对应的 USB 麦克风，换麦克风、换 USB 口、换电脑都能直接用。

© 2026 成都曼巴科技有限公司 · 保留所有权利

---

## 一、这是什么故障

廉价 USB 麦克风多采用 **USB Audio Class 1.0** + Windows 通用 `usbaudio.sys` 驱动。实际使用中会出现一种很烦人的间歇性故障：

- 整机、鼠标键盘、其它声音都正常，唯独麦克风突然没声音；
- 设备从 USB 总线上**静默掉线**（`MMDevices` 采集端点状态变成 `NOTPRESENT`，设备树里找不到该设备），系统日志往往**一条错误都不记**；
- 拔插一次麦克风或重启电脑后恢复，隔一段时间又复现。

它与微软 KB5124008 引发的 `USB Audio 1.0 Code 10` 不是同一类问题：本机系统已装最新累积更新、设备管理器无异常、无蓝屏，故障本质是 USB 音频链路偶发掉线（线材/接头接触、供电或设备固件）。

> 排查备注：Windows 事件查看器里若出现大量 `LiveKernelEvent P1: 144 / P2: 1017 USBXHCI`，请先核对报告 ID 是否全部相同——若是同一份旧 WER 报告被反复重放，它只是噪声，并非实时 xHCI 崩溃，不要因此去刷 BIOS。

## 二、功能特性

| 特性      | 说明                                                                                                                       |
| ------- | ------------------------------------------------------------------------------------------------------------------------ |
| 动态绑定    | 通过 Core Audio `IMMDeviceEnumerator` 取默认录音端点，结合 SetupAPI 枚举 USB Audio 设备，自动得出 `VID/PID`、父 Hub 与端口号；不写死任何设备 ID、端点 GUID 或端口 |
| 跟随切换    | 默认输入换成别的麦克风、或麦克风换到另一个 USB 口时，记录 `TARGET_CHANGED` 并自动重新绑定                                                                 |
| 自动恢复（三级） | 每 2 秒巡检，连续 2 次确认掉线后依次尝试：① 父 Hub 端口电源循环 `IOCTL_USB_HUB_CYCLE_PORT`（软件拔插）；② `pnputil /restart-device` 重启父 USB 根 Hub；③ `pnputil /restart-device` 重启父 xHCI 主机控制器。每级等待 20 秒，30 秒冷却防抖 |
| 安装成功提示  | MSI 安装完成弹出中文提示框，显示「安装成功」及已绑定的麦克风                                                                                         |
| 无窗口后台服务 | 注册为 Windows 服务 `UsbMicGuard`（`LocalSystem`，自动启动，失败 5 秒自动重启）                                                              |
| 零额外运行时  | 仅依赖 Windows 自带的 .NET Framework 4.x、SetupAPI、CfgMgr32、Core Audio                                                          |
| 完整日志    | 写 `%ProgramData%\UsbMicGuard\usb-mic-guard.log` 与系统「应用程序」事件日志（源 `UsbMicGuard`），每 30 分钟一条心跳                               |

## 三、安装

### 方式 A：MSI 安装包（推荐，Windows 10/11 x64）

1. 双击 [`UsbMicGuard-Setup.msi`](UsbMicGuard-Setup.msi)，UAC 弹窗点「是」，完成向导。
2. 服务会自动安装到 `%ProgramData%\UsbMicGuard\`，设为**自动启动并立即运行**。
3. 安装结束弹出中文「**USB Mic Auto Guard - 安装成功**」提示，并显示当前绑定的麦克风，点「确定」即可。

卸载：「设置 → 应用 → 已安装的应用 → USB Mic Auto Guard」，或执行 `msiexec /x UsbMicGuard-Setup.msi`。

### 方式 B：便携自编译安装器（无 MSI 时使用）

把 `UsbMicGuard-Setup.vbs` 与 `UsbMicGuard-Setup.ps1` 放在同一目录，双击 `.vbs` 并批准 UAC。安装器会用系统自带 .NET 编译器现场编译服务程序并注册服务，完成后弹窗提示结果。

卸载：双击 `UsbMicGuard-Uninstall.vbs`。

## 四、配置（可选）

配置文件：`%ProgramData%\UsbMicGuard\UsbMicGuard.config`

```ini
# 1 = 自动跟随 Windows 默认录音输入（推荐）
FollowDefault=1
# 留空为自动识别；如需钉死某个麦克风，可填 USB\VID_xxxx&PID_xxxx
VidPid=
# 巡检间隔（秒，1-60）
IntervalSec=2
# 端口循环后等待重新枚举的时间（秒，5-120）
WaitRecoverSec=20
```

改完重启服务生效：

```powershell
sc.exe stop UsbMicGuard
sc.exe start UsbMicGuard
```

日志里 `BOUND ...` 一行即为自动识别结果，例如：

```
BOUND name=USB2.0 Device / USB Audio Device vidPid=VID_0112&PID_0200 hub=USB\ROOT_HUB30\4&C7355C0&0&0 port=2
```

## 五、从源码构建

需要 Visual Studio 2022 / .NET SDK 与 WiX v5：

```bash
dotnet build UsbMicGuardSvc.csproj -c Release
wix build Product.wxs -o UsbMicGuard-Setup.msi -d "SourceDir=<本目录>"
```

修改 `UsbMicGuardSvc.cs` 后，运行 `build-setup.ps1` 可重新生成内嵌源码的便携安装器 `UsbMicGuard-Setup.ps1`。

## 六、排错

| 日志关键字                | 含义与处理                                                                                              |
| -------------------- | -------------------------------------------------------------------------------------------------- |
| `BOUND ...`          | 已成功绑定默认 USB 麦克风、父 Hub 与端口号                                                                         |
| `TARGET_CHANGED ...` | 默认输入或物理 USB 口发生变化，已自动重新绑定                                                                          |
| `CYCLE ...`          | 第 ① 级：已执行端口电源循环，正在等待设备重新枚举                                                                             |
| `CYCLE ... err=50`   | 设备已从 USB 总线脱枚举，端口上没有设备可循环，直接跳到第 ② 级（Win10 21H2+ / Win11 对空端口固定返回 `ERROR_NOT_SUPPORTED=50`） |
| `ESCALATE1 ...`      | 第 ② 级：`pnputil /restart-device` 重启父 USB 根 Hub；同一 Hub 上键鼠等 USB 设备瞬断 2~3 秒后自动恢复，无需重启系统                   |
| `ESCALATE2 ...`      | 第 ③ 级：`pnputil /restart-device` 重启父 xHCI 主机控制器（由 `CM_Get_Parent` 动态定位，无硬编码）；整条总线瞬断 3~5 秒后自动恢复             |
| `AUTO_RECOVERED`     | 某一级恢复成功，后面附带成功的阶段名                                                                                       |
| `ENDPOINT_DISABLED`  | 该音频端点在系统里被手动禁用，未做端口循环（需在声音设置中启用）                                                                   |
| `NEED_UNPLUG`        | 三级自动恢复均失败：优先换一根 USB 线，再换另一个后置 USB 2.0 口（勿经 Hub / 前置面板）；仍复发则是麦克风本体或主板 USB 控制器不稳，建议换 USB Audio 2.0 或带专用驱动的型号 |

辅助建议（稳定运行条件，非根因修复）：

- 关闭「USB 选择性暂停」：AC/DC 均设为 0；
- 经典声音面板 → 该麦克风「高级」→ 取消勾选「允许应用独占控制此设备」，避免语音输入法、远程控制软件独占占用音频流；
- 音频增强（Voice Clarity）可按识别效果自由开闭，本故障与它无关。

## 七、目录说明

| 文件                                                             | 用途                                |
| -------------------------------------------------------------- | --------------------------------- |
| `UsbMicGuard-Setup.msi`                                        | 正式 Windows Installer 安装包（含安装成功提示） |
| `Product.wxs`                                                  | WiX v5 安装包工程（含服务注册与成功提示自定义动作）     |
| `UsbMicGuardSvc.cs` / `UsbMicGuardSvc.csproj`                  | 服务源码与 Visual Studio 工程            |
| `UsbMicGuard.config`                                           | 默认配置模板                            |
| `UsbMicGuard-Setup.vbs` / `.ps1` / `UsbMicGuard-Uninstall.vbs` | 便携自编译安装/卸载器                       |
| `build-setup.ps1`                                              | 生成自包含 `UsbMicGuard-Setup.ps1`     |
| `UsbMicGuard-README.txt`                                       | 英文简版说明                            |
| `legacy/`                                                      | 早期硬编码版本守护脚本，仅作归档对照                |

## 八、实测验证记录

2026-12-27，Windows 11 Pro 26H2（Build 26300.10251），麦克风 `VID_0112&PID_0200` @ `USB\ROOT_HUB30\4&C7355C0&0&0` Port 2：

```
16:08:19 [SVC] DROP detected ... port=2
16:08:19 [SVC] CYCLE #1 result=DeviceIoControl failed err=50 usbdStatus=0
16:08:30 [SVC] ESCALATE1 pnputil exit=3010  (USB\ROOT_HUB30\4&c7355c0&0&0)
16:09:01 [SVC] ESCALATE2 ... pnputil exit=3010 (PCI\VEN_8086&DEV_7A60...)
16:09:30 [SVC] DROP detected ... port=2
16:09:34 [SVC] AUTO_RECOVERED stage=hub-restart
```

结论：设备从 USB 总线静默脱枚举后，端口循环返回 `err=50`（空端口无效），由第 ② 级 `pnputil /restart-device` 重启父 Hub 把麦克风自动拉回，未手动拔插、未重启系统。`exit=3010` 为 `ERROR_SUCCESS_REBOOT_REQUIRED`（命令已成功执行，PnP 建议择机重启以完成全部驱动变更），不影响本次恢复。
