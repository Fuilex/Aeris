# Aeris 3 — Implementation Progress

## Baseline (2026-12-22)

- **Git baseline commit:** `4b27586` (`main`)
- **Backup branch created:** `backup/aeris-v2.3-before-v3` at `4b27586` (untouched)
- **Active working branch:** `feat/aeris-v3`
- **Donor reference audited:** `FPNDev/wpods` commit `30dc36db1c45aa4dbdfea1dbe67354eba6bac6ef` (v0.4.5, GPL-3.0; confirmed latest commit on `FPNDev/wpods`)
- **Baseline unit tests:** `dotnet test tests\Aeris.Core.Tests\Aeris.Core.Tests.csproj -c Release` → **39/39 passed** (193 ms)
- **Key audit findings confirmed before editing:**
  1. `AacpPacketParser.cs` does not handle inbound `0x004B` (Conversation Awareness speech level).
  2. `AerisAapClient.ReadLoopAsync` already strips the 1-byte pipe kind header (`buffer.AsSpan(1, n - 1)`) before calling `AacpPacketParser.TryParse`.
  3. `AacpPacketBuilder.BuildSetChimeVolume` sends `0x00` in `frame[8]` instead of `0x50` (confirmed against WPods `Aap.ToneVolume`).
  4. `AerisAapClient.ConnectAsync` unconditionally sends `BuildSetAllowOffOption` on every connect (violating no-write-on-open rule).
  5. `MainWindow.xaml.cs` binds `ToggleConversation` and `TogglePersonalizedVol` directly to `state.ConversationAwarenessEnabled == true` while `AirPodsManager` awaits echo, so intermediate battery reports can snap pending toggles back.
  6. `DeviceState.cs` uses non-nullable `bool` defaults for `OneBudAncEnabled` and `AllowOffListeningMode` instead of preserving `null` when unknown.
  7. `EarDetectionMediaService` only pauses when both buds are out (`left == InEar || right == InEar`) and does not track the specific GSMTC session ID or offer "On removing one bud" vs "On removing both buds".
  8. `tools/HardwareProbe/Program.cs` still references removed `MagicAapProtocolAdapter` and `DriverManagerService`.
  9. `Aeris.Service` already includes `HciProxy.cs`, `HciProxy.Voice.cs`, `HciProxy.Avdtp.cs`, `HandsFreeAg.cs`, `Rfcomm.cs`, `UsbIp.cs`, `WinUsb.cs`, `RadioLink.cs`, `RadioDriver.cs`, `AdapterBackup.cs`, `BluetoothRegistry.cs`, and lacks `MicDevice.cs` / `Aeris.Mic` pipe.

## Stage Log

- **Audit & Docs:** Completed initial audit, created `backup/aeris-v2.3-before-v3`, created `feat/aeris-v3`, created `docs/feature-matrix.md` and `docs/implementation-progress.md`.
- **Stage 1 (Completed — automated tests + Release build + read-only HardwareProbe verified):**
  - Added `OpcodeConversationLevel = 0x004B` and strict `TryParseConversationLevel` (`frame.Length >= 10`, `payload[3]` in `1..9`) in `AacpPacketBuilder.cs` / `AacpPacketParser.cs`.
  - Implemented `ConversationDuckerEngine` (`Aeris.Core/Services/ConversationDuckerEngine.cs`) and non-blocking `ConversationDuckerService` (`Aeris.Windows/Services/ConversationDuckerService.cs`) using dedicated Core Audio `AerisConversationDuckContext` GUID, 60%→18%→60% smooth ramps, 2s quiet restore after levels 3..7 (cancelled on 1..2), manual override detection, call/mute/suspend/endpoint-switch guards, and sanitized diagnostics.
  - Fixed `BuildSetChimeVolume` (`0x1F`) `frame[8] = 0x50` matching WPods `Aap.ToneVolume` + regression test.
  - Added `HardwareSettingState<T>` for `0x28`, `0x26`, `0x1B`, `0x34`, `0x2E`, `0x1F`, `0x01` (prevents battery updates from snapping pending toggles back, preserves `null` for unknown booleans, never blindly rolls back on timeout, fresh device report wins).
  - Removed automatic `AllowOff` (`0x34`) write on connect in `AerisAapClient.ConnectAsync`.
  - Fixed swapped Left/Right tags (`2` vs `1`) in `SettingsView.xaml` Microphone ComboBox.
  - Added `EarDetectionPauseEngine` (`OnBothBudsRemoved` default preserved on upgrade, `OnOneBudRemoved`, `OnSelectedBudRemoved`, `Unknown` safety, specific GSMTC session Pause/Play, 15s resume window) and UI controls in `SettingsView`.
  - Updated `tools/HardwareProbe/Program.cs` to read-only diagnostics on current services and verified live output (`AirPods Pro (Danila)`, PID `0x2024`, RZ616, `Aeris.Service` & `Aeris.Aap` pipes live).
  - **Verification:** `dotnet test` → **53/53 passed**; `dotnet build Aeris.App -c Release` → 0 warnings, 0 errors; `HardwareProbe.exe` ran cleanly.
  - **Pending physical hardware check:** Live voice test on connected `AirPods Pro (Danila)` (headset disconnected during build).
- **Stage 2 (`W01–W10` Completed — automated tests + Release build verified):**
  - Implemented multi-pair support (`KnownPairSummary`, `SelectPairAsync`, `DisconnectPairAsync`, `ReconnectPairAsync`, `ForgetLocalPairProfile`, tray & settings pair switcher) with isolated per-pair settings and timer cleanup (`W01`).
  - Added model-specific 3-step `PairingGuideCatalog` (back button case, AirPods 4/Pro 3 capacitive case, AirPods Max) (`W02`).
  - Added case-open battery popup with 15s BLE deduplication, DND/fullscreen guard, and inferred-BLE label (`W03`).
  - Added per-component battery timestamps + stale-AACP fallback & bud-role priority (`W04`).
  - Upgraded `NoiseControlCoordinator` with ordered rapid-switch confirmation queue and `PreviousConfirmedMode` (`W05`).
  - Implemented Press Speed (`0x09 0x17`), Hold Duration (`0x09 0x18`), and Stem Modes bitmask (`0x09 0x1A` + `StemModesPolicy` + `AllowOff` constraint enforcement) across protocol, client, manager, and `SettingsView` (`W06–W08`).
  - Implemented expanded multi-action `HotkeySettings`, `HotkeyRegistryPlanner` (Windows-reserved & duplicate detection), confirmation sound toggle, Windows DWM accent following, and external JSON localization packs (`locales/ru.json`, `locales/en.json`, `LocalizationCatalog`) (`W09–W10`).
  - **Verification:** `dotnet test` → **60/60 passed**; `dotnet build Aeris.App -c Release` → 0 warnings, 0 errors.
- **Stage 3 (`A01–A10` Completed — automated tests + Release build verified):**
  - Implemented unified `StateCoordinator` (`A06`) with priority ownership (`Manual > HoldTransparency > Call > AppProfile > Schedule > Base`), generation invalidation, manual-override preservation (Music → Call → stem switch → Call ends preserves manual mode & restores Spotify), non-compounding duck factors, and bounded 100-entry audit log with targeted Undo + 1h rule pause (`A07`).
  - Implemented `HoldTransparencyController` (`A01`) with push-to-talk / 15-30-60s quick timers, lost-KeyUp watchdog, sleep/lock/disconnect release (`WM_POWERBROADCAST` + `SessionSwitch`), and duck-only fallback on non-Transparency models.
  - Implemented Core Audio `AudioSessionController` + `AppSessionClassifier` (`A02–A03`) for per-app grouped session volume sliders on the AirPods endpoint and selective Conversation Awareness actions (`DuckAllMedia`, `DuckMusicOnly`, `DuckSelectedApps`, `PauseMedia`, `HardwareOnly`) without ever falling back to master volume.
  - Implemented `ScenarioProfile` with 6 disabled-by-default draft templates (`A04`), scriptless local `AutomationRuleEngine` (`A05`), honest per-side `StemActionCapabilityService` (`A09`), and honest PC release / previous-output memory (`A10`), all wired cleanly into existing `SettingsView`.
  - **Verification:** `dotnet test` → **66/66 passed**; `dotnet build Aeris.App -c Release` → 0 warnings, 0 errors.
- **Stage 4 (`W11–W17` Completed — automated tests + Release builds of `Aeris.Audio`, `Aeris.Service`, `Aeris.App` verified):**
  - Created isolated `src/Aeris.Audio` (`net8.0`) library containing zero-alloc `AdaptiveJitterBuffer` (`W11`), real-time `VoiceDspChain` & `MicProcessorCatalog` (`Raw`/`Standard`/`VoiceIsolation`/`WideSpectrum`, HPF, adaptive Wiener NS, smooth AGC, presence, `tanh` soft limiter, lock-free atomic swap, p50/p95 telemetry) (`W13–W14`), `AapMicProtocol` (`0x58` START/STOP & zero-copy AU parser, `0x0E` audio state, CVSD 8k→48k upsampler) (`W11`/`W16`), `AudioMixerEngine` (feedback-loop guard, 15% safe default gain, mute/solo, soft limiter) (`W17`), and `StereoTestSignalGenerator` (deterministic 440/660 Hz L/R separation analyzer).
  - Extended `Aeris.Service` (`Protocol.cs`, `Pipes.cs`, `Engine.cs`, `MicDevice.cs`) with protocol version handshake (`0x28`), `Aeris.Mic` named pipe (`0x10`/`0x11`/`0x12`), persisted `SetHdVoice` (`0x27`), and `AERIS*`-serial UAC1 virtual USB mic backed by pure managed `AdaptiveJitterBuffer` and gated behind dedicated VID/PID config or explicit experimental opt-in (zero foreign VID/PID enabled by default).
  - Implemented `MicRoutingService` (`W12`), `LowLatencyKeepAliveService` (`W15`, independent silent WASAPI render + mic timeout cap, both OFF by default), `AudioDeviceMixerService` (`W17`), and `MicPipelineService` (`W11`/`W13`/`W14`/`W16`), wired into `AirPodsManager` and compactly surfaced in `SettingsView`.
  - **Verification:** `dotnet test` → **76/76 passed** (including `Stage4Tests`); `Aeris.Audio`, `Aeris.Service`, and `Aeris.App` Release x64 builds verified.
- **Stage 5 (`W18–W22` Completed — automated tests + Release build verified):**
  - Expanded `AirPodsModel` (backwards-compatible appended `AirPods5` & `AirPodsMax2`), `AirPodsModelCatalog` (`0x2030`/`0x2036`, `A3531..A3533`, `A3439..A3441`, `A3454`), separated `HardwareModel` from visual override `ResolvedModel` so artwork overrides never unlock unsupported commands, and split `CustomEqSupportStatus.FirmwareHypothesis` from confirmed `0x63` `Supported` (`W18`).
  - Implemented read + safe write for Hearing Aid (`0x09 0x2C`/`0x33`) and Media Assist (`0x0053` 140-byte PME record mutating ONLY bytes 10 & 11 on enrolled records, excluded from automations/presets) (`W19`).
  - Implemented opt-in AirPods Pro 3 Heart Rate session (`0x0017` bounds-checked RTBuddy protobuf + `0x09 0x30` power/stream packets, volatile RAM-only with non-medical notice & auto-stop on disconnect) (`W20`).
  - Implemented `UpdateVerificationService` with Stable/Beta channel filtering, SHA-256 checksum parsing & constant-time validation, service protocol compatibility (`0x28`), and active-call install deferral, wired into `SettingsView` (`W21`).
  - Added validated Ukrainian (`uk.json`) and German (`de.json`) locale packs alongside `ru.json` & `en.json` (`W22`).
  - **Verification:** `dotnet test` → **83/83 passed**; `Aeris.App` Release x64 build verified.
- **Stage 6 (`A11–A26` Completed — automated tests + Release builds of `Aeris.Cli` and `Aeris.App` verified):**
  - Implemented per-model `EqPresetLibrary` (`0..100` native units, CRUD, favorites, undo, `EqRateLimitedDispatcher`) + `EqComparisonController` Hold-to-Compare A/B wired into `EqualizerView` (`A11–A12`).
  - Implemented `GameChatBalanceController` (attenuates non-favored group relative to baseline without boosting, avoids double-ducking) (`A13`), `PreCallCheckService` (with zero-disk in-memory Raw vs DSP voice preview + immediate `Array.Clear`) (`A14`), and honest `LinkQualityMonitor` (`A15`).
  - Extended `NowPlayingMediaService` & `TrayMenuWindow` with compact GSMTC Mini-Player (Prev/Play-Pause/Next, pinned player, private mode) (`A16`) and implemented `SleepTimerEngine` (15/30/45/60m + End-of-Track + smooth fade & baseline restore) (`A17`).
  - Implemented `BatteryForecastService` (`A18`), `BatteryAlertEngine` (`A19`), `ChargingCheckEngine` (`A20`), `UsageHistoryService` (`A21`), and hearing-protection `FindMySafetyGuard` (blocks `InEar` & `Unknown`) (`A22`).
  - Built `src/Aeris.Cli` (`aeris-cli.exe`) + user-SID-scoped `AerisIpcServer` (`Aeris.Ipc.<SID>`, JSON schema v1, sanitized OBS export) (`A23`), sanitized `ConfigPortabilityService` (`A24`), structured `SelfDiagnosticsService` + interactive `0x4B` voice test (`A25`), and `PowerLifecycleMonitor` laptop battery-saver support (`A26`).
  - **Verification:** `dotnet test` → **90/90 passed**; `Aeris.Cli` and `Aeris.App` Release x64 builds verified.
- **Stage 7 (`X01–X05`, Packaging, Installer, Verification — Completed):**
  - Implemented flag-gated experimental prototypes (`ExperimentalFeaturesEnabled = false` by default): `HeadGestureDetector` (`X01`), `SpatialDemoEngine` (`X02`, ITD+ILD local binaural demo with sensor-loss neutral fallback), `DualOutputSyncEngine` (`X03`, 2-output local sync with drift estimator & single-output survival), `AvSyncCalibrator` (`X04`, median latency & player hints), and `WorkplaceHandoffService` (`X05`, HMAC-authenticated handoff intent with 30s TTL, call guard, zero keys/MACs/audio).
  - Updated `THIRD_PARTY_NOTICES.md`, `CHANGELOG.md`, `src/Aeris.Setup/Aeris.Setup.csproj` (`3.0.0`), and `build.ps1` (bundles `aeris-cli.exe` + 4 verified locales + `Aeris.App` + `Aeris.Service` + `Aeris.Recovery` + signed `usbip-win2 0.9.8.1`).
  - Executed full end-to-end `.\build.ps1` cleanly with 0 errors:
    - `usbip-win2 0.9.8.1`: SHA-256 & Authenticode Valid
    - HLSL SM5.0 Liquid Glass shaders: 6/6 compiled via `fxc.exe`
    - Automated tests: **96/96 passed** (0 failed, 0 skipped)
    - Verified `aeris-cli.exe --help`
  - **Release Artifacts & SHA-256 Checksums:**
    - `dist\Aeris-Setup.exe` (`243.62 MB`): `87F385E4D15B0AA119AAEC2820F6ADCCD5768CAFCA06B8C70E3FA5DE39E33A2C`
    - `.build\stage\app\Aeris.exe` (`0.34 MB`): `D366C450F4CCDEE7D8BF373E7DEDAC74BF3AD4F5D4D4924F886FF6D9A79BB1E9`
    - `.build\stage\cli\aeris-cli.exe` (`64.70 MB`, standalone single-file): `4F05D54993E0C303BB105A1ABBA03A7F719A565E107DE718F72B32664FF9A90D`
    - `.build\stage\service\Aeris.Service.exe` (`0.16 MB`): `1BFC7E5DE8EC9281D37FD313E7834C15942606CE1082F711322CD9CB5CCF1ADE`
    - `.build\stage\service\Aeris.Recovery.exe` (`0.35 MB`): `70D6B9BFA3E7D77A596502CF0A5C71B537D76F73997ADC4BC3F97FEF3F2EF9DF`
  - **Backup Integrity:** `backup/aeris-v2.3-before-v3` untouched at `4b27586`; all Aeris 3 work committed cleanly on `feat/aeris-v3`. No external push performed.

