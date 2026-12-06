# 按键监听与快捷键注入规范 (Input & Hotkeys)

本文档阐述 Windows 平台下遥控器按键的捕获层级限制、输入法端到端时序保证（首尾音防护）、SendInput 64位结构对齐与 UIPI 权限边界。

---

## 一、按键事件处理层级与系统限制

在 Windows 系统中，捕获和拦截外部 HID 设备的按键存在明确的系统级机制限制。必须清晰区分以下三个层级：

```text
┌─────────────────┐       ┌─────────────────┐       ┌─────────────────┐
│     Level 1     │       │     Level 2     │       │     Level 3     │
│   全局监听 (Sink)│  ──>  │   附加映射 (Add) │  ──>  │   替换屏蔽 (Block)│
└─────────────────┘       └─────────────────┘       └─────────────────┘
 Raw Input (RIDEV)        触发自定动作 + 原始动作   拦截原始系统动作
 (可区分遥控器设备)       (如音量键打字且调音量)     (低级钩子无法区分设备)
```

### 1. Level 1: 全局监听 (Passive Monitoring)
* **技术实现**：通过 Win32 [Raw Input API](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-rawinputdevice) 注册键盘（`0x01/0x06`）及 Consumer Control（`0x0C/0x01`），启用 `RIDEV_INPUTSINK` 标志。
* **特性**：窗口无焦点时也可接收 Windows 交付的报告。应用通过 `RAWINPUT.header.hDevice` 对应的设备标识匹配实体。参见 [Windows 遥控器输入实现](windows-remote-input.md)。
* **边界**：**Raw Input 纯粹作为监听者（Sink），绝不能阻止原始按键继续传递给系统！**

### 2. Level 2: 附加映射 (Additive Mapping)
* **行为**：捕获到遥控器按键后，触发用户配置的快捷键或文本注入，**但原始系统按键动作仍然会发生**。
* **示例**：若将遥控器“音量加”键映射为常用语，按下时会在屏幕上输入文字，**同时系统的音量条也会增加**。

### 3. Level 3: 替换原始动作 (Exclusive Replacement / Blocking)
* **难点与矛盾**：
  * 若要彻底“吞掉（Block）”原始按键，传统 Windows API 需要使用低级键盘钩子 `SetWindowsHookEx(WH_KEYBOARD_LL)`；
  * 但是，[KBDLLHOOKSTRUCT 结构体](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-kbdllhookstruct) **根本不包含设备句柄 `hDevice`**！
  * 如果在全局钩子中直接拦截并返回 1，会导致用户电脑自带的物理键盘对应按键也被误拦截。
普通键当前采用附加映射。遥控器的原生菜单键（`VK_APPS`，`0x5D`）交给 Windows 处理，不做映射。语音链路另有针对物理 F5 的防护，是否启用取决于目标输入法快捷键。

T1-Remote 的语音键可能同时发送 Consumer Control `AC Search`（`0x0221`），Windows 可能通过 `WM_APPCOMMAND` 打开搜索面板。已配置的 T1 连接就绪期间，低级钩子只在 Windows 实际投递物理 `VK_BROWSER_SEARCH` 时拦截。语音仍由 ATVV 控制。低级钩子无法区分设备，因此这段时间其他键盘上专用的搜索键也会受影响。`Win+S`、Windows 键和注入的快捷键照常工作。诊断日志分别记录 T1 的原始搜索报文、钩子收到的搜索键，以及 Remote Buddy 窗口收到的搜索命令。搜索命令发给其他应用时，Remote Buddy 的窗口日志不会看到它。

发送 Consumer Control `AC Home`（`0x0223`）的遥控器（Google G9N9N / GY3LE 与 T1-Remote）在连接就绪期间，低级钩子会拦截物理 `VK_BROWSER_HOME`（`0xAC`），阻止 Windows 原生打开浏览器首页；标准物理键盘的 `Home` 键为 `VK_HOME`（`0x24`），不受影响。诊断日志同时记录钩子收到的 `0xAC` 事件与 Remote Buddy 窗口收到的 `WM_APPCOMMAND`（`APPCOMMAND_BROWSER_HOME = 7`）。

---

## 二、端到端时序保证：首音防截断与尾音防剪切

输入法与语音遥控器的联动绝非“按下发快捷键、松开立刻发结束”这么简单。由于蓝牙传输延迟与音频缓冲，时序必须严格编排：

```text
【语音启动流程 (Hold to Talk - Start)】
1. 用户按下遥控器语音键 (或遥控器上报 0x08 START_SEARCH)
2. 开启音频管线 Pre-roll 静音缓冲垫（50ms / 1600 字节 @ 16kHz 16-bit Mono）
3. 发送开始录音快捷键。豆包与 Chatterfly 使用已经准备好的 USB/IP 虚拟键盘，其他工具使用 Windows SendInput
4. 向遥控器下发 0x0C (MIC_OPEN) -> 接收 0x04 (AUDIO_START) 并提取 SessionID
5. 将 Pre-roll 缓冲与后续流数据无缝送入 WASAPI 输出

【语音结束流程 (Hold to Talk - Stop)】
1. 用户松开语音键
2. 【禁止立即停用输入法！】先向下发 0x0D (MIC_CLOSE, SessionID)
3. 持续接收 BLE 传输中的残余音频包，直到收到 0x00 (AUDIO_STOP) 或 250ms 尾包等待上限
4. 最后一批 PCM 数据送入 WASAPI 缓冲区
5. 异步等待虚拟音频队列排空 (Drain，上限 450ms + 45ms 收尾)
6. 【此时才向系统注入输入法结束录音快捷键】
```

---

## 三、`SendInput` 64 位结构对齐与 UIPI 权限边界

在 64 位 Windows 操作系统下，Win32 `INPUT` 结构体的大小与内存布局受 C++ `union` 最大成员制约。

### 1. 结构体大小对齐（x64 下严格为 40 字节）
在 64 位平台下，`MOUSEINPUT` 由于包含 64 位指针 `ULONG_PTR dwExtraInfo`，尺寸为 28 字节，向上 8 字节对齐后占据 32 字节。加上 `DWORD type`（4 字节 + 4 字节填充），整个 `INPUT` 结构体在 x64 下严格为 **40 字节**（32 位下为 28 字节）。
* 若 union 仅定义 16 字节的 `KEYBDINPUT`，会导致计算出的结构体尺寸错误，直接导致 `SendInput` 调用失败并报 `ERROR_INVALID_PARAMETER (87)`。

### 2. 正确完整的 C# P/Invoke 声明
```csharp
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential)]
public struct INPUT
{
    public uint type;
    public InputUnion u;
}

[StructLayout(LayoutKind.Explicit)]
public struct InputUnion
{
    [FieldOffset(0)] public MOUSEINPUT mi;
    [FieldOffset(0)] public KEYBDINPUT ki;
    [FieldOffset(0)] public HARDWAREINPUT hi;
}

[StructLayout(LayoutKind.Sequential)]
public struct KEYBDINPUT
{
    public ushort wVk;
    public ushort wScan;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct MOUSEINPUT
{
    public int dx;
    public int dy;
    public uint mouseData;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct HARDWAREINPUT
{
    public uint uMsg;
    public ushort wParamL;
    public ushort wParamH;
}

public static class NativeInputSender
{
    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    public static bool SendModifiedKey(ushort modifierVk, ushort keyVk)
    {
        var inputs = new INPUT[4];
        inputs[0] = CreateKey(modifierVk, false);
        inputs[1] = CreateKey(keyVk, false);
        inputs[2] = CreateKey(keyVk, true);
        inputs[3] = CreateKey(modifierVk, true);

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        return sent == inputs.Length;
    }

    private static INPUT CreateKey(ushort vk, bool isKeyUp) => new INPUT
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = isKeyUp ? KEYEVENTF_KEYUP : 0
            }
        }
    };
}
```

### 3. UIPI (User Interface Privilege Isolation) 权限约束
* **系统限制**：根据 Windows 安全架构，低完整性级别（普通权限）的进程向高完整性级别（以“管理员身份运行”）的窗口发送按键注入时，将被系统 UIPI 静默丢弃，`SendInput` 会返回 0 且失败；
* **应用设计说明**：
  * 本应用在普通权限下运行时，无法向以管理员身份运行的命令提示符、任务管理器或特权游戏注入快捷键；
  * 向导中应明确告知用户此项系统限制，或在需要时支持以提升权限重启。

---

## 四、按键直通（Direct Passthrough）与长按连发

在「按键映射」中，部分按钮支持配置为**「按键直通」（`DirectPassthrough`）**，通过 `SendInput` 直接保持底层按键的按下与松开生命周期（适用于视频倍速播放、快进快退等需要持续按住的场景）。

### 1. 支持范围与手势约束
* **非原生键盘遥控器（如 Google Chromecast G9N9N / GY3LE）**：
  * 仅限 `SingleClick` 配置「按键直通」，支持 **方向上 / 下 / 左 / 右**（`VK_UP` `0x26`、`VK_DOWN` `0x28`、`VK_LEFT` `0x25`、`VK_RIGHT` `0x27`）以及 **OK（确定）**（映射为**空格键 `VK_SPACE` `0x20`**）。
  * 启用「按键直通」后，同一按键的 `DoubleClick` 与 `LongPress` 手势会被抑制并锁定，其余功能键不提供该选项。
* **原生键盘导航遥控器（小米 RC001 / RC003 / ARN9、T1-Remote）**：
  * 方向键、OK（原生 `Enter`）与菜单键在 Windows 上直接由系统原生键盘通道传递，映射界面会将其锁定为原生直通，不使用软件 `SendInput` 直通分支。

### 2. 长按自动连发与安全释放
* **连发时机**：物理按下时立即发送一次 `KeyDown`（不等待双击或长按判定），松开时发送一次 `KeyUp`。按住持续超过初始延迟后，周期性发送不带中间 `KeyUp` 的重复 `KeyDown` 注入事件（系统按已按下状态生成自动重复按键消息）。
* **系统参数换算**：优先读取 Windows 辅助功能 **FilterKeys（筛选键）** 的精确毫秒设置（`SPI_GETFILTERKEYS` 启用时使用 `iDelayMSec` / `iRepeatMSec`）；未启用时读取标准键盘设置 `SPI_GETKEYBOARDDELAY`（`0..3` → `250..1000 ms`）与 `SPI_GETKEYBOARDSPEED`（`0..31` 按几何插值近似换算为 `~400 ms` 到 `~33 ms`，约 `2.5..30 Hz`）。
* **前台抑制与异常兜底**：
  * 当 **Remote Buddy 自身窗口位于前台** 时，仍发送首次按下 `KeyDown` 与松开 `KeyUp`，但抑制后续软件连发，避免本地窗口状态干扰。
  * 若在按住期间发生切换离开该应用专属覆盖映射、切换到 Remote Buddy 前台、进入映射预览/向导窗口、遥控器断连、应用退出或达到 **60 秒看门狗超时**，系统会立即补发 `KeyUp` 并停止连发（后续迟到的物理松开事件不会重复发送 `KeyUp`）。
  * 多只遥控器同时按住同一目标键时，共享单路连发流；先松开其中一只时仅在仍由另一只按住时顺延连发，直至最后一只松开才发送 `KeyUp`。
