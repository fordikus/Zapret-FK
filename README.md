<div align="center">

# ⚡ Zapret-FK

**Консольная утилита для Windows 10/11 на базе гибридного ядра [bol-van (`winws2`)](https://github.com/bol-van/zapret-win-bundle) и стратегий [Flowseal](https://github.com/Flowseal/zapret-discord-youtube).**

Обход DPI • WARP / AmneziaWG • Гибкие фильтры для игр • Живая диагностика • Telegram MTProto WebSocket-прокси • Автообновление

[![Latest Release](https://img.shields.io/github/v/release/fordikus/Zapret-FK?style=flat-square&color=blue)](https://github.com/fordikus/Zapret-FK/releases)
[![Stars](https://img.shields.io/github/stars/fordikus/Zapret-FK?style=flat-square)](https://github.com/fordikus/Zapret-FK/stargazers)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg?style=flat-square)](#лицензия-и-благодарности)

<br>

<img width="979" height="510" alt="Zapret-FK" src="https://github.com/user-attachments/assets/eeb54a74-01d4-426f-bbd4-2d85f4df45a2" />

</div>

---

> [!CAUTION]
> ### ОСТОРОЖНО: ФЕЙКИ
> Официальные релизы размещаются **исключительно** в этом репозитории GitHub ([Releases](https://github.com/fordikus/Zapret-FK/releases)). Не скачивайте сборки со сторонних сайтов и не переходите по подозрительным ссылкам из поисковиков.

> [!IMPORTANT]
> Исполняемые файлы ядра (`winws2`, `WinDivert`) и базовые Lua-скрипты подтягиваются напрямую из официальных релизов [bol-van/zapret-win-bundle](https://github.com/bol-van/zapret-win-bundle), а актуальные стратегии и списки — из [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube).

> [!WARNING]
> ### АНТИВИРУСЫ
> Некоторые антивирусы могут реагировать на драйвер **WinDivert** (`PUA` / `Not-a-virus:RiskTool.Multi.WinDivert`). Это системный драйвер перехвата пакетов, необходимый для работы `winws2`. Если антивирус удаляет файлы — добавьте папку утилиты в исключения.

---

## 📦 Использование

Утилита не требует сторонних фреймворков. Все команды и запуск выполняются **от имени администратора**.

### 1. Включите Безопасный DNS (Secure DNS)
Без настроенного DoH часть сайтов может не открываться даже при рабочей стратегии:
- **Windows 11:** Параметры → Сеть и Интернет → DNS-сервер → включить шифрование DoH (например, `8.8.8.8` / `dns.google`).
- **Браузеры (Chrome / Firefox / Edge):** включите «Безопасный DNS» и выберите стороннего провайдера.
- **Роутеры Keenetic:** включите опцию «Транзит запросов» в настройках роутера.

### 2. Скачайте и запустите Zapret-FK

**Вариант 1 — быстрая установка через PowerShell (рекомендуется):**
```powershell
irm https://raw.githubusercontent.com/fordikus/Zapret-FK/refs/heads/main/install.ps1 | iex
```

**Вариант 2 — ручная установка:**
1. Скачайте последний архив со страницы [Releases](https://github.com/fordikus/Zapret-FK/releases).
2. При необходимости откройте свойства архива и поставьте галочку **«Разблокировать»** *(для 7-Zip / PeaZip не требуется)*.
3. Распакуйте в папку **без кириллицы и пробелов** (например, `C:\Zapret-FK`).
4. Запустите **`ZapretFK.bat`** от имени администратора.

---

## 🖥 Описание разделов меню

| Раздел | Что делает |
| :--- | :--- |
| **Профили и службы** | Выбор стратегии обхода, установка в автозапуск Windows (`services.msc`), проверка статуса и удаление служб |
| **Game Filter** | Включение/отключение обхода для онлайн-игр (TCP/UDP на портах выше `1023`) |
| **IPSet Filter** | Режимы фильтрации IP-списков: `none` / `loaded` / `any` |
| **Telegram Proxy** | Запуск и контроль встроенного локального MTProto WebSocket-прокси |
| **WARP / AmneziaWG** | Подключение и управление встроенным блоком **Cloudflare WARP + AmneziaWG** |
| **Диагностика и Defender** | Живая диагностика сети/служб и быстрое добавление папки в исключения Windows Defender |
| **DNS / Hosts** | Обновление системного файла `hosts`, редактирование пользовательских списков, **пинг DNS и авто-DoH на Windows 11** |
| **Обновления** | Синхронизация сразу **5 модулей**: ядро `bol-van`, стратегии `Flowseal`, **TG-прокси**, **WARP / AmneziaWG** и сам **Zapret-FK** |

---

## ✨ Возможности

- **Гибридное автообновление** — свежие версии `winws2` от `bol-van` и актуальные стратегии/списки от `Flowseal`.
- **Гибкая фильтрация** — переключатели **Game Filter** и **IPSet Filter**, чтобы обход не мешал играм и нужным ресурсам.
- **Детектор конфликтов** — автоматически находит запущенный VPN или другую копию Zapret и предлагает перехватить управление.
- **Фоновые службы Windows** — работа в фоне через `services.msc` без открытых консольных окон.
- **Telegram MTProto прокси** — локальный WebSocket-прокси для стабильной работы Telegram Desktop и Web.
- **WARP / AmneziaWG** — встроенный блок для работы с **Cloudflare WARP** и **AmneziaWG**.
- **Живая диагностика и исключения Defender** — быстрая проверка состояния обхода/сети и добавление папки в исключения Windows Defender в один клик.
- **DNS / Hosts** — встроенное обновление `hosts`, пользовательские списки доменов и базовая настройка сетевых адаптеров.

---

## 🛠 Распространённые проблемы

<details>
<summary><b>Ничего не происходит при запуске</b></summary>

1. Убедитесь, что запускаете `ZapretFK.bat` **от имени администратора**.
2. Проверьте отсутствие русских букв и пробелов в пути к папке (например, `C:\Zapret-FK`).
3. Проверьте карантин антивируса — не удалены ли файлы `WinDivert`.

</details>

<details>
<summary><b>Конфликт с VPN или другим Zapret</b></summary>

- Если в системе уже работает другая сборка Zapret, утилита обнаружит её и предложит **перехватить управление**.
- Если включён VPN, появится предупреждение — при проблемах отключите VPN или настройте раздельное туннелирование (Split Tunneling).

</details>

<details>
<summary><b>Проблемы с YouTube, Discord, Telegram или играми</b></summary>

- **YouTube:** проверьте, включён ли Secure DNS; если видео не грузится — смените стратегию или временно отключите блокировщик рекламы.
- **Discord:** обновите `hosts` через меню утилиты и при необходимости очистите кэш Discord.
- **Telegram:** используйте встроенный **Telegram MTProto WebSocket-прокси** (для Desktop) или обновите `hosts` (для Web-версии).
- **Игры и античиты:** если игра не запускается — переведите **Game Filter** в `disabled`, а **IPSet Filter** в `none`.

</details>

<details>
<summary><b>Ни одна стратегия не подходит / сброс сети</b></summary>

Запустите командную строку от имени администратора, выполните команды по очереди и перезагрузите ПК:
```cmd
netsh winsock reset
netsh int ip reset all
netsh winhttp reset proxy
ipconfig /flushdns
```

</details>

<details>
<summary><b>Как полностью удалить утилиту</b></summary>

1. Остановите и удалите фоновые службы через меню `ZapretFK.bat`.
2. Перезагрузите компьютер.
3. Удалите папку `Zapret-FK`.

Если драйвер `WinDivert` остался в системе, выполните в `cmd` от имени администратора:
```cmd
driverquery | find "Divert"
sc stop WinDivert
sc delete WinDivert
```

</details>

---

## 📁 Структура проекта

- `ZapretFK.bat` — основной лаунчер утилиты (CLI-интерфейс)
- `install.ps1` — скрипт быстрой установки через PowerShell
- `bin/` — исполняемые модули (`winws2`, драйвер `WinDivert`)
- `lua/` — Lua-библиотеки и скрипты обхода для `winws2`
- `strategies/` — профили и стратегии маршрутизации
- `lists/` — списки доменов и IP-адресов
- `scripts/` — скрипты автоматизации и автообновления
- `data/` и `src/` — конфиги и исходные компоненты

---

## Лицензия и благодарности

Проект распространяется по лицензии **MIT**.

Построен на базе открытых проектов:
- [bol-van/zapret](https://github.com/bol-van/zapret) и [bol-van/zapret-win-bundle](https://github.com/bol-van/zapret-win-bundle) — оригинальное ядро `winws2`.
- [Flowseal/zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) — стратегии и списки.

Если утилита оказалась полезной — поддержите репозиторий звёздочкой ⭐ или создайте [Issue](https://github.com/fordikus/Zapret-FK/issues), если нашли баг.
