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
- **Next concrete step:** Execute Stage 3 (`A01–A10`): unified `StateCoordinator` (`A06`), `AutomationAuditLog` + targeted Undo/Pause (`A07`), `HoldTransparencyController` (`A01`), per-app Core Audio session volume & selective conversation ducking (`A02–A03`), `ScenarioProfile` drafts & local scriptless `AutomationRuleEngine` (`A04–A05`), smart pause polish & stem capabilities (`A08–A09`), and quick output/device switching (`A10`).

