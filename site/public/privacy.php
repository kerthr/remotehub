<?php
/* /remotehub/privacy — data policy of RemoteHub and of this site, in Russian and English. */
declare(strict_types=1);

$q = strtolower($_GET['lang'] ?? '');
$c = strtolower($_COOKIE['lang'] ?? '');
$lang = in_array($q, ['ru', 'en'], true) ? $q : (in_array($c, ['ru', 'en'], true) ? $c
      : (in_array(strtolower(substr($_SERVER['HTTP_ACCEPT_LANGUAGE'] ?? '', 0, 2)), ['ru', 'be', 'kk'], true) ? 'ru' : 'en'));
header('Content-Type: text/html; charset=utf-8');
header('Content-Language: ' . $lang);
header('Vary: Accept-Language, Cookie');
$ru = $lang === 'ru';
?><!doctype html>
<html lang="<?= $lang ?>">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<link rel="icon" href="/remotehub/logo.svg" type="image/svg+xml">
<link rel="icon" href="/remotehub/favicon-32.png" sizes="32x32" type="image/png">
<link rel="apple-touch-icon" href="/remotehub/apple-touch-icon.png">
<title><?= $ru ? 'RemoteHub — политика обработки данных' : 'RemoteHub — privacy policy' ?></title>
<style>
  body { margin:0; background:#0f1420; color:#e6eaf2; font:16px/1.65 "Segoe UI",system-ui,sans-serif; }
  .wrap { max-width:820px; margin:0 auto; padding:32px 18px 64px; }
  a { color:#60a5fa; } .home { display:inline-flex; align-items:center; gap:8px; font-weight:600; text-decoration:none; } .home img { display:block; } h1 { font-size:28px; margin:0 0 6px; } h2 { font-size:20px; margin:34px 0 10px; }
  .muted { color:#8b96ad; } code { background:#1b2335; padding:1px 6px; border-radius:5px; font-size:14px; }
  table { width:100%; border-collapse:collapse; margin:10px 0; font-size:15px; }
  th, td { text-align:left; padding:8px 10px; border-bottom:1px solid #26304a; vertical-align:top; }
  th { color:#8b96ad; font-weight:600; } .box { background:#171e2e; border:1px solid #26304a; border-radius:12px; padding:14px 18px; }
  nav { display:flex; justify-content:space-between; margin-bottom:28px; }
</style>
</head>
<body>
<div class="wrap">
<nav><a href="/remotehub" class="home"><img src="/remotehub/logo.svg" alt="" width="22" height="22"> RemoteHub</a><span><a href="?lang=ru">RU</a> · <a href="?lang=en">EN</a></span></nav>
<?php if ($ru): ?>
<h1>Политика обработки данных</h1>
<p class="muted">RemoteHub и сайт fr-services.pro/remotehub · редакция от 9 декабря 2026 г.</p>

<div class="box">
<p><b>Коротко.</b> Мы почти ничего не собираем. Программа раз в сутки сообщает, что она используется: случайный номер установки, версию программы, язык интерфейса и версию Windows. Ни IP-адреса, ни имени пользователя или компьютера, ни адресов серверов, логинов, паролей и содержимого сессий мы не получаем и не храним. Отправку можно выключить одной галочкой.</p>
</div>

<h2>1. Что отправляет программа RemoteHub</h2>
<p>Начиная с версии 2.6.4 программа не чаще одного раза в сутки отправляет на <code>https://fr-services.pro/remotehub/api/ping</code> такой запрос:</p>
<table>
<tr><th>Поле</th><th>Пример</th><th>Зачем</th></tr>
<tr><td>Номер установки</td><td><code>3f9c…e21a</code></td><td>32 случайных шестнадцатеричных символа. Программа создаёт их сама при первом запуске; они не связаны ни с вами, ни с компьютером, ни с Windows. Нужен, чтобы одна установка считалась один раз.</td></tr>
<tr><td>Версия программы</td><td><code>2.6.4</code></td><td>Сколько людей обновилось, какие версии ещё нужно поддерживать.</td></tr>
<tr><td>Язык интерфейса</td><td><code>ru</code> или <code>en</code></td><td>Нужен ли перевод и документация на этом языке.</td></tr>
<tr><td>Версия Windows</td><td><code>10.0.26200</code></td><td>Какие версии Windows поддерживать и на чём проверять.</td></tr>
<tr><td>Тип установки</td><td><code>msi</code> или <code>portable</code></td><td>Сколько людей пользуется портативной копией.</td></tr>
</table>
<p><b>Больше ничего не отправляется.</b> Не отправляются: имена и адреса серверов, логины, пароли, ключи, содержимое терминалов и файлов, имена сессий и папок, имя пользователя и компьютера, домен, e-mail, данные Bitwarden, журналы и отчёты об ошибках.</p>
<p><b>Когда.</b> При первом запуске программа показывает окно о статистике. До его закрытия ничего не отправляется; кнопка «Не отправлять» в этом окне выключает отправку сразу. Потом — не чаще раза в сутки, пока программа запущена.</p>
<p><b>Как отключить.</b> Меню «Помощь» → снять галочку «Отправлять анонимную статистику». Или в файле настроек <code>settings.json</code> поставить <code>"Telemetry": false</code>. После этого программа не обращается к этому адресу совсем.</p>

<h2>2. Что хранится на сервере</h2>
<ul>
<li><b>Номер установки</b> хранится не в исходном виде, а как хеш HMAC-SHA-256 с секретным ключом сервера. По записи в базе нельзя восстановить номер, который лежит на вашем ПК.</li>
<li>Для каждой установки: день первого и последнего запроса (без времени), версия программы, язык, версия Windows, тип установки.</li>
<li>Отметки «установка была активна в такой-то день» — только за последние 35 дней, потом удаляются. Дальше остаются только итоговые числа по дням: сколько установок было активно, сколько раз скачали программу с сайта.</li>
<li><b>IP-адрес не сохраняется.</b> Для защиты от накрутки сервер считает число запросов в час с одного адреса. Адрес при этом превращается в хеш с солью, которая меняется каждые сутки; соль прошлых суток удаляется, после этого хеш нельзя связать с адресом. Сами счётчики живут не дольше двух часов.</li>
</ul>
<p>Данные используются только для общей статистики проекта (сколько людей пользуется программой, какие версии и системы). Они не продаются, не передаются третьим лицам, не объединяются с другими данными и не используются для рекламы. Доступ к странице статистики есть только у владельца проекта.</p>
<p>Код, который принимает и хранит эти данные, открыт: <a href="https://github.com/kerthr/remotehub/tree/main/site">github.com/kerthr/remotehub/tree/main/site</a>.</p>

<h2>3. Другие обращения программы в сеть</h2>
<ul>
<li><b>Проверка обновлений</b> (можно выключить в меню «Помощь»): запрос к <code>api.github.com</code>, скачивание установщика с <code>github.com</code>. Эти запросы обрабатывает GitHub по своей <a href="https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement">политике конфиденциальности</a>; мы их не видим.</li>
<li><b>Bitwarden</b>: программа работает с вашим хранилищем через официальный Bitwarden CLI, напрямую с выбранным вами сервером Bitwarden или Vaultwarden. Мы эти данные не получаем.</li>
<li><b>Подключения</b> (SSH, RDP, VNC, FTP и др.) идут напрямую к вашим серверам.</li>
<li><b>Отчёт об ошибке</b> создаётся только по кнопке и сохраняется на вашем ПК. Передать его нам или нет — решаете вы.</li>
</ul>

<h2>4. Сайт fr-services.pro/remotehub</h2>
<ul>
<li>На сайте нет счётчиков посещений, аналитики, рекламы и сторонних скриптов. Версия программы на странице подставляется сервером, браузер не обращается к GitHub.</li>
<li><b>Cookie:</b> <code>lang</code> — только если вы сами выбрали язык (на год); на странице статистики — cookie сеанса для входа владельца.</li>
<li><b>Кнопка «Скачать»</b> идёт через <code>/remotehub/download</code>: сервер добавляет единицу к числу скачиваний за день и перенаправляет на файл в GitHub. О посетителе ничего не записывается (кроме того же суточного хеша для защиты от накрутки, см. выше).</li>
<li>Веб-сервер и прокси перед ним ведут технические журналы запросов, в которых может быть IP-адрес. Они нужны для работы и защиты сайта, хранятся ограниченное время и со статистикой не связываются.</li>
</ul>

<h2>5. Ваши права и связь</h2>
<p>Статистика не позволяет установить, кто вы. Если вы хотите удалить данные своей установки, пришлите номер установки (поле <code>InstallId</code> в <code>settings.json</code>) на <a href="mailto:it@fr-services.pro">it@fr-services.pro</a> — мы удалим запись. Удалить номер на своей стороне можно, удалив это поле: программа создаст новый.</p>
<p>Если политика изменится, новая редакция появится на этой странице, а изменения будут описаны в истории версий программы.</p>

<?php else: ?>
<h1>Privacy policy</h1>
<p class="muted">RemoteHub and the fr-services.pro/remotehub site · version of 9 December 2026</p>

<div class="box">
<p><b>In short.</b> We collect almost nothing. Once a day the program reports that it is in use: a random install number, the program version, the interface language and the Windows version. We do not receive or store your IP address, user or computer name, server addresses, logins, passwords or session contents. One checkbox turns it off.</p>
</div>

<h2>1. What the RemoteHub program sends</h2>
<p>Starting with version 2.6.4, at most once a day the program sends this request to <code>https://fr-services.pro/remotehub/api/ping</code>:</p>
<table>
<tr><th>Field</th><th>Example</th><th>Why</th></tr>
<tr><td>Install number</td><td><code>3f9c…e21a</code></td><td>32 random hex characters made by the program on first start; not linked to you, your computer or Windows. Counts one installation once.</td></tr>
<tr><td>Program version</td><td><code>2.6.4</code></td><td>How many people have updated, which versions still need support.</td></tr>
<tr><td>Interface language</td><td><code>ru</code> or <code>en</code></td><td>Whether translations and docs in that language are needed.</td></tr>
<tr><td>Windows version</td><td><code>10.0.26200</code></td><td>Which Windows versions to support and test on.</td></tr>
<tr><td>Install type</td><td><code>msi</code> or <code>portable</code></td><td>How many people use the portable copy.</td></tr>
</table>
<p><b>Nothing else is sent.</b> Not sent: server names and addresses, logins, passwords, keys, terminal or file contents, session and folder names, user and computer names, domain, e-mail, Bitwarden data, logs and error reports.</p>
<p><b>When.</b> On first start the program shows a window about statistics. Nothing is sent before it is closed; its "Don't send" button disables sending at once. After that — at most once a day while the program runs.</p>
<p><b>How to turn it off.</b> Help menu → clear "Send anonymous statistics". Or set <code>"Telemetry": false</code> in <code>settings.json</code>. The program then never contacts this address.</p>

<h2>2. What the server stores</h2>
<ul>
<li>The <b>install number</b> is stored only as an HMAC-SHA-256 hash with a secret server key. The number on your PC cannot be recovered from the database.</li>
<li>For each installation: the day of the first and last request (no time), program version, language, Windows version, install type.</li>
<li>"This installation was active on day X" marks — for the last 35 days only, then deleted. After that only daily totals remain: how many installations were active, how many times the program was downloaded from the site.</li>
<li><b>The IP address is not stored.</b> To protect against flooding the server counts requests per hour from one address. The address is turned into a hash with a salt that changes every day; past salts are deleted, after which the hash cannot be linked to an address. The counters themselves live no longer than two hours.</li>
</ul>
<p>The data is used only for overall project statistics (how many people use the program, which versions and systems). It is not sold, not shared with third parties, not combined with other data and not used for advertising. Only the project owner can open the statistics page.</p>
<p>The code that receives and stores this data is open: <a href="https://github.com/kerthr/remotehub/tree/main/site">github.com/kerthr/remotehub/tree/main/site</a>.</p>

<h2>3. Other network requests of the program</h2>
<ul>
<li><b>Update check</b> (can be turned off in the Help menu): a request to <code>api.github.com</code>, the installer is downloaded from <code>github.com</code>. GitHub handles these under its <a href="https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement">privacy statement</a>; we don't see them.</li>
<li><b>Bitwarden</b>: the program uses your vault through the official Bitwarden CLI, directly with the Bitwarden or Vaultwarden server you chose. We don't receive this data.</li>
<li><b>Connections</b> (SSH, RDP, VNC, FTP, etc.) go directly to your servers.</li>
<li><b>Error reports</b> are made only by the button and saved on your PC. Whether to send one to us is up to you.</li>
</ul>

<h2>4. The fr-services.pro/remotehub site</h2>
<ul>
<li>The site has no visit counters, analytics, ads or third-party scripts. The program version on the page is filled in by the server; your browser does not contact GitHub.</li>
<li><b>Cookies:</b> <code>lang</code> — only if you chose the language yourself (one year); on the statistics page — a session cookie for the owner's sign-in.</li>
<li><b>The Download button</b> goes through <code>/remotehub/download</code>: the server adds one to the day's download count and redirects to the file on GitHub. Nothing about the visitor is recorded (except the same daily hash for flood protection, see above).</li>
<li>The web server and the proxy in front of it keep technical request logs that may include the IP address. They are needed to run and protect the site, are kept for a limited time and are not linked to the statistics.</li>
</ul>

<h2>5. Your rights and contact</h2>
<p>The statistics do not identify you. To delete the data of your installation, send its install number (the <code>InstallId</code> field in <code>settings.json</code>) to <a href="mailto:it@fr-services.pro">it@fr-services.pro</a> and we will delete the record. To drop the number on your side, delete that field: the program will make a new one.</p>
<p>If this policy changes, the new version will appear on this page and the changes will be described in the program's version history.</p>
<?php endif; ?>
</div>
</body>
</html>
