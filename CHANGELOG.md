# Changelog

All notable changes to **Aeris** are documented in this file.

## [2.2.0] - 2026-12-19

### Added
- **Animated First-Run Welcome Window (`WelcomeWindow`)**: 4-step Liquid Glass onboarding flow with 60–240 Hz damped harmonic spring transitions, floating ambient glass orbs, live RU/EN & Light/Dark selectors, interactive `ListeningModeBar` physics preview, staggered feature cards, and quick autostart preferences. Replayable anytime from Settings or via `--welcome`.
- **Native Liquid Glass WPF Installer (`Aeris.Setup`)**: Custom single-file self-extracting installer & uninstaller (`dist\Aeris-Setup.exe`) matching Aeris's Windows 11 Desktop Acrylic aesthetic with animated welcome screen, explicit Bluetooth safety consent toggle, live spring progress bar & step checklist, SHA-256 verification of signed `usbip-win2 0.9.8.1`, automatic rollback on failure, and clean non-elevated launch after setup.
- **Redesigned App Icon (`Aeris.ico` & `Aeris.png`)**: Supersampled 1024×1024 macOS Tahoe / Liquid Glass squircle icon with sapphire-to-indigo glass gradient, overhead specular sheen, and sculpted twin AirPods Pro silhouette across 7 ICO resolutions (16–256 px).

### Changed
- Updated `build.ps1` pipeline to package compressed setup payload and compile single-file `dist\Aeris-Setup.exe` directly via `Aeris.Setup`.
- Upgraded project README and repository documentation for GitHub release.

## [2.1.0] - 2026-12-19

### Changed
- Refined MainWindow Liquid Glass Acrylic translucency, studio hero artwork framing, battery rings, and listening mode pill styling.

## [2.0.0] - 2026-12-19

### Added
- Full hardware AirPods control via `AerisService` (WinUSB + signed `usbip-win2 0.9.8.1` + HCI/L2CAP `PSM 0x1001` proxy) without disabling UEFI Secure Boot or enabling Test Signing Mode.
- Standalone `Aeris.Recovery.exe` utility and 3-failure Bluetooth Guard.
- Full AACP/AAP protocol support (`0x04`, `0x06`, `0x08`, `0x09`, `0x0F`, `0x1D`, `0x4D`) and 34 unit tests.
