<p align="center">
  <img src="docs/images/aeris-logo.png" width="96" height="96" alt="Aeris" />
</p>

<h1 align="center">Aeris</h1>

<p align="center">
  AirPods manager for Windows 11 with hardware noise control, custom EQ,<br/>
  Conversation Awareness ducking, multi-device switching, and 1% battery readings.<br/>
  Works with UEFI Secure Boot enabled.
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
  <a href="#demo">Demo</a> &middot;
  <a href="#screenshots">Screenshots</a> &middot;
  <a href="#features">Features</a> &middot;
  <a href="#supported-models">Models</a> &middot;
  <a href="#how-the-bluetooth-service-works">Security</a> &middot;
  <a href="#building">Build</a>
</p>

<p align="center">
  <img src="docs/images/hero-showcase.png" width="100%" alt="Aeris main window in light and dark themes" />
</p>

## Highlights

- **Hardware Noise Control & iOS 27 Equalizer**: Off (`0x34`), Transparency, Adaptive Audio, Active Noise Cancellation, and 3-band hardware EQ (`0x63`) written directly to AirPods memory over Apple's Accessory Protocol (`PSM 0x1001`) — no Equalizer APO, no Test Signing Mode, UEFI Secure Boot stays on.
- **Conversation Awareness & Ear Detection**: automatic Windows media ducking, pause, or mute when you start speaking (`0x4B`), plus configurable auto-pause (`Both Buds Out` / `Any Bud Out`) and auto-resume.
- **Microphone Pipeline, Scenarios & Multi-Device Switching**: mic routing (`0x01`), DSP & pre-call microphone tools, Hold-to-Talk Quick Transparency hotkey, per-app audio sessions and automatic listening-mode rules, and one-click switching between paired AirPods or pulling them back from a nearby iPhone/iPad.
- **1% Battery Readings & Apple Controls**: true 1% AACP battery rings, Press Speed (`0x17`), Press & Hold Duration (`0x18`) & cycle selection (`0x1A`), Tone Volume (`0x1F`), Hearing Assistance, AirPods Pro 3 heart-rate readout, and Find My Play Sound (L/R/Both).
- **Direct3D 11 Liquid Glass, macOS Window Style & 60–240 Hz Motion**: HLSL SM5.0 Liquid Glass surfaces, optional **macOS Tahoe window style** (22 DIP rounded corners, traffic light controls, and spring open/close animations), toggleable Background Blur, iOS 26 progressive scroll-edge blur, primary Blue & adaptive White accents + custom HSV color palette, 60–240 Hz AirPods Pro case open/reveal animations, tray mini-player, and `aeris-cli`.

## Demo

<p align="center">
  <img src="docs/images/aeris-showcase.webp" width="460" alt="Aeris 3.0 animated showcase: studio installer, welcome tour, listening modes, GPU waves, spring volume slider, hardware EQ, themes, tray menu, and connection popups" />
  <br />
  <sub>Live capture of Aeris 3.0: studio installer, AirPods Pro case open/reveal welcome tour, listening mode GPU animations, smooth spring volume control, hardware iOS 27 equalizer with Liquid Glass handles, theme switching, system tray menu, and connection popups.</sub>
</p>

## Screenshots

<table>
  <tr>
    <td width="64%" align="center">
      <img src="docs/images/desktop-macos-showcase.png" width="100%" alt="Aeris macOS Window Style on Windows 11 desktop" />
      <br />
      <sub>Live capture on a macOS Tahoe themed Windows 11 desktop with 22 DIP rounded corners and traffic light controls.</sub>
    </td>
    <td width="36%" align="center">
      <img src="docs/images/desktop-macos-closeup.png" width="100%" alt="Aeris macOS Window Style close-up" />
      <br />
      <sub>Close-up of macOS Tahoe Liquid Glass frame, traffic lights, and adaptive White accent.</sub>
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/images/settings-v3-showcase.png" width="100%" alt="Aeris 3.0 Settings, Microphone DSP Pipeline, and Adaptive White Accent Palette" />
  <br />
  <sub>Conversation Awareness & hardware controls (left), Microphone & DSP pipeline tools (center), and Adaptive White accent with custom HSV palette & iOS 26 progressive scroll-edge blur (right).</sub>
</p>

<p align="center">
  <img src="docs/images/equalizer-showcase.png" width="100%" alt="Hardware 3-band equalizer" />
  <br />
  <sub>Hardware 3-band equalizer (AACP 0x63) with live WASAPI spectrum analyzer, presets, Liquid Glass grab handles, and media controls. Settings are stored directly on the AirPods.</sub>
</p>

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/welcome-showcase.png" width="100%" alt="Welcome screen" />
      <br />
      <sub>Redesigned first-run setup with AirPods Pro case open/reveal animation, interactive listening mode preview, and live theme/style gallery.</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/settings-popup.png" width="100%" alt="Settings and connection popup" />
      <br />
      <sub>Style gallery (Obsidian default, Liquid Glass Clear/Tinted, and 4 aura themes) alongside unified Liquid Glass connection and device-switch popups.</sub>
    </td>
  </tr>
</table>

## Features

- **Hardware listening modes**: switch between Off (`0x34`), Transparency, Adaptive Audio, and Active Noise Cancellation over Apple's Accessory Protocol (`PSM 0x1001`). Stem presses sync back to the UI with mode-specific GPU acoustic animations.
- **Hardware custom equalizer & presets**: iOS 27 3-band EQ (`0x63`, Low/Mid/High 0–100, Recommended or Custom) written directly to AirPods memory with built-in and custom presets, stereo L/R balance, a live WASAPI spectrum analyzer, and spring-animated Liquid Glass grab handles. No Equalizer APO or software DSP required, and settings carry over to iPhone/iPad/Mac.
- **Conversation Awareness & ear detection**: live Conversation Awareness (`0x4B`) with configurable Windows media actions (duck all media to a custom level, pause, or mute), plus Automatic Ear Detection with selectable auto-pause trigger (`Both Buds Out` or `Any Bud Out`) and auto-resume on insert.
- **Daily scenarios, profiles & automation**:
  - **Hold-to-Talk Quick Transparency** global hotkey to momentarily drop into Transparency while holding a key.
  - **Per-app audio sessions & automatic rules**: bind listening modes or profiles to running applications and fullscreen state.
  - **Multi-device pair switching**: switch between paired AirPods sets directly from the app or tray menu, and pull AirPods from a nearby iPhone/iPad back to Windows with one click.
- **Full iPhone AirPods controls**: Personalized Volume, Noise Cancellation with One AirPod (`0x1B`), Adaptive Audio noise level (`0x2E`), Microphone routing (`0x01`), System Tone Volume (`0x1F`), Press Speed (`0x17`), Press & Hold Duration (`0x18`), Press & Hold cycle customization (`0x1A`), hardware device renaming (`0x1A`), Hearing Assistance controls, AirPods Pro 3 heart-rate telemetry, and Find My Play Sound (Left, Right, or Both earbuds via WASAPI).
- **1% battery readings & battery intelligence**: per-earbud and case iOS 26 battery rings with a 12-o'clock charging bolt cutout, true 1% AACP persistence (never overwritten by coarse BLE/HFP steps), case lid status, battery session history, and a single ring for AirPods Max.
- **Liquid Glass, themes & 60–240 Hz motion**: Direct3D 11 + HLSL SM5.0 Liquid Glass surfaces, Obsidian default, Liquid Glass (`Clear` and `Tinted` modes with adjustable transparency), 4 animated aura styles (Sapphire, Ocean, Midnight, Rose), Light/Dark/System themes, accent colors, native `DwmFlush()` VSync case animations, and toggleable 60–240 Hz smooth scrolling.
- **Tray menu, popups & CLI**: unified Liquid Glass tray menu with an embedded media mini-player, bottom-right connection and device-switch popups, standalone `Aeris.Cli` (`aeris-cli`) for scripting over local named pipes, built-in GitHub update check, Russian and English UI, and a unified single-file Studio installer (`Aeris-Setup.exe`).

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
| `Ctrl + Alt + N` *(editable in Settings)* | Cycle listening mode |
| `Ctrl + Alt + M` | Mute / unmute AirPods |
| `Ctrl + Alt + C` | Connect / open Bluetooth settings |

| Flag (`Aeris.exe`) | Effect |
| :--- | :--- |
| `--minimized` | Start in the system tray (used for autostart) |
| `--welcome` | Reopen the first-run setup window |
| `--demo` | Launch with simulated AirPods data |
| `--glass-debug` | Open the Direct3D 11 Liquid Glass refraction diagnostic window |

## Project Layout

- `src/Aeris.App`: WPF desktop UI, D3D11 Liquid Glass renderer, themes, tray menu with mini-player, popups, and onboarding window.
- `src/Aeris.Setup`: single-file WPF Studio installer and uninstaller with embedded payload and rollback.
- `src/Aeris.Service`: `AerisService` (`LocalSystem`) handling `WinUSB`, `usbip-win2 0.9.8.1`, HCI/L2CAP `PSM 0x1001`, power events, and the safety guard.
- `src/Aeris.Recovery`: standalone recovery executable to stop the service and restore the original Bluetooth driver.
- `src/Aeris.Audio`: WASAPI spectrum analyzer, per-app media ducking/session control, stereo balance, and Find My tone playback.
- `src/Aeris.Windows`: named-pipe IPC (`\\.\pipe\Aeris.Service`, `\\.\pipe\Aeris.Aap`), Core Audio volume control, BLE Continuity scanning, rules/profiles, and ear-detection media control.
- `src/Aeris.Core`: AACP/AAP packet builder and parser (`0x04`, `0x06`, `0x08`, `0x09`, `0x0F`, `0x17`, `0x18`, `0x1A`, `0x1D`, `0x1F`, `0x29`, `0x34`, `0x4B`, `0x4D`, `0x63`) and model capability definitions.
- `src/Aeris.Cli`: command-line client (`aeris-cli`) for scripting listening modes, battery status, and EQ presets over local IPC.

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
