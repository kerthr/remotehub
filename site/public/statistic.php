<?php
/*
 * /remotehub/statistic — usage statistics for the project owner.
 *
 * Sign-in: name + password (Argon2id) + a code from an authenticator app (TOTP). Accounts are created on the
 * server only:  sudo -u www-data php8.6 <LIB>/admin.php add <name>   (LIB: see site/deploy.env)
 * Protection: 10 failed attempts from one address per 15 minutes; an account locks after 5 failures in a row
 * (15 minutes, doubling up to 8 hours); a TOTP code works once; one generic error message for every failure;
 * CSRF token; session cookie __Host-, Secure, HttpOnly, SameSite=Strict; 30 minutes idle / 12 hours max;
 * strict Content-Security-Policy with a nonce; no caching; noindex.
 */
declare(strict_types=1);
require getenv('RH_LIB') . '/lib.php';   // the folder comes from the PHP-FPM pool (env[RH_LIB])

const IDLE = 1800, MAXAGE = 43200, IP_FAILS = 10, IP_WINDOW = 900, LOCK_AFTER = 5;

$nonce = base64_encode(random_bytes(16));
header("Content-Security-Policy: default-src 'none'; script-src 'nonce-$nonce'; style-src 'nonce-$nonce'; img-src 'self' data:; form-action 'self'; frame-ancestors 'none'; base-uri 'none'");
header('Cache-Control: no-store');
header('X-Frame-Options: DENY');
header('X-Robots-Tag: noindex, nofollow');
header('Referrer-Policy: no-referrer');

ini_set('session.save_path', RH_DATA . '/sessions');
ini_set('session.use_strict_mode', '1');
ini_set('session.use_only_cookies', '1');
ini_set('session.gc_maxlifetime', (string)MAXAGE);
ini_set('session.gc_probability', '1');
ini_set('session.gc_divisor', '50');
session_name('__Host-rhstat');
session_set_cookie_params(['lifetime' => 0, 'path' => '/', 'secure' => true, 'httponly' => true, 'samesite' => 'Strict']);
session_start();

$self = '/remotehub/statistic';
function go(string $to): never { header('Location: ' . $to, true, 303); exit; }
function csrf(): string { return $_SESSION['csrf'] ??= bin2hex(random_bytes(32)); }
function csrf_ok(): bool { return is_string($_POST['csrf'] ?? null) && hash_equals($_SESSION['csrf'] ?? '', $_POST['csrf']); }
function logout(): void
{
    $_SESSION = [];
    session_destroy();
    setcookie(session_name(), '', ['expires' => 1, 'path' => '/', 'secure' => true, 'httponly' => true, 'samesite' => 'Strict']);
}

// ------------------------------------------------------------------ session

$user = null;
if (isset($_SESSION['uid'])) {
    $now = time();
    if ($now - ($_SESSION['seen'] ?? 0) > IDLE || $now - ($_SESSION['since'] ?? 0) > MAXAGE) { logout(); session_start(); $_SESSION['flash'] = 'Сеанс истёк, войдите снова.'; }
    else {
        $q = db()->prepare('SELECT id, name FROM users WHERE id = ?');
        $q->execute([$_SESSION['uid']]);
        $user = $q->fetch() ?: null;
        if (!$user) { logout(); session_start(); }
        else $_SESSION['seen'] = $now;
    }
}

// ------------------------------------------------------------------ actions

if (($_SERVER['REQUEST_METHOD'] ?? '') === 'POST') {
    if (!csrf_ok()) { $_SESSION['flash'] = 'Форма устарела, попробуйте ещё раз.'; go($self); }
    $act = $_POST['act'] ?? '';
    if ($act === 'logout') { logout(); go($self); }
    if ($act === 'login' && !$user) {
        $_SESSION['flash'] = login((string)($_POST['name'] ?? ''), (string)($_POST['pass'] ?? ''), trim((string)($_POST['code'] ?? '')));
        go($self);
    }
    go($self);
}

/** Returns null on success, otherwise the message to show. */
function login(string $name, string $pass, string $code): ?string
{
    $db = db();
    $now = time();
    $generic = 'Неверное имя, пароль или код.';
    $db->prepare('DELETE FROM login_fail WHERE t < ?')->execute([$now - 86400]);
    $ipk = ip_key('login');
    $q = $db->prepare('SELECT COUNT(*) FROM login_fail WHERE k = ? AND t > ?');
    $q->execute([$ipk, $now - IP_WINDOW]);
    if ((int)$q->fetchColumn() >= IP_FAILS) return 'Слишком много попыток. Подождите 15 минут.';

    $q = $db->prepare('SELECT * FROM users WHERE name = ?');
    $q->execute([mb_substr($name, 0, 64)]);
    $u = $q->fetch() ?: null;
    if ($u && (int)$u['locked_until'] > $now) { usleep(random_int(300000, 700000)); return 'Слишком много попыток. Подождите и попробуйте позже.'; }

    // the same work whether the account exists or not
    $dummy = meta_get('dummy-hash') ?? (function () { $h = password_hash(bin2hex(random_bytes(16)), PASSWORD_ARGON2ID); meta_set('dummy-hash', $h); return $h; })();
    $passOk = password_verify(mb_substr($pass, 0, 1024), $u['pass'] ?? $dummy) && $u !== null;
    $step = $passOk ? totp_match($u['totp'], $code) : null;
    if ($passOk && $step !== null && $step > (int)$u['totp_last']) {
        $db->prepare('UPDATE users SET totp_last = ?, fails = 0, locked_until = 0 WHERE id = ?')->execute([$step, $u['id']]);
        if (password_needs_rehash($u['pass'], PASSWORD_ARGON2ID, ARGON))
            $db->prepare('UPDATE users SET pass = ? WHERE id = ?')->execute([password_hash($pass, PASSWORD_ARGON2ID, ARGON), $u['id']]);
        session_regenerate_id(true);
        $_SESSION = ['uid' => (int)$u['id'], 'since' => $now, 'seen' => $now, 'csrf' => bin2hex(random_bytes(32))];
        return null;
    }
    $db->prepare('INSERT INTO login_fail(k, t) VALUES(?, ?)')->execute([$ipk, $now]);
    if ($u) {
        $fails = (int)$u['fails'] + 1;
        $lock = $fails >= LOCK_AFTER ? $now + 900 * (2 ** min($fails - LOCK_AFTER, 5)) : 0;
        $db->prepare('UPDATE users SET fails = ?, locked_until = ? WHERE id = ?')->execute([$fails, $lock, $u['id']]);
    }
    usleep(random_int(300000, 700000));
    return $generic;
}

// ------------------------------------------------------------------ page

$flash = $_SESSION['flash'] ?? null;
unset($_SESSION['flash']);
header('Content-Type: text/html; charset=utf-8');
?><!doctype html>
<html lang="ru">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="robots" content="noindex, nofollow">
<link rel="icon" href="/remotehub/logo.svg" type="image/svg+xml">
<link rel="icon" href="/remotehub/favicon-32.png" sizes="32x32" type="image/png">
<link rel="apple-touch-icon" href="/remotehub/apple-touch-icon.png">
<title>RemoteHub — статистика</title>
<style nonce="<?= $nonce ?>">
  :root { --bg:#0f1420; --card:#171e2e; --line:#26304a; --text:#e6eaf2; --muted:#8b96ad; --acc:#3b82f6; --acc2:#22c55e; --acc3:#f59e0b; }
  * { box-sizing: border-box; }
  body { margin:0; background:var(--bg); color:var(--text); font:15px/1.5 "Segoe UI",system-ui,sans-serif; }
  .wrap { max-width:1100px; margin:0 auto; padding:24px 16px 48px; }
  header { display:flex; align-items:center; justify-content:space-between; gap:12px; margin-bottom:20px; }
  h1 { font-size:22px; margin:0; } h2 { font-size:16px; margin:0 0 12px; color:var(--muted); font-weight:600; }
  .card { background:var(--card); border:1px solid var(--line); border-radius:12px; padding:18px; }
  .grid { display:grid; gap:16px; grid-template-columns:repeat(auto-fit,minmax(200px,1fr)); margin-bottom:16px; }
  .two { display:grid; gap:16px; grid-template-columns:repeat(auto-fit,minmax(320px,1fr)); margin-bottom:16px; }
  .num { font-size:30px; font-weight:700; } .lbl { color:var(--muted); font-size:13px; }
  .chart { margin-bottom:16px; } svg { width:100%; height:auto; display:block; }
  table { width:100%; border-collapse:collapse; font-size:14px; } td { padding:5px 0; border-bottom:1px solid var(--line); } td.r { text-align:right; color:var(--muted); }
  .bar { height:6px; margin-top:3px; }
  a { color:var(--acc); }
  form.login { max-width:360px; margin:12vh auto 0; display:flex; flex-direction:column; gap:12px; }
  input { background:#0b101a; color:var(--text); border:1px solid var(--line); border-radius:8px; padding:10px 12px; font:inherit; }
  button { background:var(--acc); color:#fff; border:0; border-radius:8px; padding:10px 14px; font:inherit; cursor:pointer; }
  button.ghost { background:transparent; border:1px solid var(--line); color:var(--muted); }
  .flash { background:#3b1d1d; border:1px solid #7f1d1d; color:#fecaca; border-radius:8px; padding:10px 12px; }
  .note { color:var(--muted); font-size:13px; }
  .tip { position:fixed; pointer-events:none; background:#000c; color:#fff; padding:4px 8px; border-radius:6px; font-size:12px; display:none; }
</style>
</head>
<body>
<?php if (!$user): ?>
<form class="login card" method="post" action="<?= $self ?>" autocomplete="on">
  <h1>RemoteHub · статистика</h1>
  <?php if ($flash): ?><div class="flash"><?= e($flash) ?></div><?php endif; ?>
  <input type="hidden" name="csrf" value="<?= e(csrf()) ?>">
  <input type="hidden" name="act" value="login">
  <input name="name" placeholder="Имя" autocomplete="username" required maxlength="64" autofocus>
  <input name="pass" type="password" placeholder="Пароль" autocomplete="current-password" required maxlength="1024">
  <input name="code" placeholder="Код из приложения-аутентификатора" inputmode="numeric" pattern="\d{6}" autocomplete="one-time-code" required maxlength="6">
  <button type="submit">Войти</button>
</form>
<?php else:
    $db = db();
    $days = 90;
    $from = gmdate('Y-m-d', time() - ($days - 1) * 86400);
    $since = fn(int $d) => gmdate('Y-m-d', time() - ($d - 1) * 86400);
    $one = function (string $sql, array $a = []) use ($db) { $q = $db->prepare($sql); $q->execute($a); return (int)$q->fetchColumn(); };
    $total = $one('SELECT COUNT(*) FROM installs');
    $act1 = $one('SELECT COUNT(DISTINCT idh) FROM active WHERE day >= ?', [$since(1)]);
    $act7 = $one('SELECT COUNT(DISTINCT idh) FROM active WHERE day >= ?', [$since(7)]);
    $act30 = $one('SELECT COUNT(DISTINCT idh) FROM active WHERE day >= ?', [$since(30)]);
    $new30 = $one('SELECT COUNT(*) FROM installs WHERE first_day >= ?', [$since(30)]);
    $siteDl = $one('SELECT COALESCE(SUM(downloads), 0) FROM daily');

    $series = ['new' => [], 'active' => [], 'downloads' => []];
    $q = $db->prepare('SELECT first_day d, COUNT(*) n FROM installs WHERE first_day >= ? GROUP BY first_day');
    $q->execute([$from]);
    foreach ($q as $r) $series['new'][$r['d']] = (int)$r['n'];
    $q = $db->prepare('SELECT day, active, downloads FROM daily WHERE day >= ?');
    $q->execute([$from]);
    foreach ($q as $r) { $series['active'][$r['day']] = (int)$r['active']; $series['downloads'][$r['day']] = (int)$r['downloads']; }
    $labels = [];
    for ($i = $days - 1; $i >= 0; $i--) $labels[] = gmdate('Y-m-d', time() - $i * 86400);
    $col = fn(string $k) => array_map(fn($d) => $series[$k][$d] ?? 0, $labels);

    // what the users of the last 30 days run
    $group = function (string $field) use ($db, $since) {
        $q = $db->prepare("SELECT $field k, COUNT(*) n FROM installs WHERE last_day >= ? GROUP BY $field ORDER BY n DESC LIMIT 12");
        $q->execute([$since(30)]);
        return $q->fetchAll();
    };
    $osName = function (string $v): string {
        if (!preg_match('/^(\d+)\.(\d+)\.(\d+)$/', $v, $m)) return $v;
        if ($m[1] === '10' && (int)$m[3] >= 22000) return 'Windows 11';
        if ($m[1] === '10') return 'Windows 10';
        return 'Windows ' . $m[1] . '.' . $m[2];
    };
    $osRows = [];
    foreach ($group('os') as $r) { $n = $osName($r['k']); $osRows[$n] = ($osRows[$n] ?? 0) + (int)$r['n']; }
    arsort($osRows);
    $rel = releases();
    $ghTotal = array_sum(array_column($rel, 'downloads'));

    function table(array $rows, ?callable $name = null): string
    {
        if (!$rows) return '<p class="note">Пока нет данных.</p>';
        $max = max($rows) ?: 1;
        $h = '<table>';
        foreach ($rows as $k => $n) $h .= '<tr><td>' . e($name ? $name($k) : (string)$k) . '<svg class="bar" viewBox="0 0 100 6" preserveAspectRatio="none"><rect width="' . max(1, round(100 * $n / $max)) . '" height="6" rx="2" fill="#3b82f6"/></svg></td><td class="r">' . (int)$n . '</td></tr>';
        return $h . '</table>';
    }
    $pairs = fn(array $rows) => array_combine(array_column($rows, 'k'), array_map('intval', array_column($rows, 'n'))) ?: [];
?>
<div class="wrap">
  <header>
    <h1>RemoteHub · статистика</h1>
    <form method="post" action="<?= $self ?>"><input type="hidden" name="csrf" value="<?= e(csrf()) ?>"><input type="hidden" name="act" value="logout">
      <span class="note"><?= e($user['name']) ?></span> <button class="ghost" type="submit">Выйти</button></form>
  </header>

  <div class="grid">
    <div class="card"><div class="num"><?= $total ?></div><div class="lbl">установок всего</div></div>
    <div class="card"><div class="num"><?= $new30 ?></div><div class="lbl">новых за 30 дней</div></div>
    <div class="card"><div class="num"><?= $act1 ?> / <?= $act7 ?> / <?= $act30 ?></div><div class="lbl">активных за сутки / 7 / 30 дней</div></div>
    <div class="card"><div class="num"><?= $ghTotal ?></div><div class="lbl">скачиваний MSI с GitHub (с сайта: <?= $siteDl ?>)</div></div>
  </div>

  <div class="card chart"><h2>Новые пользователи по дням (90 дней)</h2><svg id="c-new"></svg></div>
  <div class="card chart"><h2>Активные пользователи по дням</h2><svg id="c-active"></svg></div>
  <div class="card chart"><h2>Скачивания с сайта по дням</h2><svg id="c-dl"></svg></div>
  <div class="card chart"><h2>Скачивания MSI с GitHub по версиям</h2><svg id="c-rel"></svg></div>

  <div class="two">
    <div class="card"><h2>Версии (активные за 30 дней)</h2><?= table($pairs($group('version'))) ?></div>
    <div class="card"><h2>Windows</h2><?= table($osRows) ?></div>
    <div class="card"><h2>Язык интерфейса</h2><?= table($pairs($group('lang')), fn($k) => ['ru' => 'Русский', 'en' => 'English'][$k] ?? $k) ?></div>
    <div class="card"><h2>Установка</h2><?= table($pairs($group('kind')), fn($k) => ['msi' => 'MSI', 'portable' => 'Портативная'][$k] ?? $k) ?></div>
  </div>
  <p class="note">«Установка» — случайный идентификатор, который программа создаёт сама; переустановка Windows или удаление настроек дают новый.
  Программы с отключённой статистикой здесь не видны. Даты — по UTC. Что и как собирается: <a href="/remotehub/privacy">политика обработки данных</a>.</p>
</div>
<div class="tip" id="tip"></div>
<script type="application/json" id="data"><?= json_encode([
    'labels' => $labels, 'new' => $col('new'), 'active' => $col('active'), 'downloads' => $col('downloads'),
    'rel' => array_reverse(array_map(fn($r) => [$r['tag'], $r['downloads']], array_slice($rel, 0, 30))),
], JSON_HEX_TAG | JSON_HEX_AMP) ?></script>
<script nonce="<?= $nonce ?>">
  const D = JSON.parse(document.getElementById('data').textContent);
  const tip = document.getElementById('tip');
  const NS = 'http://www.w3.org/2000/svg';
  function el(tag, attrs, parent) { const x = document.createElementNS(NS, tag); for (const k in attrs) x.setAttribute(k, attrs[k]); parent && parent.appendChild(x); return x; }
  // bar chart: labels under the bars every few columns, a value on hover
  function bars(id, labels, values, color, every) {
    const svg = document.getElementById(id), W = 1000, H = 220, L = 40, B = 28, T = 10;
    svg.setAttribute('viewBox', `0 0 ${W} ${H}`);
    const max = Math.max(1, ...values), step = (W - L) / values.length, nice = Math.ceil(max / 4) * 4 || 4;
    for (let i = 0; i <= 4; i++) {
      const y = T + (H - B - T) * (1 - i / 4);
      el('line', { x1: L, x2: W, y1: y, y2: y, stroke: '#26304a' }, svg);
      el('text', { x: L - 6, y: y + 4, 'text-anchor': 'end', fill: '#8b96ad', 'font-size': 11 }, svg).textContent = Math.round(nice * i / 4);
    }
    values.forEach((v, i) => {
      const h = (H - B - T) * v / nice, x = L + i * step;
      const r = el('rect', { x: x + step * 0.15, y: H - B - h, width: Math.max(1, step * 0.7), height: Math.max(0, h), rx: 2, fill: color }, svg);
      const hit = el('rect', { x, y: T, width: step, height: H - B - T, fill: 'transparent' }, svg);
      hit.addEventListener('mousemove', e => { tip.style.display = 'block'; tip.style.left = (e.clientX + 12) + 'px'; tip.style.top = (e.clientY - 28) + 'px'; tip.textContent = labels[i] + ': ' + v; });
      hit.addEventListener('mouseleave', () => tip.style.display = 'none');
      if (i % every === 0) el('text', { x: x + step / 2, y: H - 8, 'text-anchor': 'middle', fill: '#8b96ad', 'font-size': 11 }, svg).textContent = labels[i].length === 10 ? labels[i].slice(5) : labels[i];
    });
  }
  bars('c-new', D.labels, D.new, '#3b82f6', 10);
  bars('c-active', D.labels, D.active, '#22c55e', 10);
  bars('c-dl', D.labels, D.downloads, '#f59e0b', 10);
  bars('c-rel', D.rel.map(r => r[0]), D.rel.map(r => r[1]), '#a855f7', D.rel.length > 15 ? 2 : 1);
</script>
<?php endif; ?>
</body>
</html>
