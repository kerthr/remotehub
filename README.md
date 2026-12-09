# RemoteHub

Менеджер подключений для Windows в духе Xshell / MobaXterm: SSH, Telnet, RDP, VNC, SFTP, FTP/FTPS, COM-порт и локальные консоли во вкладках одного окна.

**[Скачать последнюю версию (MSI)](https://github.com/kerthr/remotehub/releases/latest)** · [История версий](CHANGELOG.md)

## Возможности

| Протокол | Что умеет |
|---|---|
| SSH | свой эмулятор xterm (256 цветов и truecolor, мышь для mc/htop, альтернативный экран), пароли, ключи OpenSSH и .ppk, keyboard-interactive, проверка ключа сервера, keepalive, туннели L/R/D (SOCKS), команда после входа |
| Telnet | с передачей размера окна (NAWS) |
| RDP | встроенный клиент Windows (mstscax): подгонка разрешения под вкладку, буфер обмена, диски, принтеры, звук, NLA, /admin, проверка сертификата сервера |
| VNC | собственный RFB-клиент: ZRLE, Hextile, CopyRect, Raw, масштабирование, Ctrl+Alt+Del |
| SFTP / FTP / FTPS | двухпанельный файловый менеджер, перетаскивание из Проводника, рекурсивная передача, chmod, правка удалённых файлов с загрузкой при сохранении |
| Serial | COM-порт с настройкой скорости и чётности |
| Локально | PowerShell, pwsh, CMD, WSL, Git Bash через ConPTY |

Ещё:

- **Панели как в Xshell.** Перетащите вкладку к краю панели, и она откроется рядом. Есть готовые раскладки: 2 × 2, 3 × 3, 4 × 4, одна большая и две маленькие слева или справа и другие. Границы двигаются мышью, раскладка сохраняется.
- Ввод сразу во все терминалы, панель отправки команд, запись лога, поиск в терминале.
- Отрисовка через DirectWrite: лигатуры, цветные эмодзи, ссылки OSC 8. GDI оставлен запасным вариантом.
- Строка состояния: CPU, RAM, диск и uptime сервера (Linux по SSH, Windows по WinRM/DCOM).
- Bitwarden / Vaultwarden: логины и пароли через Bitwarden CLI, SSH-ключи через SSH-агент.
- Импорт из Xshell (*.xsh, профили учётных данных), PuTTY и .rdp; экспорт и импорт JSON.
- Светлая и тёмная тема, 6 цветовых схем терминала, полноэкранный режим.

## Установка

Скачайте `RemoteHub-<версия>-x64.msi` со страницы [Releases](https://github.com/kerthr/remotehub/releases). .NET уже внутри, доустанавливать ничего не нужно.

- При установке можно выбрать: для всех пользователей (`Program Files`, нужны права администратора) или только для себя (без прав).
- Новая версия ставится поверх старой. Сессии и настройки в `%APPDATA%\RemoteHub` не трогаются ни при обновлении, ни при удалении.
- Тихая установка: `msiexec /i RemoteHub-2.5.0-x64.msi /qn ALLUSERS=1` (для всех) или `msiexec /i RemoteHub-2.5.0-x64.msi /qn MSIINSTALLPERUSER=1 ALLUSERS=2` (для себя).

**Портативный режим:** положите пустой файл `portable.txt` рядом с `RemoteHubNative.exe`, и сессии с настройками будут храниться в подпапке `data`.

## Безопасность

- Пароли хранятся зашифрованными через Windows DPAPI. Можно дополнительно включить мастер-пароль.
- Ключи SSH-серверов и сертификаты RDP-серверов запоминаются при первом подключении. Если ключ или сертификат сменился, программа предупреждает до отправки пароля.

## Сборка из исходников

Нужен [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) и Windows 10/11.

```powershell
cd RemoteHub-Native
dotnet build -c Release
```

Установщик (MSI) собирается скриптом. Версия берётся из `RemoteHub-Native\RemoteHubNative.csproj`, WiX Toolset 5 скрипт при необходимости поставит сам в папку `.tools`:

```powershell
powershell -ExecutionPolicy Bypass -File Installer\build-installer.ps1
```

Готовый файл появится в `Installer\out`.

## Структура

| Папка | Что внутри |
|---|---|
| `RemoteHub-Native` | текущая версия (2.x): свой эмулятор терминала, без WebView. Подробное описание в [RemoteHub-Native/README.md](RemoteHub-Native/README.md) |
| `RemoteHub` | первая версия (1.0) на WebView2 и xterm.js. Больше не развивается |
| `Installer` | WiX-проект установщика и скрипт сборки MSI |

## Лицензия

[MIT](LICENSE). Используемые библиотеки: SSH.NET, FluentFTP, Vortice.Windows, Microsoft.Management.Infrastructure, xterm.js (все под MIT).
