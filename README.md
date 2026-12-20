<p align="center">
  <img src="docs/images/aeris-logo.png" width="96" height="96" alt="Aeris" />
</p>

<h1 align="center">Aeris</h1>

<p align="center">
  AirPods manager for Windows 11 with hardware noise control, custom EQ,<br/>
  and 1% battery readings. Works with UEFI Secure Boot enabled.
</p>

<p align="center">
  <a href="https://github.com/Fuilex/Aeris/releases/latest">
    <img src="https://img.shields.io/github/v/release/Fuilex/Aeris?style=flat-square&color=0A84FF&label=Release" alt="Latest Release" />
  </a>
  <a href="https://github.com/Fuilex/Aeris/actions/workflows/build.yml">
    <img src="https://img.shields.io/github/actions/workflow/status/Fuilex/Aeris/build.yml?style=flat-square&label=Build" alt="Build Status" />
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%2011%20x64-24292F?style=flat-square" alt="Platform" />
  <img src="https://img.shields.io/badge/Secure%20Boot-Enabled-1F883D?style=flat-square" alt="Secure Boot Enabled" />
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-GPL--3.0-24292F?style=flat-square" alt="License GPL-3.0" />
  </a>
</p>

<p align="center">
  <a href="https://github.com/Fuilex/Aeris/releases/latest">Download</a> &middot;
  <a href="#screenshots">Screenshots</a> &middot;
  <a href="#features">Features</a> &middot;
  <a href="#supported-models">Models</a> &middot;
  <a href="#how-the-bluetooth-service-works">Security</a> &middot;
  <a href="#building">Build</a>
</p>

<p align="center">
  <img src="docs/images/hero-showcase.png" width="100%" alt="Aeris main window in light and dark themes" />
</p>

## Screenshots

<p align="center">
  <img src="docs/images/equalizer-showcase.png" width="100%" alt="Hardware 3-band equalizer" />
  <br />
  <sub>Hardware 3-band equalizer (AACP 0x63) with live media playback controls. Settings are stored directly on the AirPods.</sub>
</p>

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/welcome-showcase.png" width="100%" alt="Welcome screen" />
      <br />
      <sub>First-run setup with theme, language, and listening mode preview.</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/settings-popup.png" width="100%" alt="Settings and connection popup" />
      <br />
      <sub>Style gallery (Obsidian default + 5 themes) and connection popups.</sub>
    </td>
  </tr>
</table>

## Features

- **Hardware listening modes**: switch between Off, Transparency, Adaptive Audio, and Active Noise Cancellation over Apple's Accessory Protocol (`PSM 0x1001`). Changes made on the stem sync back to the app.
- **Hardware custom equalizer**: iOS 27 3-band EQ (`0x63`, Low/Mid/High 0-100, Recommended or Custom) written directly to AirPods memory. No Equalizer APO or software DSP required, and settings carry over to iPhone/iPad/Mac.
- **1% battery levels**: per-earbud and case battery rings (with last-known case timestamp), plus a single ring for AirPods Max.
- **Audio toggles**: Conversation Awareness, Personalized Volume, and automatic ear detection (auto-pause on remove, auto-resume on insert).
- **Custom themes and backgrounds**: dedicated Style gallery with Light/Dark/System themes, 6 background presets (Obsidian by default, Glass, Sapphire, Ocean, Midnight, Rose), animated aura toggle, accent colors, and optional Windows 11 Acrylic transparency.
- **Tray and notifications**: custom Acrylic tray context menu, bottom-right connection popup, and a prompt to switch AirPods to your PC when they are active on another device nearby.
- **System integration**: per-device Core Audio volume slider, Russian and English UI, global hotkeys, and a single-file installer (`Aeris-Setup.exe`).

## Supported Models

| Model | Battery | Noise Control | Adaptive & Conversation Awareness |
| :--- | :---: | :---: | :---: |
| AirPods (1st / 2nd / 3rd / 4th Gen) | L / R / Case | - | - |
| AirPods 4 (ANC) | L / R / Case | Yes | Yes |
| AirPods Pro (1st Gen) | L / R / Case | Yes | - |
| AirPods Pro (2nd Gen, Lightning & USB-C) | L / R / Case | Yes | Yes |
| AirPods Pro (3rd Gen) | L / R / Case | Yes | Yes |
| AirPods Max (Lightning & USB-C) | Single | Yes | - |

## How the Bluetooth Service Works

Aeris uses the service architecture from [WPods v0.4.5](https://github.com/FPNDev/wpods): Microsoft's built-in `WinUSB` driver, the signed `usbip-win2 0.9.8.1` driver, and an HCI/L2CAP multiplexer for the AAP control channel (`PSM 0x1001`).

- UEFI Secure Boot stays on. Test Signing Mode is never enabled and no unsigned drivers are installed.
- Other Bluetooth devices (mice, keyboards, controllers, speakers) keep working through the normal Windows Bluetooth stack.
- Before switching the adapter to `WinUSB`, the installer backs up your original driver info to `%ProgramData%\Aeris\original-adapter.json`.
- If `AerisService` crashes 3 times within 10 minutes, the safety guard restores the original Windows Bluetooth driver automatically.
- Uninstalling Aeris restores the original driver. A standalone recovery tool (`Aeris.Recovery.exe`) is also added to the Start Menu as **Restore Bluetooth Driver (Aeris)**.

## Install

1. Download `Aeris-Setup.exe` from the [latest release](https://github.com/Fuilex/Aeris/releases/latest).
2. Run it and accept the UAC prompt.
3. Confirm the Bluetooth adapter setup.
4. Reboot if asked (needed once when installing `usbip-win2 0.9.8.1`).
5. Open Aeris from the Start Menu or desktop.

## Hotkeys & CLI Flags

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + Alt + N` | Cycle listening mode |
| `Ctrl + Alt + M` | Mute / unmute AirPods |
| `Ctrl + Alt + C` | Connect / open Bluetooth settings |

| Flag (`Aeris.exe`) | Effect |
| :--- | :--- |
| `--minimized` | Start in the system tray (used for autostart) |
| `--welcome` | Reopen the first-run setup window |
| `--demo` | Launch with simulated AirPods data |

## Project Layout

- `src/Aeris.App`: WPF desktop UI, themes, tray menu, popups, and onboarding window.
- `src/Aeris.Setup`: single-file WPF installer and uninstaller with embedded payload and rollback.
- `src/Aeris.Service`: `AerisService` (`LocalSystem`) handling `WinUSB`, `usbip-win2 0.9.8.1`, HCI/L2CAP `PSM 0x1001`, power events, and the safety guard.
- `src/Aeris.Recovery`: standalone recovery executable to stop the service and restore the original Bluetooth driver.
- `src/Aeris.Windows`: named-pipe IPC (`\\.\pipe\Aeris.Service`, `\\.\pipe\Aeris.Aap`), Core Audio volume control, BLE Continuity scanning, and ear-detection media control.
- `src/Aeris.Core`: AACP/AAP packet builder and parser (`0x04`, `0x06`, `0x08`, `0x09`, `0x0F`, `0x1D`, `0x29`, `0x4D`, `0x63`) and model capability definitions.

## Building

Requires Windows 11 x64 and the [.NET 10 SDK](https://dotnet.microsoft.com/download) (builds both `net8.0` and `net10.0` projects).

```powershell
.\build.ps1
```

This runs the unit tests and produces `dist\Aeris-Setup.exe` along with the staged app in `.build\stage\app\Aeris.exe`.

To run tests directly:

```powershell
dotnet test tests\Aeris.Core.Tests\Aeris.Core.Tests.csproj -c Release
```

## License

Licensed under **GPL-3.0**. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Aeris is an independent open-source project and is not affiliated with Apple Inc. AirPods is a trademark of Apple Inc.
