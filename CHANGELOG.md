# Changelog

## [3.0.0] - 2026-12-22

### Fixed (Stage 1)
- Implemented full Conversation Awareness Windows audio ducking via inbound AACP `0x004B` (`ConversationDuckerEngine` + Core Audio `AerisConversationDuckContext`, 60%→18%→60% ramps, 2s quiet restore, manual volume override detection, call/mute/suspend/endpoint-switch guards).
- Fixed hardware toggle state accuracy with `HardwareSettingState<T>` (`Pending`/`Confirmed`/`SentUnconfirmed`/`Failed`), removed automatic `AllowOff` (`0x34`) write on connect, and fixed swapped Left/Right Microphone ComboBox tags.
- Fixed Chime / Tone Volume (`0x1F`) packet format (`frame[8] = 0x50`).
- Added configurable Ear Detection auto-pause modes (`OnBothBudsRemoved` preserved as default, `OnOneBudRemoved`, `OnSelectedBudRemoved`) with `Unknown` safety and exact GSMTC session Pause/Play.
- Modernized `tools/HardwareProbe` to read-only diagnostics on current `AerisService` architecture.

### Added — WPods Parity (Stages 2, 4, 5: `W01–W22`)
- Multi-pair support with isolated per-pair profiles, model-specific 3-step pairing guide, BLE case-open popup with 15s deduplication & DND/fullscreen guard, and battery timestamps/stale fallback.
- Press Speed (`0x17`), Hold Duration (`0x18`), Stem Modes bitmask (`0x1A` + `AllowOff` constraint), expanded multi-action hotkeys with conflict detection, Windows accent sync, and 4 validated external JSON locale packs (`ru`, `en`, `uk`, `de`).
- New isolated `Aeris.Audio` library: zero-allocation `AdaptiveJitterBuffer`, real-time 48 kHz `VoiceDspChain` (`Raw`/`Standard`/`VoiceIsolation`/`WideSpectrum`, HPF, adaptive noise suppression, AGC, presence, soft limiter, lock-free atomic swap, p50/p95 telemetry), `AapMicProtocol` (`0x58`/`0x0E`), `AudioMixerEngine` (safe 15% initial gain, feedback-loop guard, mute/solo), and deterministic L/R stereo test signal analyzer.
- Extended `Aeris.Service` with protocol version handshake (`0x28`), `Aeris.Mic` pipe (`0x10`/`0x11`/`0x12`), persisted experimental HD Voice (`0x27`), and `AERIS*`-serial UAC1 virtual USB mic gated behind dedicated VID/PID or explicit opt-in.
- Added independent Low Audio Latency (silent WASAPI render) and Low Mic Latency keep-alive toggles (OFF by default).
- Added AirPods 5 (`0x2030`/`0x2036`, `A3531..A3441`) and AirPods Max 2 (`A3454`), separated `HardwareModel` from visual artwork overrides, split Custom EQ `FirmwareHypothesis` from confirmed `0x63`, added Hearing Aid (`0x2C`/`0x33`) & Media Assist (`0x53`) safe flag writes, opt-in volatile RAM-only AirPods Pro 3 Heart Rate (`0x17`/`0x30`), and SHA-256 / channel-aware `UpdateVerificationService`.

### Added — Aeris 3 Native Capabilities & Experiments (Stages 3, 6, 7: `A01–A26`, `X01–X05`)
- Unified `StateCoordinator` (priority leases, non-compounding ducks, manual-override preservation, 100-entry audit log, targeted Undo, 1h pause), Hold/Timed Transparency (15/30/60s), per-app Core Audio session volume sliders, selective Conversation Awareness actions, 6 draft Scenario Profiles, and local scriptless Automation Rules.
- Per-model hardware EQ Preset Library (`0..100` native units, CRUD, favorites, Undo, rate-limited TX) and Hold-to-Compare A/B in `EqualizerView`.
- Game/Chat Balance, Pre-Call Check with zero-disk RAM-only voice audition (Raw vs DSP), honest Link Quality inspector, Tray GSMTC Mini-Player, Sleep Timer with smooth fade, Battery Runtime Forecast, Smart Battery Alerts, Case Seating Check, Local Usage History, Hearing-Safe Find My guard (blocks `InEar`/`Unknown`), sanitized JSON Config Export/Import, Self-Diagnostics + interactive `0x4B` voice test, and Laptop Power Lifecycle optimization.
- Local `aeris-cli.exe` + user-SID-scoped IPC server (`Aeris.Ipc.<SID>`, JSON schema v1) + sanitized OBS text export.
- Flag-gated experimental prototypes (`ExperimentalFeaturesEnabled = false` by default): `HeadGestureDetector` (`X01`), `SpatialDemoEngine` (`X02`), `DualOutputSyncEngine` (`X03`), `AvSyncCalibrator` (`X04`), and `WorkplaceHandoffService` (`X05`).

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
