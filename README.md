<p align="center">
  <img src="docs/images/aeris-logo.png" width="96" height="96" alt="Aeris" />
</p>

<h1 align="center">Aeris</h1>

<p align="center">
  Native Apple AirPods companion for Windows 11 with hardware listening-mode control,<br/>
  1% battery telemetry, and Liquid Glass visuals — without disabling UEFI Secure Boot.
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
  <a href="#interface">Interface</a> &middot;
  <a href="#features">Features</a> &middot;
  <a href="#supported-models">Supported Models</a> &middot;
  <a href="#security-and-recovery">Security</a> &middot;
  <a href="#architecture">Architecture</a> &middot;
  <a href="#building-from-source">Build</a>
</p>

<p align="center">
  <img src="docs/images/hero-showcase.png" width="100%" alt="Aeris Liquid Glass interface showing Light mode, Dark mode AirPods Pro, and AirPods Max" />
</p>

---

## Interface

<p align="center">
  <img src="docs/images/equalizer-showcase.png" width="100%" alt="Native iOS 27 3-band hardware Equalizer in neutral and custom curve states" />
  <br />
  <sub><strong>Hardware 3-Band Equalizer (AACP 0x63)</strong> &mdash; real-time cubic spline curve with live Now Playing audition controls, written directly into AirPods memory and synchronized across devices.</sub>
</p>

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/images/welcome-showcase.png" width="100%" alt="First-run welcome walkthrough and interactive noise control preview" />
      <br />
      <sub><strong>First-Run Welcome Walkthrough</strong> &mdash; live theme/language picker and interactive listening-mode physics preview.</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/images/settings-popup.png" width="100%" alt="In-window Settings view and instant connection pop-up card" />
      <br />
      <sub><strong>Settings &amp; Connection Pop-up</strong> &mdash; grouped Liquid Glass preferences, service diagnostics, and instant connect card.</sub>
    </td>
  </tr>
</table>

---

## Features

| Area | Details |
| :--- | :--- |
| **Hardware Listening Modes** | Direct switching between Off, Transparency, Adaptive Audio, and Active Noise Cancellation over Apple's Accessory Protocol (`PSM 0x1001`) with two-way stem press synchronization. |
| **Hardware Custom Equalizer** | Native iOS 27 3-band hardware equalizer (`0x63`, Recommended / Custom, Low / Mid / High 0–100) written directly to AirPods memory — no software DSP or Equalizer APO, synced automatically with iPhone/iPad/Mac. |
| **1% Battery Telemetry** | Individual battery rings for Left, Right, and Charging Case (with last-known case timestamp fallback), plus a single-ring layout for AirPods Max. |
| **Smart Audio Controls** | Conversation Awareness, Personalized Volume, and Automatic Ear Detection (auto-pause on remove, auto-resume on insert). |
| **Liquid Glass Interface** | Native Windows 11 Desktop Acrylic (`DWMSBT_TRANSIENTWINDOW`), 60–240 Hz damped harmonic spring physics (`CompositionTarget.Rendering`), Light and Dark themes, and `Reduce Motion` support. |
| **Onboarding & Native Setup** | Animated first-run welcome walkthrough and a custom single-file Liquid Glass WPF installer/uninstaller (`Aeris-Setup.exe`). |
| **System Integration** | System tray status icon, instant connection pop-up, per-device Core Audio volume control, Russian/English localization, and global hotkeys. |

---

## Supported Models

| Model | Battery Rings | Noise Control | Adaptive Audio & Conversation Awareness |
| :--- | :---: | :---: | :---: |
| AirPods (1st / 2nd / 3rd / 4th Gen) | L / R / Case | — | — |
| AirPods 4 (Active Noise Cancellation) | L / R / Case | Yes | Yes |
| AirPods Pro (1st Gen) | L / R / Case | Yes | — |
| AirPods Pro (2nd Gen, Lightning & USB-C) | L / R / Case | Yes | Yes |
| AirPods Pro (3rd Gen) | L / R / Case | Yes | Yes |
| AirPods Max (Lightning & USB-C) | Single | Yes | — |

---

## Security and Recovery

Aeris builds on the Bluetooth service architecture from [WPods v0.4.5](https://github.com/FPNDev/wpods), combining Microsoft's built-in `WinUSB` driver, the signed `usbip-win2 0.9.8.1` component, and an HCI/L2CAP multiplexer for the AAP control channel (`PSM 0x1001`).

- **UEFI Secure Boot remains enabled.** Test Signing Mode is never turned on and no unsigned kernel drivers are installed.
- **Native Bluetooth stack preserved.** Mice, keyboards, speakers, controllers, and other peripherals continue operating normally through Windows Bluetooth.
- **Automatic driver backup.** Before switching the adapter to `WinUSB`, the original driver configuration is saved to `%ProgramData%\Aeris\original-adapter.json`.
- **3-failure Safety Guard.** If the service fails 3 times within 10 minutes, it automatically restores the native Windows Bluetooth driver.
- **Clean rollback and recovery.** Failed installations roll back automatically, standard Windows uninstallation restores the original driver, and a standalone **Restore Bluetooth Driver (Aeris)** utility (`Aeris.Recovery.exe`) is installed in the Start Menu.

---

## Installation

1. Download **`Aeris-Setup.exe`** from the [latest GitHub release](https://github.com/Fuilex/Aeris/releases/latest).
2. Run the installer and approve the UAC prompt.
3. Review the Bluetooth adapter configuration summary and confirm consent.
4. On first-time installation of `usbip-win2 0.9.8.1`, restart Windows when prompted.
5. Launch **Aeris** from the Start Menu or desktop to complete the quick welcome walkthrough.

---

## Shortcuts and Launch Flags

### Global Hotkeys

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + Alt + N` | Cycle listening mode |
| `Ctrl + Alt + M` | Toggle AirPods audio mute |
| `Ctrl + Alt + C` | Connect / open Bluetooth settings |

### CLI Flags (`Aeris.exe`)

| Flag | Behavior |
| :--- | :--- |
| `--minimized` | Start directly in the system tray (used by Windows autostart). |
| `--welcome` | Open the first-run welcome walkthrough. |
| `--demo` | Run with simulated AirPods hardware presets for UI testing. |

---

## Architecture

| Component | Path | Responsibility |
| :--- | :--- | :--- |
| **Aeris.App** | `src/Aeris.App` | Native WPF desktop UI, Liquid Glass design system, 60–240 Hz spring engine, onboarding window, tray icon, and connection pop-up. |
| **Aeris.Setup** | `src/Aeris.Setup` | Single-file Liquid Glass WPF installer and uninstaller with embedded payload, SHA-256 verification of `usbip-win2`, and rollback handling. |
| **Aeris.Service** | `src/Aeris.Service` | `LocalSystem` Windows service (`AerisService`): `WinUSB` + `usbip-win2 0.9.8.1` (`--receive-mode low-latency`), HCI/L2CAP `PSM 0x1001` proxy, power management, and Safety Guard. |
| **Aeris.Recovery** | `src/Aeris.Recovery` | Standalone elevated utility to stop `AerisService` and immediately restore the original Windows Bluetooth driver. |
| **Aeris.Windows** | `src/Aeris.Windows` | Named-pipe IPC (`\\.\pipe\Aeris.Service`, `\\.\pipe\Aeris.Aap`) with SCM PID verification, Core Audio volume control, passive BLE Continuity scanning, and media ear-detection control. |
| **Aeris.Core** | `src/Aeris.Core` | AACP/AAP packet builder and parser (`0x04`, `0x06`, `0x08`, `0x09`, `0x0F`, `0x1D`, `0x4D`), listening-mode confirmation coordinator, and 11-model capability catalog. |

---

## Building from Source

### Prerequisites

- Windows 11 x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (builds both `net8.0` and `net10.0` targets)

### Build Installer

```powershell
.\build.ps1
```

Outputs:
- `dist\Aeris-Setup.exe` — self-contained single-file installer.
- `.build\stage\app\Aeris.exe` — staged application binary.

### Run Tests

```powershell
dotnet test tests\Aeris.Core.Tests\Aeris.Core.Tests.csproj -c Release
```

---

## License

Aeris is licensed under the **GNU General Public License v3.0**. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for details.

Aeris is an independent open-source project and is not affiliated with or endorsed by Apple Inc. AirPods is a trademark of Apple Inc.
