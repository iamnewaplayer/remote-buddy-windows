# G9N9N 多版本兼容性与诊断日志指南

本文说明 Remote Buddy Windows 版在 **Chromecast with Google TV Voice Remote（G9N9N，VID `18D1` / PID `9450`）** 及全系列支持遥控器上的批次兼容方案、各固件/硬件变体的按键报文编码，以及遇到未兼容变种时如何收集诊断日志。

> **关于真机验收范围的说明**：软件层面的构建与单元测试通过**不等于**对应批次已完成真机验收。下文明确区分「已在 Windows 11 真机逐键验证」与「协议已实现并通过单元测试、待对应批次真机验证」的范围。

---

## 一、Remote Buddy Windows 版支持的所有遥控器类型

| 遥控器系列 / 批次 | 硬件标识 | 语音链路 | 普通按键采集路径 | 当前 Windows 验证状态 |
| --- | --- | --- | --- | --- |
| **小米语音遥控器 (`RC003`)** | VID `2717` / PID `32B8`（名称常含 `MI RC`） | BLE GATT ATVV（`AB5E0001`） | Raw Input + BthPort ETW 补取返回与音量加减（含 `0x0064` 八字节报告） | **已在 Windows 11 真机验证**（方向、确认、主页、菜单、返回、音量加减、电源与语音） |
| **小米遥控器 (`RC001` 等同系)** | VID `2717` | BLE GATT ATVV（`AB5E0001`） | Raw Input + Xiaomi HID/ETW 解析 | 协议共享实现，**Windows 真机验收待补** |
| **G9N9N — 8 字节索引批次 (`0x0110`)** | `18D1:9450`（ATT 句柄 `0x0029`） | BLE GATT ATVV（`0x08 -> MIC_OPEN -> 0x04`） | BthPort ETW 解析 8 字节索引 `[code, 0..0]`（命中 `0x0029` 后自动锁定） | **已在 Windows 11 真机验证** |
| **G9N9N — 规范 Report 1 两字节/三字节批次 (`0x0110 / FW 26.2`)** | `18D1:9450`，`HID 0x0110` / 固件 `26.2` | 同上 ATVV 语音链路 | BthPort ETW 解析 2 字节索引 `[code, slot2]` 与含 ID 3 字节 `[0x01, code, slot2]`（均解码首键 `code`） | 协议实现并通过单元测试，**对应批次 Windows 真机验收待补** |
| **G9N9N — 1 字节短包批次 (`A0 / FW 26.7` 含 `26.7-JP`, `0x0110 / FW 26.0`)** | `18D1:9450`，硬件 `PVT/MP`，如句柄 `0x0046` | 同上 ATVV 语音链路（`ATT MTU 247`） | BthPort ETW 直接解析 1 字节索引 `[code]` 与 `[0x00]` 松开（以及 2 字节 `[c1, c2]`，解码首键 `c1`） | 协议实现并通过单元测试，**对应批次 Windows 真机验收待补** |
| **G9N9N — 韩国产 `A3 / FW 26.0` 直发 `AudioStart` 批次 (`0x0110`)** | `18D1:9450`，`DIS 2A24=A3`，固件 `26.0`，硬件 `CR PVT/MP`，`HID 0x0110`（见 [#118](https://github.com/zfdang/remote-buddy-windows/issues/118)） | BLE GATT ATVV v1.0（`frame_size=240` / 16 kHz，**不发 `0x08` 直接发送 `0x04 03 02 <sid> -> 0x00 02`**；主机 `0x0C 00 -> 0x04 00 02 00` 正常） | BthPort ETW 在 `attr=0x0046` 实测 1 字节载荷（如主页 `0A` / 松开 `00`），按 1 字节索引解析 | 智能切换双路径已适配并通过单元测试，**全键与智能切换真机验收待补** |
| **G9N9N — `HID 0x011B` Report 2 批次** | `18D1:9450`，`HID 0x011B`（DIS `HID_MOUSE`，固件 `0.0.1`，见 [#344](https://github.com/zfdang/remote-buddy/issues/344)） | 同上 ATVV 语音链路 | BthPort ETW 解析 2 字节/3 字节小端 Consumer Usage（及含 ID `0x02` 3 字节） | **已在 Windows 11 真机验证**（按键映射 + 语音链路，报文见下文） |
| **Google `GY3LE`** | 同系候选名称识别 | BLE GATT ATVV | 按 G9N9N 同系列规则解析 | **Windows 真机验收待补** |
| **T1-Remote** | VID `620A` / PID `0407` | BLE GATT ATVV（16 kHz / 8 kHz 等） | Raw Input / 直接 HID / ETW | **Windows 真机验收待补** |

---

## 二、短报告 G9N9N 批次为何需要底层蓝牙恢复（Windows ETW / macOS BTLEServer 日志）？

市面上的 G9N9N 兼容款尽管同为 `18D1:9450`、DIS 型号常见 `A0` / `A3`，甚至 HID Version 同为 `0x0110`，仍存在三种主要 HID 报告实现差异：

1. **`A0 / 固件 26.7` 短报告批次（及现象一致的 `0x0110 / 26.0 CR PVT/MP`、`A3 / 26.0`）**：HID 描述符声明 Report 1 含两个 8 位槽位（不含 ID 应为 2 字节），但单按和松开只在 ATT 线上发 **1 字节**（如上 `03`、松开 `00`，句柄 `0x0046`）；仅双键同时按下才凑齐 2 字节。
2. **`HID 0x011B` Report 2 批次**：使用 Report ID `2` 的 16-bit 小端 Consumer Usage 编码，描述符声明不含 ID 3 字节，但固件实际仅发送 **2 字节**（如上 `42 00`、松开 `00 00`）。

`0x011B` 的智能切换模式兼容固件延迟上报语音键短按的情况：若遥控器在按下后 `1.0–1.5 秒`主动发送 `AUDIO_STOP`，且本次按压未收到音频包，则尝试重开麦克风进入免提。此外，该批次固件会忽略 `MIC_EXTEND` 并在约 60 秒后静默断流；在 ATVV v1.0+ 且处于免提智能切换模式时，主机每 `55 秒`主动执行一次分段轮转（`MIC_CLOSE -> AUDIO_STOP -> MIC_OPEN`）以规避约 60 秒断流，总会话时长上限仍由全局自动停麦超时控制。该批次已在 Windows 11 真机验证，可正常工作。
3. **`0x0110 / 固件 26.2`（或 Windows 8 字节批次）**：发送与描述符匹配的完整 2 字节索引 `XX 00`（带 Report ID 为 `01 XX 00`）或 8 字节 `[XX, 0..0]`。

在 macOS 上，`BTLEServer`（或系统 HID 驱动）会对所有报告严格校验“实际字节数是否等于描述符声明长度”，长度不符会在送达应用层的 `IOHID` 之前被静默丢弃；因此 macOS 版 Remote Buddy 针对这类短报告批次，也提供可选的 **`BTLEServer` 蓝牙日志恢复（`.mobileconfig`，默认关闭）** 从系统蓝牙日志内存中恢复短报文以支持各类 G9N9N 型号。

在 Windows 上，Remote Buddy 通过 **BthPort ETW（Event 402）** 读取蓝牙栈提供的 **HCI ACL / L2CAP / ATT（`0x1B` Notification / `0x1D` Indication）帧**。只要 Windows 提供载荷且应用能确认连接归属，就可以尝试解码实际报文，即使字节数与 HID 描述符不同。Windows 可能省略载荷，连接探测也可能匹配失败。

> 注意：ATVV 语音按键与 16 kHz 4-bit IMA-ADPCM 音频流走独立的 BLE GATT 服务（`AB5E0001`），与上述 HID 报告格式无关（ATVV `codec = 0x02` 表示 16 kHz 采样率下的 IMA-ADPCM 压缩流，解码还原后为 16 kHz / 16-bit 单声道 PCM，而非空口直传未压缩 PCM）。各批次语音启动存在两条路径：`0x08 (StartSearch) -> MIC_OPEN (0x0C) -> 0x04 (AudioStart)`，以及跳过 `0x08` 直接发送 `0x04 (AudioStart)`（如 `A3 / 26.0`、部分 `0x011B`）。智能切换按能力位统一适配所有支持智能切换的 Google ATVV 遥控器（`G9N9N`、`GY3LE`、`ZTKA-IR57`；不影响 `T1-Remote`、小米 `RC003` 与纯「按住说话」模式），同时兼容上述两条路径，默认按**实际音频流时长（`AudioStart` 至 `AudioStop` 的流持续时间，而非物理按键总按住时长；若 `0x08 -> MIC_OPEN -> 0x04` 握手存在明显 BLE 往返延迟，实际音频流不足 `0.7s` 的短暂按住也会进入免提）**判定短按免提（`< 0.7s`）或长按松手即停（`>= 0.7s`）；仅 `HID 0x011B` 额外保留前文所述的 `1.0–1.5s` 零音频延迟短按兼容窗口作为单独例外。

### Windows 11（26100）`A0 / 26.7-JP` 实测 GATT 全景与常见误判

以下为 Windows 11（Build 26100）BLE 直接枚举一台日版 G9N9N（广播名 `Chromecast Remote`）的实测参考，可用于比对新收到的硬件日志：

- **DIS 服务（`0x180A`，9 个只读特征）**：
  - `0x2A24` 型号：`A0`
  - `0x2A26` 固件版本：`26.7`
  - `0x2A27` 硬件版本：`PVT/MP`
  - `0x2A28` 软件版本：`26.7-JP`（含区域固件后缀）
  - `0x2A29` 制造商：`Google Inc.`
  - `0x2A50` PnP ID 原始值：`01 D1 18 50 94 10 01`（源 `01` Bluetooth SIG，`VID=0x18D1`，`PID=0x9450`，`REV=0x0110`）
  - 另含 `0x2A23`（System ID）、`0x2A25`（序列号）、`0x2A2A`（IEEE 认证数据）。
- **10 个 GATT 服务全景（`ATT MTU = 247`）**：
  - 标准服务：`0x1800`（Generic Access，3 特征）、`0x1801`（Generic Attribute，0 特征）、`0x180A`（DIS，9 特征）、`0x180F`（电量 `0x2A19` 读+通知）、`0x1813`（扫描参数 `0x2A4F` 无响应写、`0x2A31` 通知）、`0x1812`（HID over GATT）、`AB5E0001`（ATVV 语音 `AB5E0002/0003/0004`）。
  - 私有服务：`F000BBC0`（`BBC1` 读写、`BBC2` 写、`BBC3` 读）、`6C6F6701`（`6705` 读）、`D343BFC0`（`BFC1–BFC4` 写、`BFC5` 通知）。这些服务句柄通常在 `0x1812` 区间之外，不会进入按键解码。
- **排雷基线（区分非标准/无语音兼容款）**：
  - `AB5E0001` 必须存在且可发现 `0002/0003/0004` 三个特征，缺少语音服务的通常不是原厂固件；同时 `0x2A29` 应为 `"Google Inc."`、`0x2A50` 应解出 `18D1:9450:0110`（注：静态字符串与 ID 可被高仿固件复制，仅作为基础排除下限，不能单独证明原装）。
- **两个常见 Windows 枚举误判**：
  1. **`0x1812` 显示 0 特征**：由 Windows HOGP 驱动独占所致，第三方枚举返回空或 `AccessDenied` 属正常现象，不代表设备没有 HID；Remote Buddy 仅读取服务级 `StartHandle` 计算 `hidRange`，不依赖枚举 `0x1812` 内部特征。
  2. **`AB5E0001` 枚举 0 特征或全服务为空**：常见原因是 Windows 蓝牙绑定/GATT 缓存损坏（重新配对可恢复，应用亦会在缓存失败时自动以 `BluetoothCacheMode.Uncached` 重试）、另一程序占用该服务，或遥控器处于休眠/断链状态。

### Windows 11（26300）`HID 0x011B` / 固件 `0.0.1` 真机验证记录

用户随 [#344](https://github.com/zfdang/remote-buddy/issues/344) 提供的完整 `app.log`（应用版本 `v26-12-03.277`，设备 `GoogleG9N9N/hid_mouse`，固件 `0.0.1`）确认该批次按键与语音均正常工作。

**普通按键实测报文**（与第三节码表一致）：

```text
ETW button: Back Down protocol=GoogleG9N9N acl=0x0800 attr=0x002B opcode=0x1B len=2 format=ConsumerUsage2Byte report=2402
ETW button: Back Up   protocol=GoogleG9N9N acl=0x0800 attr=0x002B opcode=0x1B len=2 format=Release2Byte       report=0000
  → Mapped preset shortcut button=Back shortcut='Escape' sent=True
ETW button: Ok   Down protocol=GoogleG9N9N acl=0x0800 attr=0x002B opcode=0x1B len=2 format=ConsumerUsage2Byte report=4100
ETW button: Ok   Up   protocol=GoogleG9N9N acl=0x0800 attr=0x002B opcode=0x1B len=2 format=Release2Byte       report=0000
  → Mapped preset shortcut button=Ok shortcut='Enter' sent=True
```

`report=2402` / `4100` 即码表中的 `24 02`（Back，`0x0224`）与 `41 00`（Ok，`0x0041`），松开为 `0000`。300 条日志均为 INFO，无 ERROR/WARN。

**语音链路**（13 个完整会话，SessionId 36–48）：

```text
ATVV packet AudioStart (0x04): Interaction=0x03, Codec=0x02, SessionId=36
Accepted remote-initiated voice session 36. State -> Streaming
USB/IP voice shortcut start: Tool=DoubaoInput/WeChatInput, Mode=HoldToTalk, Success=True
ATVV AudioStop received: Reason=0x02 / 0x00
Voice session closed and audio stopped. State -> Idle
USB/IP voice shortcut end: Success=True
```

DoubaoInput（`RAlt`）与 WeChatInput（`Ctrl+F5`）两种工具均发射成功，向导转写验证也收到了音频信号。

### Windows 11（26100）`A3 / 固件 26.0`（韩国产）实测 Probe 记录

用户随 [#118](https://github.com/zfdang/remote-buddy-windows/issues/118) 提交的 `RemoteBuddy_G9N9N_A3_probe.log`（应用版本 `v26-12-08.351`，Windows 11 Build `26100` x64）记录了该批次完整特征：

- **DIS 与 PnP 身份**：广播名 `Chromecast Remote`，`2A29=Google Inc.`，`2A24=A3`，`2A26=26.0`，`2A27=CR PVT/MP`，`2A28=26.0`，`2A50=01 D1 18 50 94 10 01`（`18D1:9450`, `version=0x0110`），`ATT MTU = 247`。
- **ATVV 能力与帧长**：`GET_CAPS (0A 01 00 00 03 03)` 返回 `CAPS_RESP (0B 01 00 02 03 00 F0 01 00 1A)`（`version=1.0`, `codecs=0x02`, `interaction=0x03`, `frame_size=240`, `16000 Hz`）。
- **语音握手差异（跳过 `0x08` 直接 `0x04`）**：
  - 短按：遥控器直接推流 `RX 04 03 02 5F`，松手立即发送 `RX 00 02`（14 包 / 282 ms 后断流）。
  - 长按：遥控器直接推流 `RX 04 03 02 61`（124 包 / 3703 ms），松手发送 `RX 00 02`。
  - 主机 `MIC_OPEN`：`TX 0C 00` → `RX 04 00 02 00`（持续推流 129 包 / 3843 ms，遥控器不主动停流）→ `TX 0D 00`。
- **ETW 按键报文**：实测 `主页` 键在 `attr=0x0046` 上报 1 字节 `0A` / 松开 `00`。

---

## 三、G9N9N 支持的 ATT 载荷格式与 14 键对照表

在蓝牙 ATT 链路上（ETW 抓取的 Notification/Indication Payload，**不含系统外加的 Report ID**，除非固件自身将 Report ID 编码在特性值中），Remote Buddy 目前支持以下 4 类载荷编码：

| 载荷类别 | 长度 | 格式特征 | 松开报文 | 适用批次 |
| --- | --- | --- | --- | --- |
| **8 字节索引 (`Indexed8Byte`)** | 8 字节 | `[idx, 0, 0, 0, 0, 0, 0, 0]`，`idx = 1..17` | `00 00 00 00 00 00 00 00` | Windows 实测 `0x0029` 样机 |
| **1 字节索引 (`Indexed1Byte`)** | 1 字节 | `[idx]`，`idx = 1..17` | `00` | `A0 / 26.7`（实测抓包）、`A3 / 26.0`（`attr=0x0046`）、`0x0110 / 26.0` |
| **2 字节索引 (`Indexed2Byte`)** | 2 字节 | `[idx1, idx2]`，`idx1 = 1..17, idx2 = 0..17`（遥控器不支持双键组合映射，仅解码首键 `idx1`） | `00 00` (`Release2Byte`) | `0x0110 / 26.2`、`26.7` 两字节载荷 |
| **2 字节 / 3 字节 Consumer Usage (`ConsumerUsage2Byte` / `ConsumerUsage3Byte`)** | 2 或 3 字节 | 小端 16-bit Consumer Usage `[lo, hi]` 或 `[lo, hi, 00]` | `00 00` 或 `00 00 00` | `HID 0x011B`（短 2 字节或合规 3 字节） |
| **含 Report ID 3 字节 (`ReportId3Byte`)** | 3 字节 | 首字节 `0x01`（双索引）或 `0x02`（2 字节 Usage） | `01 00 00` / `02 00 00` | 显式带 Report ID 头的特征值 |

**数学无冲突保证**：Report 1 所有索引值为 `0x01..0x11`（1~17），而 `G9N9NProtocol.ConsumerButtons` 中所有 16-bit Consumer Usage 的低字节均 `>= 0x21`（33），两者数值空间**完全不相交**。

### 全部 14 颗普通按键码表

| 按键 | `Indexed1Byte`<br>*(26.7 等 1 字节)* | `Indexed2Byte`<br>*(26.2 等 2 字节)* | `Indexed8Byte`<br>*(0x0029 8 字节)* | `ConsumerUsage2Byte`<br>*(0x011B 2 字节小端)* |
| --- | :---: | :---: | :---: | :---: |
| 电源 (`Power`) | `01` | `01 00` | `01 00 ... 00` | `9E 01` (`0x019E`) |
| *(预留索引 2：Play/Pause)* | `02` | `02 00` | `02 00 ... 00` | `CD 00` (`0x00CD`) |
| 上 (`Up`) | `03` | `03 00` | `03 00 ... 00` | `42 00` (`0x0042`) |
| 下 (`Down`) | `04` | `04 00` | `04 00 ... 00` | `43 00` (`0x0043`) |
| 左 (`Left`) | `05` | `05 00` | `05 00 ... 00` | `44 00` (`0x0044`) |
| 右 (`Right`) | `06` | `06 00` | `06 00 ... 00` | `45 00` (`0x0045`) |
| 确认 (`Ok`) | `07` | `07 00` | `07 00 ... 00` | `41 00` (`0x0041`) |
| 静音 (`Mute`) | `08` | `08 00` | `08 00 ... 00` | `E2 00` (`0x00E2`) |
| *(预留索引 9：Menu/App)* | `09` | `09 00` | `09 00 ... 00` | `21 02` (`0x0221`) |
| 主页 (`Home`) | `0A` | `0A 00` | `0A 00 ... 00` | `23 02` (`0x0223`) |
| 返回 (`Back`) | `0B` | `0B 00` | `0B 00 ... 00` | `24 02` (`0x0224`) |
| 音量＋ (`VolumeUp`) | `0C` | `0C 00` | `0C 00 ... 00` | `E9 00` (`0x00E9`) |
| 音量－ (`VolumeDown`) | `0D` | `0D 00` | `0D 00 ... 00` | `EA 00` (`0x00EA`) |
| YouTube | `0E` | `0E 00` | `0E 00 ... 00` | `77 00` (`0x0077`) |
| Netflix | `0F` | `0F 00` | `0F 00 ... 00` | `78 00` (`0x0078`) |
| *(预留索引 16：Custom)* | `10` | `10 00` | `10 00 ... 00` | `79 00` (`0x0079`) |
| 输入源 (`Input`) | `11` | `11 00` | `11 00 ... 00` | `89 01` (`0x0189`) 或 `89 00` (`0x0089`) |
| **松开** | `00` | `00 00` | `00 00 ... 00` | `00 00` |

> **关键修复细节**：`2 字节索引` 解析强制要求首字节 `report[0] >= 1`（即使在 ATT 层直接按两字节解析时也不会将 `01 00` 电源键误认为 Report ID 1 松开，也不会将 ATVV 控制报文 `00 02` 即 `AUDIO_STOP` 误判为 `0x02 Play/Pause`）。

---

## 四、如何保证原有 `0x0029` 已验证型号零回归？

放开其他 GATT 句柄以兼容多批次时，最大的风险是把 ATVV 控制包、电池电量通知（如 `0x0A` 误判成 Home 键 `Win+Tab`）或鼠标包误当作按键。系统通过四层防护消除回归风险：

1. **动态 GATT 布局发现与 HID 句柄范围限制（[WinRtBluetoothManager](../src/RemoteBuddy.Platform.Windows/Bluetooth/WinRtBluetoothManager.cs)）**
   - 连接 G9N9N 后，向系统缓存读取一次完整的 GATT 服务列表，定位 HID Service（`0x1812`）的起止句柄范围 `[HidHandleStart, HidHandleEnd]`。
   - 若成功找到 `0x1812`，只允许该区间内的 ATT 通知进入按键解码；Battery（`0x180F`）、Device Information（`0x180A`）等服务句柄天然落在区间外，无法冒充按键。
   - 若未能获取 `0x1812` 区间，则只放行已实测确认的两个 HID 句柄 `0x0029` 与 `0x0046`。
2. **显式排除 ATVV 与非 HID 特征句柄**
   - `ATVV TX / Audio / Control` 的声明句柄与值句柄（`h` 及 `h + 1`，覆盖诸如音频 `0x003C` 与控制 `0x003F`），以及整个 ATVV 服务区间（`AB5E0001`，在缺少 `0x1812` 时还会补充扫描其余非 HID 特征句柄），均会被加入 `ExcludedAttributes` 并同步序列化传给提权 ETW 子进程；同时在布局发现期间保留活跃 ATVV 服务对象不释放，避免影响语音事件订阅。
   - 任何来自排除句柄的报文在 ETW 入口即被静默丢弃（例如 `START_SEARCH 0x08` 永远不会撞码静音键 `0x08`）。
3. **`0x0029` 首次有效按键自动锁定（零回归锁死机制）**
   - 当已连接设备在经典句柄 `0x0029` 上成功解析到任意一次有效按键按下（`isDown == true`）后，该次连接立即锁定 `LockedG9N9NHandle = 0x0029`，同连接内后续来自其他句柄的报文一律忽略；蓝牙断开或重连后自动清除锁定。
4. **多长度脱敏包检测**
   - 当 Windows 注册表未关闭 BthPort ACL 脱敏时，Windows 会把 1 / 2 / 3 / 8 字节 HID 通知截断为仅剩 3 字节 ATT 头（L2CAP 长度分别为 `4 / 5 / 6 / 11`）。ETW 均能捕获截断并通知向导提示提权或配置注册表。

---

## 五、新变种诊断日志与问题排查 / 反馈方式

遇到“语音能用但普通按键无反应”时，先看日志能否把 ETW 通知关联到遥控器，再根据实际收到的按键报文判断编码。相同的型号、固件和 HID 版本也可能使用不同的按键编码。

### 1. 日志文件位置

日志默认保存在当前用户的应用数据目录：

```text
%APPDATA%\RemoteBuddy\logs\app.log
```

（单文件上限 5 MB，自动轮转保留 `app.1.log` ~ `app.3.log`。）

### 2. 日志中的关键条目说明

当连接 G9N9N 并按下按键后，`app.log` 会记录以下结构化诊断信息（不包含任何语音波形或口述文本）：

1. **硬件与 PnP 版本信息 (`BluetoothManager`)**
   ```text
   Bluetooth remote hardware: addr=0x..., model='A0', firmware='26.7', softwareRev='26.7-JP', hardwareRev='PVT/MP', manufacturer='Google Inc.', pnp='18D1 / 9450', pnpVersion='0x0110', voiceProtocol='ATVV 1.0'
   ```
   用于确认遥控器的 DIS 型号、固件版本、软件区域版本、硬件修订、制造商以及 `PnP ID` 中的 `HID ProductVersion`（例如 `0x0110` 或 `0x011B`）。

2. **GATT 服务布局与筛选区间 (`BluetoothManager`)**
   ```text
   G9N9N GATT layout for 0x...: hidRange=0x0025..0x0050, excluded=[0x0052, 0x0054, 0x0056], services=[0x1800@0x0001..0x000F, 0x1812@0x0025..0x0050, ...]
   ```
   记录本机看到的完整 GATT 服务句柄划分、`0x1812` HID 区间以及排除清单。

3. **报告格式与逐键报文 (`ChromecastEtwReceiver`)**
   ```text
   G9N9N ETW report format observed: addr=0x..., attr=0x0046, format=ConsumerUsage2Byte, len=2, sample=4200, button=Up, down=True
   ETW button 0x...: Up Down protocol=GoogleG9N9N acl=0x0801 attr=0x0046 opcode=0x1B len=2 format=ConsumerUsage2Byte report=4200
   ```
   每个已识别的按下或松开事件都带实际报文。若 Windows 省略了载荷，日志记为 `report=redacted`。若 ETW 还未绑定，`ETW unassigned notification` 只记录候选通知的句柄和长度，设备归属仍待确认。

4. **未识别或区间外的按键通知 (`ChromecastEtwReceiver`)**
   ```text
   G9N9N ETW unrecognized notification [UnknownPayload]: addr=0x..., attr=0x0048, opcode=0x1B, len=4, hex=02420000 (hidRange=0x0025..0x0050)
   ```
   * `[UnknownPayload]`：在 HID 句柄范围内收到了暂未识别的载荷长度或键值，`hex=` 即为遥控器发出的原始十六进制字节。超过 **16 字节** 的载荷会出于音频隐私保护记录为 `hex=<omitted>`，绝不会将音频波形写入日志。
   * `[OutsideHidRange]`：非排除句柄但在已计算 HID 区间之外收到了通知（例如某些改写了服务排布的兼容固件）。
   * `[UnlistedAttribute]`：系统未能返回 HID 范围时，回退名单（`0x0029`/`0x0046`）之外收到的通知。
   * **防刷屏机制**：相同 `(reason, attr, len, hex)` 每次连接只记录 1 次，且每条蓝牙连接最多记录 **32 条** 未识别条目，超过后记录封顶提示并停止追加。

### 3. 遇到不兼容型号时如何反馈？

请按以下步骤提供日志信息以便快速适配：

1. 先配对并连接问题 G9N9N 遥控器，等待 **5 秒**（让 `G9N9N GATT layout` 与 `Bluetooth remote hardware` 写入日志）。
2. 打开向导按键测试页（或主界面），对着无反应的按键依次各短按一下（建议按：**上、下、左、右、OK、返回、主页、静音、音量＋、音量－、YouTube、Netflix、电源、输入源**）。
3. 打开 `%APPDATA%\RemoteBuddy\logs\app.log`（如为隐私考虑可掩码蓝牙 MAC 地址后 6 位），提取包含以下前缀的日志行并在 GitHub Issue 提交：
   - `Bluetooth remote hardware`
   - `G9N9N GATT layout`
   - `ETW bound`
   - `ETW GATT probe`、`ETW unassigned notification`
   - `ETW button`、`HidDeviceReader event`、`Mapped keyboard shortcut`、`Mapped media command`
   - `G9N9N ETW report format observed`
   - `G9N9N ETW unrecognized notification`
   - `Windows omitted a verified button code`

拿到归属明确的报文后，可用 `attr=`、`len=`、`report=` 或 `hex=` 对照实际按键顺序，判断是否命中已有解码格式。若只有未绑定或截断的记录，需要先排查 Windows 的采集和绑定阶段。
