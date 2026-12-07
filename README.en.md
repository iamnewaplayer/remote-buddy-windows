# Remote Buddy (Windows)

[简体中文](README.md) | **English**

Remote Buddy for Windows turns a Bluetooth TV remote into a system-wide voice-input and shortcut controller on Windows 10 and 11. Pick up the remote, speak, and release to send speech straight into WeType (WeChat Input), Doubao, Tencent Chatterfly, Typeless, Wispr Flow, Windows Voice Typing, or any custom hotkey-driven voice tool—while mapping ordinary remote buttons to custom shortcuts, media controls, URLs, applications, or common phrases.

[Website](https://remote.zfdang.com/index.en.html) · [Downloads](https://remote.zfdang.com/downloads/index.en.html#platform-windows) · [GitHub Releases](https://github.com/zfdang/remote-buddy-windows/releases/latest) · [Device Guide](https://remote.zfdang.com/device_en.html) · [Windows Guide (FAQ)](https://remote.zfdang.com/faq_en.html#windows-guide)

> 🍎 **Native macOS edition**: Looking for macOS? Visit the original **[remote-buddy (macOS)](https://github.com/zfdang/remote-buddy)** project (built in native Swift / AppKit with the `Remote Buddy Mic` CoreAudio driver). This repository is its **companion Windows 10/11 native port**, connecting directly over built-in PC Bluetooth without any extra USB receiver.

---

## Screenshots

> The screenshots below show the Light Mode layout with sample devices and a ready virtual microphone driver.

### General

<img src="docs/screenshots/readme-general.png" alt="Remote Buddy Windows General view" width="680">

---

### Devices

<img src="docs/screenshots/readme-devices.png" alt="Remote Buddy Windows Devices view" width="680">

---

### Integrations

<img src="docs/screenshots/readme-integrations.png" alt="Remote Buddy Windows Integrations view" width="680">

---

### Button Mapping

<img src="docs/screenshots/readme-mapping.png" alt="Remote Buddy Windows Button Mapping view" width="680">

---

## Key Features

- **No extra receiver, direct built-in Bluetooth**: Connects directly via native Windows 10/11 WinRT BLE GATT APIs to Xiaomi, Google Chromecast, and other compatible Bluetooth remotes—no 2.4 GHz dongle required.
- **Low-latency audio pipeline & syllable-loss protection**: Implements the full ATVV voice protocol state machine (including `AUDIO_SYNC` calibration and dynamic `SessionID` tracking) and a pure-C# in-memory 16 kHz / 16-bit mono IMA ADPCM decoder with WASAPI Pre-roll and Drain buffering so input tools don't clip the first or last syllables.
- **Built-in presets for major voice tools**: Supports WeType (WeChat Input Method), Doubao Input Method / Desktop App, Tencent Chatterfly, Typeless, Wispr Flow, Windows Voice Typing (`Win + H`), and custom global-shortcut voice tools. Doubao and Chatterfly filter synthetic `SendInput` events, so Remote Buddy automatically drives them via a signed USB/IP virtual keyboard; all other tools use Windows `SendInput`.
- **Multi-remote concurrency & per-app button overrides**: Connect multiple remotes at the same time with per-device configurations (single click, double click, long press mapped to shortcuts, media keys, URLs, app launches, or text snippets; voice audio follows first-come occupancy). Each remote also supports foreground-app mapping overrides from installed desktop or Microsoft Store apps.
- **Light / Dark / System color modes**: Switch under **General → Appearance** and the UI updates immediately without restarting.
- **Bilingual UI (Simplified Chinese / English) with live switching**: Follows the Windows display language by default, or switch between **System Default**, **简体中文**, and **English** at any time on Step 1 of the Setup Wizard or under **General → Language** with instant updates across the interface.
- **Hardware details & live battery readout**: Displays Bluetooth address, VID / PID, HID version, hardware model, firmware/hardware revisions, audio format, and standard GATT battery level (returns to Not Read when disconnected).
- **Configurable action feedback HUD**: Disable all action toast notifications or hide only success notifications while still executing every action and recording diagnostics.
- **8-step Setup Wizard & driver helper**: Covers VB-CABLE readiness checks and guided installation, Bluetooth scanning/pairing, button testing, microphone level testing, voice tool setup, and live transcription verification.
- **100% local & privacy-first**: Never saves audio recordings or transcript history and contains zero telemetry or analytics SDKs (diagnostic logs stay local unless you explicitly copy and share them).

---

## Comparison with Similar Windows Bluetooth Remote Tools

These three open-source projects all bring Bluetooth TV remotes to Windows for shortcuts and voice input. Their main differences are integration focus and onboarding flow:

| Solution | Primary Focus |
| :--- | :--- |
| **Remote Buddy (this project)** | Built for everyday dictation and multi-remote setups. Each remote gets independent button mappings, and a guided wizard verifies ordinary buttons, mic audio, and real transcription in your chosen tool. |
| **[windows-remote-mic-app](https://github.com/ZSTDJan/windows-remote-mic-app)** | Built for Chinese IMEs and desktop automation, supporting Sogou, WeType, Doubao, and Chatterfly alongside mouse emulation and Quicker. |
| **[MoteDeck](https://github.com/HZDavy/MoteDeck)** | Built for remote button mapping and voice control, with OpenMexia integration for Mijia smart-home devices. |

Remote Buddy captures remote input via Windows Bluetooth and input APIs and dispatches the voice hotkey for your selected tool (USB/IP virtual keyboard for Doubao and Chatterfly; `SendInput` for other tools) while routing remote audio into VB-CABLE. For a deeper technical comparison of button capture, shortcut injection, and audio routing, see [Comparison of Windows Bluetooth Remote Voice Implementations](docs/remote-voice-implementations-comparison.md) (Chinese).

---

## Quick Start

1. **Download and extract everything**: Download `Remote_Buddy_Windows_*_x64.zip` from the [website downloads page](https://remote.zfdang.com/downloads/index.en.html#platform-windows) or [GitHub Releases](https://github.com/zfdang/remote-buddy-windows/releases/latest) (self-contained single-file portable build on .NET 10 LTS—no separate runtime install needed) and extract **all files** into a permanent folder (e.g., `D:\Tools\RemoteBuddy`). When launch-at-startup is enabled while running as Administrator, Remote Buddy registers a Windows Task Scheduler logon task so it starts elevated without UAC prompts; to prevent non-admin processes under the same account from replacing the executable, placing it in an administrator-controlled folder (such as `C:\Program Files\RemoteBuddy` copied with admin privileges) is recommended.
2. **Launch Remote Buddy**: Open `RemoteBuddy.App.exe` (if SmartScreen appears on first launch, choose **More info → Run anyway**).
   > 💡 **Why administrator privileges are recommended**:
   > - Allows the app to configure BthPort ETW to capture ordinary buttons on Chromecast G9N9N and Back / Volume+ / Volume- on Xiaomi RC003.
   > - Required when using Doubao or Tencent Chatterfly so Remote Buddy can prepare the USB/IP driver and activate the virtual keyboard on first dictation.
   > - Crosses Windows **UIPI** boundaries so shortcuts work reliably in elevated terminals or admin windows.
   > - Enables in-app VB-CABLE driver installation and Bluetooth adapter restarts during troubleshooting.
3. **Install VB-CABLE virtual microphone and reboot Windows**: On Step 2 of the Setup Wizard or under **Permissions & Drivers**, click **Install VB-CABLE** (downloads checksum-verified `VBCABLE_Driver_Pack46.zip` from the project mirror with VB-Audio fallback), choose `Install Driver` in the installer, and **restart your PC**.
   > If your PC speakers become silent after installing VB-CABLE, click the taskbar volume icon and switch the Windows default **playback output device** back from `CABLE Input` to your speakers or headphones.
4. **Pair in Windows and click Connect inside Remote Buddy**: Pair your remote in Windows Bluetooth Settings first (or scan in the wizard), then **click Connect on that device** in the wizard or on the **Devices** page to establish the ATVV voice service.
5. **Select microphone & verify transcription**: Try your voice tool's **Auto Detect** / automatic microphone option first, or manually pick `CABLE Output (VB-Audio Virtual Cable)`. Match the voice shortcut in both apps and dictate a test phrase in the verification step.

For troubleshooting (pairing issues, IME configuration, button capture details), see the **[Windows Installation & Usage Guide (FAQ)](https://remote.zfdang.com/faq_en.html#windows-guide)**.

---

## Supported Remotes & Windows Validation Scope

| Model | Ordinary Button Capture on Windows | Voice & Hardware Verification Status |
| :--- | :--- | :--- |
| **Google Chromecast Remote (G9N9N)** | Primarily relies on BthPort ETW decoding HID-over-GATT notifications; also accepts Raw Input / HID events with valid handles | ATVV (Smart Toggle hands-free default, 5-minute auto-stop configurable from General). Verified on Windows 11 for voice and ordinary buttons |
| **Xiaomi Bluetooth Remote 2 Pro (`RC003`)** | D-pad, OK, Home, etc. arrive via Raw Input keyboard events; ETW recovers Back, Volume+, and Volume- omitted by Windows Raw Input | ATVV (Hold-to-talk; firmware limits each session to ~60s). Verified on Windows 11 for voice and buttons including ETW-recovered keys |
| **Xiaomi Bluetooth Remote 2 (`RC001`)** | Shares the Xiaomi handler path; specific key reports pending independent validation | ATVV. Windows hardware acceptance pending |
| **Google TV Streamer Remote (`GY3LE`)** | Includes model detection and ETW/HID capture paths; full coverage pending independent validation | ATVV compatible. Windows hardware acceptance pending |
| **T1 Air-Mouse & Keyboard Voice Remote (`T1-Remote`)** | Includes `T1RemoteProtocol` decoder; rear QWERTY keyboard and air mouse pass through natively | ATVV (Tap-to-toggle hands-free). Windows hardware acceptance pending |

Multi-remote coexistence with one Xiaomi `RC003` and one Google `G9N9N` connected simultaneously has been verified on Windows 11: ordinary buttons follow each remote's independent mapping while the voice channel operates on a first-come occupancy rule. See [Windows Remote Input Implementation](docs/windows-remote-input.md) (Chinese) for detailed logs and troubleshooting order.

---

## Supported Input Methods & Voice Tools

> If your voice tool supports automatic microphone selection, try it first so your regular PC/headset microphone continues working with keyboard shortcuts. If remote audio isn't picked up in auto mode, manually choose **`CABLE Output (VB-Audio Virtual Cable)`**. Doubao and Chatterfly require running Remote Buddy as Administrator so the USB/IP virtual keyboard can be prepared and activated; other tools work with standard permissions for windows at the same privilege level.

| Tool | Recommended Trigger & Default Shortcut | Integration Notes |
| :--- | :--- | :--- |
| **WeType (WeChat Input Method)** | Hold Shortcut · Default `Ctrl + F5` | Enable global voice shortcut and hold-to-talk in WeType's Voice Input settings |
| **Doubao Input Method / Desktop App** | Hold Shortcut · Default Right Alt (`RAlt`) | Set global voice trigger to Hold/Continuous mode in Doubao and match left/right modifier keys exactly (see [Doubao Hotkeys Guide](docs/doubao-voice-hotkeys.md), Chinese) |
| **Tencent Chatterfly** | Hold Shortcut · Default `Ctrl + Shift + V` | Enable global voice shortcuts in Chatterfly (`Settings → Voice Settings`) with matching hotkey (`LCtrl + LShift + V`). Chatterfly ignores `SendInput`; run Remote Buddy as Administrator for USB/IP virtual keyboard delivery |
| **Typeless** | Click Shortcut to Toggle · Preset `Ctrl + Alt + V` | Match Typeless's dictation shortcut to Remote Buddy |
| **Wispr Flow** | Hold Shortcut · Default `Ctrl + Win` | Configure shortcut and microphone in Flow (`Settings → General → Microphone`), then verify in the wizard |
| **Windows Voice Typing** | Click Shortcut to Toggle · `Win + H` | Built into Windows 10/11 (no third-party app required); set Windows default input device to `CABLE Output` when dictating with the remote |
| **Other Voice Tools** | Custom Shortcut | Works with any voice tool supporting global hotkeys—set trigger mode and shortcut, then verify transcription in the wizard |

Button mappings also support **per-application overrides**: choose an installed desktop or Microsoft Store app (or browse for an `.exe`) in the **App Scope** bar to assign app-specific single-click, double-click, and long-press actions while leaving other apps on Global mappings.

Under **Custom → Temporary Voice Shortcut**, you can bind a button or gesture to temporarily toggle an alternate voice shortcut (one press enables it, another press restores the default, waiting if dictation is currently active while keeping the current trigger mode).

Single-click on D-pad (`↑` / `↓` / `←` / `→`) and **OK** (`Space` / `VK 0x20`) for non-native-keyboard remotes (such as Chromecast `G9N9N` / `GY3LE`) can be set to **Direct Key Passthrough**—sending key-down immediately on press and key-up on release with Windows key-repeat conversion (double-click and long-press gestures are locked while passthrough is active). See [Input & Hotkey Specification](docs/input-and-hotkeys.md) (Chinese) for details.

---

## Architecture & Tech Stack

```text
Ordinary buttons → Raw Input / Direct HID or BthPort ETW → Routed by Bluetooth address → Single / Double / Long-press actions (SendInput)
Voice button     → BLE GATT ATVV control notifications   → Voice session lock          → SendInput or USB/IP virtual keyboard (Doubao / Chatterfly)
Microphone audio → ATVV audio notifications              → Pure C# IMA ADPCM decoder   → WASAPI Render → VB-CABLE Virtual Mic → Input tool
```

| Layer | Implementation |
| :--- | :--- |
| **Runtime & Language** | **.NET 10 LTS** (C# 13) |
| **Desktop UI** | **WPF** + [WPF-UI](https://github.com/lepoco/wpfui), distributed as a self-contained single-file portable `.zip` |
| **Bluetooth** | Native Windows 10/11 WinRT BLE API (`Windows.Devices.Bluetooth`) |
| **Audio Decoding & Output** | Pure C# IMA ADPCM decoder (with `AUDIO_SYNC` alignment) + [NAudio](https://github.com/naudio/NAudio) WASAPI Render stream |
| **Virtual Microphone** | [VB-CABLE](https://vb-audio.com/Cable/) (WHQL-signed virtual audio cable; downloaded and checksum-verified on demand—not redistributed) |
| **Input Capture & Injection** | Win32 `RegisterRawInputDevices` / `SendInput` (40-byte x64 aligned), BthPort ETW Event 402, plus `HIDMaestro` / `usbip-win2` USB/IP virtual keyboard for Doubao and Chatterfly |

---

## Documentation (`docs/`, Chinese)

- [Windows Remote Input Implementation](docs/windows-remote-input.md) · Compares Xiaomi RC003 and Chromecast G9N9N ordinary keys, voice signaling, device binding, and multi-remote concurrency
- [G9N9N Compatibility & Diagnostic Logs](docs/g9n9n-compatibility.md) · Report formats and which local log lines to inspect when ordinary buttons fail
- Both local runtime logs and **Copy Diagnostics** retain device/software versions, remote button/HID/ATT reports, shortcuts, stack traces, paths, and error context, while excluding audio waveforms, transcripts, typed text, and clipboard contents at collection time.
- [Windows BLE Input Layers](docs/windows-ble-input-layers.md) · Signal visibility across BthPort ETW, user-mode HID-over-GATT, WinRT GATT, and Raw Input
- [Frida / Frida Gadget Driver-Level Tap Design](docs/frida-gadget-hid-tap-design.md) · Alternative `WUDFHost.exe` HID-over-GATT hook design and maintenance tradeoffs
- [Doubao Voice Hotkeys & USB/IP Virtual Keyboard](docs/doubao-voice-hotkeys.md) · Explains `LLKHF_INJECTED` filtering, USB/IP keyboard path, and acceptance checks
- [Virtual Audio & Driver Integration](docs/virtual-audio-and-driver.md) · Windows DSE constraints, VB-CABLE detection states, and WASAPI streaming design
- [Input Listening & Hotkey Injection Spec](docs/input-and-hotkeys.md) · Raw Input vs. remapping boundaries, Pre-roll / Drain timing guarantees, and UIPI notes
- [Xiaomi RC003 Buttons & Windows Reports](docs/xiaomi-rc003-buttons.md) · Raw Input key codes, ETW-recovered keys, and default mappings
- [G9N9N Buttons & Windows Reports](docs/g9n9n-buttons.md) · HID indices, Consumer Usages, Smart Toggle behavior, and default mappings
- [ATVV Protocol Reference](docs/device-protocols.md) · [Software Architecture](docs/architecture.md)

---

## Dependencies, References & Acknowledgements

### Dependencies & Runtime Components

| Component | Version | License | Role & Distribution |
| :--- | :--- | :--- | :--- |
| **[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet)** | `8.4.0` | MIT | MVVM source generators and command infrastructure |
| **[WPF-UI](https://github.com/lepoco/wpfui)** | `4.0.3` | MIT | Fluent-styled WPF controls and theming |
| **[NAudio](https://github.com/naudio/NAudio)** (`NAudio.Wasapi` / `NAudio.Core`) | `22.0.0` / `2.2.1` | MIT | WASAPI virtual audio enumeration, auditing, and low-latency streaming |
| **[HIDMaestro](https://github.com/hifihedgehog/HIDMaestro/releases/tag/v2.3.0)** | `2.3.0` | MIT | Automatically downloaded and SHA-256 verified at build time to expose a hardware-level USB/IP virtual keyboard |
| **[usbip-win2](https://github.com/vadimgrn/usbip-win2/releases/tag/v.0.9.8.1)** | `0.9.8.1` | BSD-2-Clause | Microsoft-signed Windows USB/IP host controller driver paired with HIDMaestro |
| **[VB-CABLE Virtual Audio Device](https://vb-audio.com/Cable/)** | Pack 46 | Donationware (VB-Audio Software) | WHQL-certified virtual audio driver; **not bundled or redistributed** in this repo or release archives—installed separately by the user under VB-Audio's license |

Full third-party copyright notices, license texts, and source archive links are listed in **[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)**.

### References & Acknowledgements

This Windows port draws on lessons and designs from:

1. **[remote-buddy (macOS)](https://github.com/zfdang/remote-buddy)**: The original macOS project defining the ATVV state machine, anti-clipping audio buffering, guided onboarding, and product UI;
2. **[MoteDeck](https://github.com/HZDavy/MoteDeck)**: Inspired exploration of Windows Bluetooth remote system interaction and button remapping;
3. **[windows-remote-mic-app](https://github.com/BenjmSek/windows-remote-mic-app)**: Valuable reference for Windows BthPort ETW Event 402 capture, HID GATT analysis, and Doubao hotkey injection.

---

## Building & Testing from Source

Development requires **Windows 10 / 11** and **.NET 10 SDK `10.0.404`** as pinned in `global.json` (building `RemoteBuddy.Platform.Windows` automatically downloads and SHA-256 verifies `HIDMaestro-v2.3.0.zip`):

```powershell
# Restore, build, and run all unit tests
dotnet test RemoteBuddy.sln -c Release

# Or use the helper scripts
.\scripts\build.ps1
.\scripts\test.ps1
```

Update checks compare the official website manifest and the latest public GitHub Release for this repository, selecting whichever is newer. Release workflows publish a portable `.zip` via `dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true` alongside a matching `_source.zip` (covering app source, HIDMaestro SDK, and `usbip-win2` driver submodules) and a manifest recording commit, source, and binary SHA-256 digests.

---

When upgrading the .NET SDK, if the Windows Desktop runtime version changes, add the corresponding upstream WPF `THIRD-PARTY-NOTICES.TXT` under `licenses/dotnet-wpf/<runtime-version>/` and update `THIRD_PARTY_NOTICES.md`.

To lock future release tags and assets, maintainers can enable **Enable release immutability** in GitHub repository **Settings → General → Releases** ([GitHub documentation](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/establish-provenance-and-integrity/prevent-release-changes)).

## License

Licensed under **[GPL-3.0-only](LICENSE)**.
