<div align="center">

<img src="src/Aeris.App/Assets/AppIcon/Aeris.png" width="112" height="112" alt="Aeris Logo" />

# Aeris 2.2

### Apple-Grade AirPods Manager for Windows 11

[![Platform](https://img.shields.io/badge/Windows%2011-x64-0A84FF?style=flat-square&logo=windows11&logoColor=white)](https://github.com/Fuilex/Aeris/releases)
[![.NET](https://img.shields.io/badge/.NET-8%20%2F%2010-512BD4?style=flat-square&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Secure Boot](https://img.shields.io/badge/Secure%20Boot-ON%20(No%20Test%20Signing)-30D158?style=flat-square)](#безопасность-и-восстановление-bluetooth)
[![License](https://img.shields.io/badge/License-GPL--3.0-blue?style=flat-square)](LICENSE)

Нативное настольное приложение для управления **Apple AirPods** на Windows 11 в эстетике **Apple Liquid Glass**, с аппаратным переключением режимов прослушивания, точным зарядом до 1% и **без отключения Secure Boot**.

[Скачать последний релиз](https://github.com/Fuilex/Aeris/releases/latest) · [Возможности](#-возможности) · [Безопасность](#-безопасность-и-восстановление-bluetooth) · [Сборка из исходников](#-сборка-из-исходников)

</div>

---

## ✨ Возможности

- **Apple Liquid Glass UI (60–240 Гц)** — настоящий Windows 11 Desktop Acrylic (`DWMSBT_TRANSIENTWINDOW`), нативные скругления, реальная пружинная физика (`CompositionTarget.Rendering`), светлая и тёмная темы, поддержка `Reduce Motion`.
- **Аппаратное управление режимами прослушивания** — мгновенное переключение **Шумоподавление / Прозрачность / Адаптивный / Выкл.** с двусторонней синхронизацией нажатий на ножке AirPods.
- **Точный заряд до 1%** — отдельные кольца заряда для левого, правого наушника и кейса (с отображением последнего известного заряда кейса) и одиночное кольцо для AirPods Max.
- **Умные функции AirPods Pro & AirPods 4 ANC** — *Распознавание разговора* (Conversation Awareness), *Персонализированная громкость* (Personalized Volume), *Автопауза и автовоспроизведение* при снятии/надевании.
- **Поддержка всех 11 моделей AirPods** — AirPods 1/2/3/4/4 ANC, AirPods Pro 1/2 (Lightning & USB-C)/3, AirPods Max (Lightning & USB-C) с фотореалистичными рендерами и выбором цвета.
- **Анимированное приветствие (Onboarding)** — плавное стартовое знакомство с функциями, живым выбором темы/языка и интерактивным превью панели режимов при первом запуске.
- **Нативный Liquid Glass установщик и деинсталлятор** — единый `Aeris-Setup.exe` в фирменном дизайне с плавными анимациями, прозрачным согласием на настройку Bluetooth, SHA-256 проверкой `usbip-win2` и автоматическим откатом.
- **Системный трей, попап подключения и горячие клавиши** — мгновенный попап при открытии кейса и глобальные хоткеи (`Ctrl+Alt+N` — цикл режимов, `Ctrl+Alt+M` — звук, `Ctrl+Alt+C` — подключение).

---

## 🛡 Безопасность и восстановление Bluetooth

> Aeris использует проверенную архитектуру службы Bluetooth из [WPods v0.4.5](https://github.com/FPNDev/wpods) (встроенный Microsoft `WinUSB` + подписанный `usbip-win2 0.9.8.1` + мультиплексор HCI/L2CAP `PSM 0x1001`). Aeris — независимый open-source проект и не связан с Apple Inc.

- **UEFI Secure Boot остаётся включённым**, **Test Signing Mode никогда не включается**, неподписанные драйверы ядра не устанавливаются.
- Все остальные Bluetooth-устройства (мыши, клавиатуры, колонки, геймпады) продолжают работать через штатный стек Windows.
- Перед переключением адаптера на встроенный `WinUSB` автоматически сохраняется снимок исходного драйвера (`%ProgramData%\Aeris\original-adapter.json`).
- **3-сбойный Guard:** при 3 неудачных запусках службы за 10 минут адаптер автоматически возвращается на штатный драйвер Windows.
- **Автоматический откат при установке**, полный возврат драйвера при удалении через «Приложения и возможности» и отдельная утилита **«Восстановление Bluetooth (Aeris)»** (`Aeris.Recovery.exe`) в меню «Пуск».

---

## 🧱 Архитектура проекта

| Компонент | Путь | Назначение |
|---|---|---|
| **Aeris.exe** | `src/Aeris.App` | Нативный WPF-интерфейс (Liquid Glass, 60–240 Гц пружинная физика, анимированный Welcome Tour, трей, попап подключения, RU/EN) |
| **Aeris-Setup.exe** | `src/Aeris.Setup` | Единый нативный Liquid Glass WPF-установщик и деинсталлятор с встроенным сжатым пакетом и SHA-256 проверкой |
| **Aeris.Service.exe** | `src/Aeris.Service` | Фоновая служба Windows (`AerisService`, `LocalSystem`): WinUSB + `usbip-win2 0.9.8.1` (`--receive-mode low-latency`), HCI/L2CAP прокси (`PSM 0x1001`), Guard и резервное копирование драйвера |
| **Aeris.Recovery.exe** | `src/Aeris.Recovery` | Отдельная утилита экстренного восстановления штатного драйвера Bluetooth |
| **Aeris.Windows** | `src/Aeris.Windows` | IPC по именованным каналам (`\\.\pipe\Aeris.Service` и `\\.\pipe\Aeris.Aap` с верификацией PID через SCM), Core Audio громкость, BLE Continuity, автопауза медиа |
| **Aeris.Core** | `src/Aeris.Core` | Протокол AACP/AAP (`0x04`, `0x06`, `0x08`, `0x09`, `0x0F`, `0x1D`, `0x4D`), координатор подтверждения режимов, каталог 11 моделей AirPods |

---

## 🚀 Установка

1. Скачайте **`Aeris-Setup.exe`** со страницы [Releases](https://github.com/Fuilex/Aeris/releases/latest).
2. Запустите установщик и подтвердите стандартный запрос UAC.
3. Ознакомьтесь с экраном безопасной настройки Bluetooth-адаптера и подтвердите согласие.
4. Установщик проверит SHA-256 и установит подписанный `usbip-win2 0.9.8.1`, настроит `AerisService` и при первой установке предложит перезагрузить ПК.
5. После запуска Aeris откроется приветственное окно с быстрой настройкой языка, темы и автозапуска.

---

## 🛠 Сборка из исходников

Требования: **Windows 11 x64**, **.NET 10 SDK** (поддерживает сборку `net8.0` и `net10.0`).

```powershell
.\build.ps1
```

Результат сборки:
- `dist\Aeris-Setup.exe` — единый самораспаковывающийся Liquid Glass установщик.
- `.build\stage\app\Aeris.exe` — приложение (поддерживает флаги `--demo` и `--welcome`).

Запуск модульных тестов:

```powershell
dotnet test tests\Aeris.Core.Tests\Aeris.Core.Tests.csproj -c Release
```

---

## 📄 Лицензия

Распространяется под лицензией **GNU General Public License v3.0** — подробности в [LICENSE](LICENSE) и [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
