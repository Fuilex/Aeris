# Changelog

## [2.3.0] - 2026-12-20

### Added
- Native hardware 3-band Custom Equalizer (iOS 27 AACP `0x63` + `0x29` enable frame) over `AerisService` L2CAP `PSM 0x1001`. Reads and writes Low/Mid/High (0-100) and Recommended/Custom directly to AirPods memory.
- Dedicated Style page in Settings with 5 background presets, animated background toggle, accent colors, and theme switcher.
- Custom Acrylic context menu for the system tray icon.
- Bottom-right prompt offering to switch AirPods to this PC when they are worn while connected to another device.
- Unit tests for `0x29` enable framing, `0x63` packet encoding/decoding, clamping, and model/firmware checks.

### Fixed
- Fixed an issue where periodic Bluetooth polling caused AirPods connected to an iPhone to briefly connect and drop back.
- Fixed UI lag caused by per-frame background rendering and heavy `DropShadowEffect` passes.
- Fixed tray icon click behavior when launching from the Windows 11 overflow flyout.
- Replaced the app icon with the new Aeris-Wave icon across `Aeris.exe` and `Aeris-Setup.exe`.

## [2.2.0] - 2026-12-19

### Added
- First-run welcome window (`WelcomeWindow`) with language/theme selection and quick autostart toggles.
- Single-file WPF installer and uninstaller (`Aeris.Setup` -> `dist\Aeris-Setup.exe`) with SHA-256 verification for `usbip-win2 0.9.8.1` and automatic rollback on failure.

## [2.1.0] - 2026-12-19

### Changed
- Updated Acrylic translucency, battery rings, and listening mode bar layout.

## [2.0.0] - 2026-12-19

### Added
- Hardware AirPods control through `AerisService` (`WinUSB` + signed `usbip-win2 0.9.8.1` + HCI/L2CAP `PSM 0x1001`) with Secure Boot kept on.
- Standalone `Aeris.Recovery.exe` utility and 3-failure Bluetooth safety guard.
- AACP/AAP protocol support (`0x04`, `0x06`, `0x08`, `0x09`, `0x0F`, `0x1D`, `0x4D`) and unit tests.
