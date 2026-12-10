# RemoteHub

[English](#english) · [Русский](#русский) · 🌐 [fr-services.pro/remotehub](https://fr-services.pro/remotehub) · ✉️ [it@fr-services.pro](mailto:it@fr-services.pro)

## English

> [!CAUTION]
> **Created and developed with the help of AI.** The development team is fact-checking the code to fix vulnerabilities and bugs, as well as refactoring and optimizing it, which takes time. Thank you for your patience!

A connection manager for Windows in the spirit of Xshell / MobaXterm: SSH, Telnet, RDP, VNC, SFTP, FTP/FTPS, serial port and local consoles in tabs of a single window. The interface is in English or Russian.

**[Download the latest version (MSI)](https://github.com/kerthr/remotehub/releases/latest)** · [User guide (wiki, Russian)](https://fr-services.pro/remotehub/wiki/) · [Changelog (Russian)](CHANGELOG.md) · [Privacy policy](https://fr-services.pro/remotehub/privacy?lang=en)

### Screenshots

Light theme, English interface: a tree of sessions and three panes (one big on the right, two on the left).

![RemoteHub, light theme](docs/screenshots/main-light-en.png)

Dark theme, Russian interface: panes arranged by dragging tabs.

![RemoteHub, dark theme](docs/screenshots/main-dark-ru.png)

### Features

| Protocol | What it does |
|---|---|
| SSH | own xterm emulator (256 colours and truecolor, mouse for mc/htop, alternate screen), passwords, OpenSSH and .ppk keys, keyboard-interactive, host key verification, keepalive, L/R/D tunnels (SOCKS), command after login |
| Telnet | with window size negotiation (NAWS) |
| RDP | built-in Windows client (mstscax): resolution fitted to the tab, clipboard, drives, printers, sound, NLA, /admin, server certificate verification |
| VNC | own RFB client: ZRLE, Hextile, CopyRect, Raw, scaling, Ctrl+Alt+Del |
| SFTP / FTP / FTPS | two-panel file manager, drag and drop from Explorer, recursive transfer, chmod, editing remote files with upload on save |
| Serial | COM port with speed and parity settings |
| Local | PowerShell, pwsh, CMD, WSL, Git Bash via ConPTY |

Also:

- **Xshell-style panes.** Drag a tab to the edge of a pane and it opens next to it. Ready-made layouts: 2 × 2, 3 × 3, 4 × 4, one big pane with two small ones on the left or right, and more. Splitters are moved with the mouse, the layout is remembered.
- **Quick search** (Ctrl+Shift+K): type a few letters of a name, host or user and press Enter. Shift+Enter opens SFTP, Ctrl+Enter the properties; an address typed in connects directly.
- **Jump host:** a session can go through another SSH session ("Via server" in the properties), up to 4 hops, for SSH, SFTP, RDP and VNC.
- **Snippets with variables** (Tools → Snippets, Ctrl+Shift+J to run): `{host}`, `{user}`, `{port}`, `{name}` and `{?Question}` asked before sending; to the current tab or to all terminals.
- **SSH keys:** create an Ed25519 or RSA key, save it to Bitwarden as an SSH key item (or to a file) and install it on a server like ssh-copy-id.
- **Output highlighting:** regex rules colour words like error / warning / ok in every terminal (Tools → Output highlighting).
- **SFTP:** remote files open in any text editor and are uploaded on save, with a warning if the file changed on the server meanwhile; folder synchronization in either direction with a preview.
- **WSL, Docker and Kubernetes:** pick a WSL distribution, a running container or a pod and open a shell in it, or save it as a session.
- Typing into all terminals at once, a command sending bar, session logging, search in the terminal.
- DirectWrite rendering: ligatures, colour emoji, OSC 8 links. GDI is kept as a fallback.
- Status bar: server CPU, RAM, disk and uptime (Linux over SSH, Windows over WinRM/DCOM).
- Bitwarden / Vaultwarden: logins and passwords via Bitwarden CLI, SSH keys via the SSH agent — see [below](#bitwarden--vaultwarden).
- Import from Xshell (*.xsh, credential profiles), MobaXterm, mRemoteNG, RDCMan, SecureCRT, PuTTY and .rdp; JSON export and import.
- **Backup:** everything (sessions with passwords, profiles, settings) in one password-encrypted file, restored by replacing or as a separate folder (File → Backup).
- **Team sessions:** a folder of sessions kept as an encrypted file in a shared place (Nextcloud, OneDrive, a network share); every PC with the file and its password sees the same folder. Saved passwords never go into it.
- Light and dark theme, 6 terminal colour schemes, full screen mode.
- English and Russian interface (View → Language).
- Automatic updates from GitHub releases: the installer is checked against the published SHA-256 before it runs.
- Error report on demand (Help → Save error report…): a zip file with logs and system info, without passwords or server addresses. It is never sent automatically — see [Error reports](#error-reports).
- Anonymous usage statistics once a day (random install number, version, language, Windows version; no IP stored), easy to turn off — see [Usage statistics](#usage-statistics).

### Installation

Download `RemoteHub-<version>-x64.msi` from [Releases](https://github.com/kerthr/remotehub/releases). .NET is included, nothing else needs to be installed.

- During setup you choose: for all users (`Program Files`, needs administrator rights) or just for you (no rights needed).
- A new version installs over the old one. Sessions and settings in `%APPDATA%\RemoteHub` are kept on update and on uninstall.
- Silent install: `msiexec /i RemoteHub-2.5.0-x64.msi /qn ALLUSERS=1` (all users) or `msiexec /i RemoteHub-2.5.0-x64.msi /qn MSIINSTALLPERUSER=1 ALLUSERS=2` (current user).

**Portable mode:** put an empty `portable.txt` file next to `RemoteHubNative.exe`, and sessions and settings are stored in the `data` subfolder.

### Security

- Passwords are stored encrypted with Windows DPAPI. A master password can be turned on in addition.
- App lock (Tools → App lock): the window is covered by a lock screen at start, after idle time, when Windows is locked or with Ctrl+Shift+F12, until the master password is entered. Connections keep running.
- Backups and team files are encrypted with AES-256-GCM, the key derived from their password with PBKDF2-SHA256 (600 000 rounds).
- SSH host keys and RDP server certificates are remembered on the first connection. If a key or certificate changes, the program warns you before the password is sent.

### Bitwarden / Vaultwarden

RemoteHub can take logins, passwords and SSH keys from Bitwarden (bitwarden.com or your own Vaultwarden server) instead of storing them on the PC.

**How it works**

- **Passwords and logins** are read through the official [Bitwarden CLI](https://bitwarden.com/help/cli/) (`bw`). RemoteHub runs `bw` itself; the master password is entered in a RemoteHub window and passed to `bw` through an environment variable, never on the command line.
- The vault session key is kept **only in memory** and is dropped after N minutes of inactivity (Settings → “Lock Bitwarden after”, 15 by default) and when the program closes.
- **SSH keys** are used through the SSH agent (Bitwarden Desktop, OpenSSH Authentication Agent, KeePassXC). The private key never leaves the vault: the agent only signs the login request, and Bitwarden Desktop can ask you to confirm each use.
- **Which item to use** is decided by the session settings: a specific item chosen with “Choose…”, or automatic selection by the server address and **tags** in the item (see below).
- **Authentication profiles** (Tools → Authentication profiles) are shared logins for many sessions. They can be stored only on the PC, on the PC and in Bitwarden, or only in Bitwarden (a `RemoteHub` folder in the vault), and synced by hand or automatically.

**Getting started**

1. Install the Bitwarden CLI: `winget install Bitwarden.CLI` (or set the path to `bw.exe` in Tools → Settings).
2. Own server: Tools → Settings → “Bitwarden server”, for example `https://vault.example.com`. Leave it empty for bitwarden.com.
3. Log in: Tools → Bitwarden → “Log in to Bitwarden…”. You can use e-mail + master password (with a 2FA code: authenticator app or e-mail) or a personal API key (web vault → Settings → Security → Keys).
4. In a session's properties → Authentication, set “Password source” to **Bitwarden** and either click “Choose…” to pick an item or leave “Auto”.
5. For SSH keys: turn on the SSH agent in Bitwarden Desktop (Settings → SSH agent) and tick “Keys from the SSH agent” in the session. An optional filter by key comment picks the right key.

![Session properties: password from Bitwarden, keys from the SSH agent](docs/screenshots/session-bitwarden-dark-ru.png)

**Tags** link an item to servers automatically. Write them in the item notes, name or a custom field, separated by spaces or new lines:

| Tag | Meaning |
|---|---|
| `ssh-10.0.0.5` | any user of this host over SSH (`rdp-…`, `vnc-…`, `ftp-…`, `telnet-…` likewise) |
| `ssh-root@10.0.0.5` | exactly this user on this host |
| `rdp-CORP\admin@srv-01` | exact, with a domain |
| `user-root` | user root on any host |

An item with a matching tag is picked automatically and is shown first (★) in the item picker. Full rules: Help → Bitwarden tags.

Useful extras: Tools → Bitwarden → “Find an item…”, paste or copy a password into the terminal (Ctrl+Shift+I / U / Y; the clipboard is cleared after 30 s and kept out of clipboard history), “Save to Bitwarden” in the login window.

### Error reports

RemoteHub never sends error reports by itself. When something goes wrong, you decide whether to make a report and how to send it.

**How to make a report**

- When an error happens, a window opens with the message, a “Details” block and the buttons **Save report…**, **Copy** and **Close**. The program keeps running.
- If nothing crashed but something works wrong (a connection drops, a dialog misbehaves), use **Help → Save error report…** at any time.
- The report window lists every file of the report, and you can read each one before saving. Click **Save…** and choose where to put the zip file (the Desktop by default).
- After saving you can open the folder with the file, write an e-mail to [it@fr-services.pro](mailto:it@fr-services.pro) or open a [GitHub issue](https://github.com/kerthr/remotehub/issues/new) with the version and the error text already filled in. Attach the zip file yourself: mail and GitHub do not let a program attach it for you.

**What is in the report**

| File | Contents |
|---|---|
| `system.txt` | RemoteHub, Windows and .NET versions, interface language, installation type, screens, whether Bitwarden CLI and the SSH agent are found |
| `error.txt` | the error the report was made for (with the technical details) |
| `journal.txt` | the last 500 events: start, connections and disconnections, errors, Bitwarden commands (only the command name and result), updates |
| `error.log`, `rdp.log` | the program's error log and RDP log, if they exist |
| `update-install.log` | the installer log of the last automatic update, if there was one |
| `settings.json` | settings without the connection history, known host keys and master password keys |
| `sessions.txt` | one line per session: short id, protocol, port and which login methods are used (no names, addresses or passwords) |

**What is never in the report**

- passwords, keys, passphrases, Bitwarden data and terminal contents;
- server addresses and host names: they are removed from the journal and from every log, even in old logs;
- with the “Hide logins, e-mails, session names and the Windows user name” box (on by default), logins, e-mails, session and folder names, the PC name and the Windows user name are replaced with labels like `user-1`, `session-3`, `%USERPROFILE%`.

The event journal is kept only in memory and disappears when the program closes. It is written to a file only when you save a report.

### Usage statistics

Starting with 2.6.4, RemoteHub tells us once a day that it is in use, so we know how many people use it and which versions and systems to support. It is anonymous by design:

| Sent | Example |
|---|---|
| A random install number, made by the program itself on first start (not derived from your PC, Windows or account) | `3f9c…e21a` |
| Program version | `2.6.4` |
| Interface language | `ru` / `en` |
| Windows version | `10.0.26200` |
| Install type | `msi` / `portable` |

- **Nothing else is sent**: no server names or addresses, logins, passwords, keys, session or folder names, user or computer names, terminal contents or logs.
- **The IP address is not stored.** The server keeps the install number only as an HMAC hash with a secret key, plus the day of the first and last request (no time). Per-day activity marks are deleted after 35 days; only daily totals remain. Flood protection counts requests per address with a salt that changes every day and is then deleted.
- **When**: nothing is sent until you close the notice shown on first start; after that at most once a day, to `https://fr-services.pro/remotehub/api/ping`. The notice can show the exact request.
- **How to turn it off**: the "Don't send" button in the notice, or Help → clear "Send anonymous statistics", or `"Telemetry": false` in `settings.json`. Then the program never contacts that address.
- Error reports are not affected: they are still made only by the button and stay on your PC.

Full policy: [fr-services.pro/remotehub/privacy](https://fr-services.pro/remotehub/privacy). The server code is in [`site/`](site/).

### Building from source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) and Windows 10/11.

```powershell
cd RemoteHub-Native
dotnet build -c Release
```

The installer (MSI) is built by a script. The version is taken from `RemoteHub-Native\RemoteHubNative.csproj`; the script installs WiX Toolset 5 into the `.tools` folder if needed:

```powershell
powershell -ExecutionPolicy Bypass -File Installer\build-installer.ps1
```

The MSI is written to `Installer\out`.

### Repository layout

| Folder | Contents |
|---|---|
| `RemoteHub-Native` | current version (2.x): own terminal emulator, no WebView. Detailed description (Russian) in [RemoteHub-Native/README.md](RemoteHub-Native/README.md) |
| `RemoteHub` | first version (1.0) on WebView2 and xterm.js. No longer developed |
| `Installer` | WiX installer project and MSI build script |
| `site` | the fr-services.pro/remotehub site: landing page, privacy policy, statistics endpoint and page; `site/deploy.sh` puts it on the server |

### Contact

Complaints, suggestions, bug reports and anything else: [it@fr-services.pro](mailto:it@fr-services.pro). You can also open an [issue](https://github.com/kerthr/remotehub/issues).

### License

[MIT](LICENSE). Libraries used: SSH.NET, FluentFTP, Vortice.Windows, Microsoft.Management.Infrastructure, xterm.js (all MIT).

---

## Русский

> [!CAUTION]
> **Создано и разработано при помощи ИИ.** Проводится факт-чекинг кода командой разработчиков для устранения уязвимостей и багов, а также рефакторинга и оптимизации, что требует времени. Спасибо за ваше терпение!

Менеджер подключений для Windows в духе Xshell / MobaXterm: SSH, Telnet, RDP, VNC, SFTP, FTP/FTPS, COM-порт и локальные консоли во вкладках одного окна.

**[Скачать последнюю версию (MSI)](https://github.com/kerthr/remotehub/releases/latest)** · [Вики: как пользоваться](https://fr-services.pro/remotehub/wiki/) · [История версий](CHANGELOG.md) · [Политика обработки данных](https://fr-services.pro/remotehub/privacy?lang=ru)

### Скриншоты

Светлая тема, английский интерфейс: дерево сессий и три панели (большая справа, две слева).

![RemoteHub, светлая тема](docs/screenshots/main-light-en.png)

Тёмная тема, русский интерфейс: панели расставлены перетаскиванием вкладок.

![RemoteHub, тёмная тема](docs/screenshots/main-dark-ru.png)

### Возможности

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
- **Быстрый поиск** (Ctrl+Shift+K): наберите несколько букв имени, адреса или логина и нажмите Enter. Shift+Enter открывает SFTP, Ctrl+Enter — свойства; введённый адрес подключается сразу.
- **Jump-сервер:** сессия может идти через другую SSH-сессию («Через сервер» в свойствах), до 4 переходов, для SSH, SFTP, RDP и VNC.
- **Команды с переменными** (Инструменты → Команды, запуск — Ctrl+Shift+J): `{host}`, `{user}`, `{port}`, `{name}` и `{?Вопрос}`, который спрашивается перед отправкой; в текущую вкладку или во все терминалы.
- **SSH-ключи:** создание ключа Ed25519 или RSA, сохранение в Bitwarden как SSH-ключ (или в файл) и установка на сервер, как ssh-copy-id.
- **Подсветка вывода:** правила-регулярки окрашивают слова вроде error / warning / ok во всех терминалах (Инструменты → Подсветка вывода).
- **SFTP:** файлы с сервера открываются в любом текстовом редакторе и загружаются при сохранении, с предупреждением, если файл тем временем изменили на сервере; синхронизация папок в любую сторону с предпросмотром.
- **WSL, Docker и Kubernetes:** выберите дистрибутив WSL, запущенный контейнер или под и откройте в нём оболочку или сохраните как сессию.
- Ввод сразу во все терминалы, панель отправки команд, запись лога, поиск в терминале.
- Отрисовка через DirectWrite: лигатуры, цветные эмодзи, ссылки OSC 8. GDI оставлен запасным вариантом.
- Строка состояния: CPU, RAM, диск и uptime сервера (Linux по SSH, Windows по WinRM/DCOM).
- Bitwarden / Vaultwarden: логины и пароли через Bitwarden CLI, SSH-ключи через SSH-агент.
- Импорт из Xshell (*.xsh, профили учётных данных), MobaXterm, mRemoteNG, RDCMan, SecureCRT, PuTTY и .rdp; экспорт и импорт JSON.
- **Резервная копия:** всё (сессии с паролями, профили, настройки) в одном файле, зашифрованном паролем; восстановление с заменой или отдельной папкой (Файл → Резервная копия).
- **Общие сессии команды:** папка сессий хранится зашифрованным файлом в общем месте (Nextcloud, OneDrive, сетевая папка); все ПК с этим файлом и паролем видят одну и ту же папку. Сохранённые пароли туда не попадают.
- Светлая и тёмная тема, 6 цветовых схем терминала, полноэкранный режим.
- Русский и английский интерфейс (Вид → Язык).
- Автообновление из релизов GitHub: установщик сверяется с опубликованной суммой SHA-256 перед запуском.
- Отчёт об ошибке по кнопке (Помощь → Сохранить отчёт об ошибке…): zip-файл с логами и сведениями о системе, без паролей и адресов серверов. Сам его не отправляет — см. [Отчёт об ошибке](#отчёт-об-ошибке).
- Обезличенная статистика раз в сутки (случайный номер установки, версия, язык, версия Windows; IP не хранится), отключается одной галочкой — см. [Статистика использования](#статистика-использования).

### Установка

Скачайте `RemoteHub-<версия>-x64.msi` со страницы [Releases](https://github.com/kerthr/remotehub/releases). .NET уже внутри, доустанавливать ничего не нужно.

- При установке можно выбрать: для всех пользователей (`Program Files`, нужны права администратора) или только для себя (без прав).
- Новая версия ставится поверх старой. Сессии и настройки в `%APPDATA%\RemoteHub` не трогаются ни при обновлении, ни при удалении.
- Тихая установка: `msiexec /i RemoteHub-2.5.0-x64.msi /qn ALLUSERS=1` (для всех) или `msiexec /i RemoteHub-2.5.0-x64.msi /qn MSIINSTALLPERUSER=1 ALLUSERS=2` (для себя).

**Портативный режим:** положите пустой файл `portable.txt` рядом с `RemoteHubNative.exe`, и сессии с настройками будут храниться в подпапке `data`.

### Безопасность

- Пароли хранятся зашифрованными через Windows DPAPI. Можно дополнительно включить мастер-пароль.
- Блокировка программы (Инструменты → Блокировка программы): окно закрывается экраном блокировки при запуске, после простоя, при блокировке Windows или по Ctrl+Shift+F12, пока не введён мастер-пароль. Подключения не рвутся.
- Резервные копии и общие файлы шифруются AES-256-GCM, ключ получается из их пароля через PBKDF2-SHA256 (600 000 раундов).
- Ключи SSH-серверов и сертификаты RDP-серверов запоминаются при первом подключении. Если ключ или сертификат сменился, программа предупреждает до отправки пароля.

### Bitwarden / Vaultwarden

RemoteHub может брать логины, пароли и SSH-ключи из Bitwarden (bitwarden.com или ваш сервер Vaultwarden), а не хранить их на ПК.

**Как это работает**

- **Пароли и логины** читаются через официальный [Bitwarden CLI](https://bitwarden.com/help/cli/) (`bw`). RemoteHub сам запускает `bw`. Мастер-пароль вводится в окне RemoteHub и передаётся в `bw` через переменную окружения, а не в командной строке.
- Ключ сессии хранилища живёт **только в памяти** и сбрасывается через N минут простоя (Параметры → «Блокировать Bitwarden через», по умолчанию 15) и при закрытии программы.
- **SSH-ключи** работают через SSH-агент (Bitwarden Desktop, OpenSSH Authentication Agent, KeePassXC). Закрытый ключ не покидает хранилище: агент только подписывает запрос на вход, а Bitwarden Desktop может спрашивать подтверждение при каждом использовании.
- **Какую запись взять**, задаётся в свойствах сессии: конкретная запись (кнопка «Выбрать…») или автоматический выбор по адресу сервера и **тегам** в записи (см. ниже).
- **Профили авторизации** (Инструменты → Профили авторизации) — общие логины для многих сессий. Их можно хранить только на ПК, на ПК и в Bitwarden или только в Bitwarden (папка `RemoteHub` в хранилище) и синхронизировать вручную или автоматически.

**Как начать**

1. Установите Bitwarden CLI: `winget install Bitwarden.CLI` (или укажите путь к `bw.exe` в Инструменты → Параметры).
2. Свой сервер: Инструменты → Параметры → «Сервер Bitwarden», например `https://vault.example.ru`. Для bitwarden.com оставьте пустым.
3. Войдите: Инструменты → Bitwarden → «Войти в Bitwarden…». Можно по e-mail и мастер-паролю (с кодом 2FA из приложения или с почты) или по личному API-ключу (веб-хранилище → Настройки → Безопасность → Ключи).
4. В свойствах сессии → Аутентификация выберите «Источник пароля»: **Bitwarden**, затем нажмите «Выбрать…» или оставьте «Авто».
5. Для SSH-ключей включите SSH-агент в Bitwarden Desktop (Настройки → SSH-агент) и отметьте в сессии «Ключи из SSH-агента». Фильтр по комментарию ключа поможет выбрать нужный.

![Свойства сессии: пароль из Bitwarden, ключи из SSH-агента](docs/screenshots/session-bitwarden-dark-ru.png)

**Теги** автоматически связывают запись с серверами. Пишите их в заметках записи, в названии или в пользовательском поле, через пробел или с новой строки:

| Тег | Значение |
|---|---|
| `ssh-10.0.0.5` | любой пользователь этого хоста по SSH (`rdp-…`, `vnc-…`, `ftp-…`, `telnet-…` так же) |
| `ssh-root@10.0.0.5` | именно этот пользователь на этом хосте |
| `rdp-CORP\admin@srv-01` | точный, с доменом |
| `user-root` | пользователь root на любом хосте |

Запись с подходящим тегом выбирается автоматически и стоит первой (★) в окне выбора записи. Все правила: Помощь → Теги Bitwarden.

Ещё: Инструменты → Bitwarden → «Найти запись…», вставка и копирование пароля в терминал (Ctrl+Shift+I / U / Y; буфер очищается через 30 с и не попадает в журнал буфера обмена), «Сохранить в Bitwarden» в окне входа.

### Отчёт об ошибке

Отчёт об ошибке RemoteHub сам не отправляет. Если что-то пошло не так, вы сами решаете, делать ли отчёт и как его передать.

**Как сделать отчёт**

- При ошибке открывается окно с сообщением, блоком «Подробности» и кнопками **«Сохранить отчёт…»**, **«Скопировать»** и **«Закрыть»**. Программа продолжает работать.
- Если ничего не упало, но работает неправильно (обрывается подключение, странно ведёт себя окно), откройте **Помощь → «Сохранить отчёт об ошибке…»** в любой момент.
- В окне отчёта видны все его файлы, каждый можно прочитать до сохранения. Нажмите **«Сохранить…»** и выберите, куда положить zip-файл (по умолчанию на рабочий стол).
- После сохранения можно открыть папку с файлом, написать письмо на [it@fr-services.pro](mailto:it@fr-services.pro) или открыть [issue на GitHub](https://github.com/kerthr/remotehub/issues/new) с уже заполненными версией и текстом ошибки. Zip-файл приложите сами: почта и GitHub не дают программе сделать это за вас.

**Что входит в отчёт**

| Файл | Содержимое |
|---|---|
| `system.txt` | версии RemoteHub, Windows и .NET, язык интерфейса, тип установки, экраны, найдены ли Bitwarden CLI и SSH-агент |
| `error.txt` | ошибка, ради которой сделан отчёт (с техническими подробностями) |
| `journal.txt` | последние 500 событий: запуск, подключения и отключения, ошибки, команды Bitwarden (только название команды и результат), обновления |
| `error.log`, `rdp.log` | журнал ошибок программы и журнал RDP, если они есть |
| `update-install.log` | журнал установщика последнего автообновления, если оно было |
| `settings.json` | настройки без истории подключений, ключей известных хостов и ключей мастер-пароля |
| `sessions.txt` | по строке на сессию: короткий id, протокол, порт и какие способы входа используются (без имён, адресов и паролей) |

**Чего в отчёте не бывает никогда**

- паролей, ключей, парольных фраз, данных Bitwarden и содержимого терминалов;
- адресов серверов и имён хостов: они вычищаются из журнала и из всех логов, даже из старых;
- с галочкой «Скрыть логины, e-mail, имена сессий и имя пользователя Windows» (включена по умолчанию) логины, e-mail, имена сессий и папок, имя ПК и пользователя Windows заменяются метками вида `user-1`, `session-3`, `%USERPROFILE%`.

Журнал событий хранится только в памяти и пропадает при закрытии программы. В файл он попадает, только когда вы сохраняете отчёт.

### Статистика использования

С версии 2.6.4 RemoteHub раз в сутки сообщает, что он используется, — чтобы мы знали, сколько людей им пользуется и какие версии и системы поддерживать. Статистика обезличена с самого начала:

| Что отправляется | Пример |
|---|---|
| Случайный номер установки — программа создаёт его сама при первом запуске, он не связан с ПК, Windows или учётной записью | `3f9c…e21a` |
| Версия программы | `2.6.4` |
| Язык интерфейса | `ru` / `en` |
| Версия Windows | `10.0.26200` |
| Тип установки | `msi` / `portable` |

- **Больше ничего не отправляется**: ни имён и адресов серверов, ни логинов, паролей, ключей, имён сессий и папок, имени пользователя и компьютера, содержимого терминалов и логов.
- **IP-адрес не сохраняется.** Сервер хранит номер установки только как HMAC-хеш с секретным ключом и день первого и последнего запроса (без времени). Отметки активности по дням удаляются через 35 дней, остаются только итоговые числа за день. Защита от накрутки считает запросы с адреса с солью, которая меняется каждые сутки и потом удаляется.
- **Когда**: пока вы не закрыли уведомление, которое появляется при первом запуске, ничего не отправляется. Потом — не чаще раза в сутки, на `https://fr-services.pro/remotehub/api/ping`. В уведомлении можно посмотреть точный запрос.
- **Как отключить**: кнопка «Не отправлять» в уведомлении, или Помощь → снять галочку «Отправлять анонимную статистику», или `"Telemetry": false` в `settings.json`. После этого программа к этому адресу не обращается.
- Отчёт об ошибке это не меняет: он по-прежнему создаётся только по кнопке и остаётся на вашем ПК.

Полная политика: [fr-services.pro/remotehub/privacy](https://fr-services.pro/remotehub/privacy). Код сервера — в папке [`site/`](site/).

### Сборка из исходников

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

### Структура

| Папка | Что внутри |
|---|---|
| `RemoteHub-Native` | текущая версия (2.x): свой эмулятор терминала, без WebView. Подробное описание в [RemoteHub-Native/README.md](RemoteHub-Native/README.md) |
| `RemoteHub` | первая версия (1.0) на WebView2 и xterm.js. Больше не развивается |
| `Installer` | WiX-проект установщика и скрипт сборки MSI |
| `site` | сайт fr-services.pro/remotehub: лендинг, политика обработки данных, приём и страница статистики; `site/deploy.sh` выкладывает его на сервер |

### Контакты

Претензии, предложения, сообщения об ошибках и всё остальное: [it@fr-services.pro](mailto:it@fr-services.pro). Можно также создать [issue](https://github.com/kerthr/remotehub/issues).

### Лицензия

[MIT](LICENSE). Используемые библиотеки: SSH.NET, FluentFTP, Vortice.Windows, Microsoft.Management.Infrastructure, xterm.js (все под MIT).
