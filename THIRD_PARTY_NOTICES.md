# Third-Party Notices

Aeris 2.0 is licensed under the GNU General Public License, version 3 (see `LICENSE` in the repository root).
Aeris is an independent third-party Windows utility and is not affiliated with or endorsed by Apple Inc.

## Integrated & Bundled Open-Source Components

1. **WPods (v0.4.5)**
   - Repository: https://github.com/FPNDev/wpods
   - License: GNU General Public License v3.0 (`LICENSE`)
   - Usage: `Aeris.Service` (WinUSB binding, USB/IP host server, HCI/L2CAP multiplexer, Bluetooth adapter recovery & guard logic) and `AerisServicePipes` client IPC are derived from and adapted from WPods v0.4.5.

2. **usbip-win2 (v0.9.8.1)**
   - Author: Vadym Hrynchyshyn
   - Repository: https://github.com/vadimgrn/usbip-win2
   - License: BSD 2-Clause License
   - Usage: Signed virtual USB/IP host controller drivers (`USBip-0.9.8.1-x64.exe`), bundled unmodified and installed with user consent by `Aeris-Setup.exe` so Windows' own signed Bluetooth stack runs cleanly over WinUSB without disabling Secure Boot or enabling Test Signing Mode.

3. **.NET Runtime, WPF & `System.ServiceProcess.ServiceController`**
   - Author: .NET Foundation and Microsoft Corporation
   - License: MIT License

4. **CommunityToolkit.Mvvm**
   - Author: .NET Foundation and Contributors
   - License: MIT License

5. **xUnit** (test suite only)
   - Author: .NET Foundation and Contributors
   - License: Apache License 2.0

## Protocol Research References

The Apple Accessory Control Protocol (AACP/AAP) and Apple Continuity BLE advertisement documentation was studied from public open-source community documentation (including `WPods`, `LibrePods`, `AirPodsDesktop`, `PodBridge`, and `ntpods`).
