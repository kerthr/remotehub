<?php
/*
 * RemoteHub site: shared code (outside the web root; the folder is LIB in site/deploy.env).
 *
 * Data: <DATA>/stats.sqlite (readable by www-data only; DATA comes from config.php).
 * What is stored is described in /remotehub/privacy and in the README "Usage statistics" section:
 *   - installs:   a keyed hash of the app's random install id, first and last day seen, app version,
 *                 interface language, Windows version, MSI or portable. No IP, no user or machine names.
 *   - active:     (day, install hash) for the last 35 days, to count unique users per period; older rows are deleted.
 *   - daily:      per-day totals (active installs, site downloads) kept for the charts.
 *   - ratelimit / login_fail: short-lived counters keyed by a hash of the IP with a salt that changes every day;
 *                 old salts are deleted, so the hashes can't be turned back into addresses.
 */
declare(strict_types=1);

// Server-only settings, not in the repository: config.php next to this file (written by install.sh), returning
//   ['proxy' => ['<TLS proxy in front of Apache; only it may set X-Real-IP>'], 'data' => '<data folder>']
define('RH_CONFIG', is_file(__DIR__ . '/config.php') ? (require __DIR__ . '/config.php') : []);
define('RH_PROXY', RH_CONFIG['proxy'] ?? []);
define('RH_DATA', RH_CONFIG['data'] ?? (__DIR__ . '/data'));
define('RH_DB', RH_DATA . '/stats.sqlite');
const RH_REPO  = 'kerthr/remotehub';
const RH_KEEP_ACTIVE_DAYS = 35;
const ARGON = ['memory_cost' => 65536, 'time_cost' => 3, 'threads' => 1];   // password hashing (Argon2id)

function db(): PDO
{
    static $db = null;
    if ($db) return $db;
    $db = new PDO('sqlite:' . RH_DB, null, null, [
        PDO::ATTR_ERRMODE => PDO::ERRMODE_EXCEPTION,
        PDO::ATTR_DEFAULT_FETCH_MODE => PDO::FETCH_ASSOC,
    ]);
    @chmod(RH_DB, 0600);
    $db->exec('PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;');
    $db->exec(<<<SQL
        CREATE TABLE IF NOT EXISTS meta(k TEXT PRIMARY KEY, v TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS installs(
            idh TEXT PRIMARY KEY, first_day TEXT NOT NULL, last_day TEXT NOT NULL,
            version TEXT NOT NULL, lang TEXT NOT NULL, os TEXT NOT NULL, kind TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS installs_first ON installs(first_day);
        CREATE INDEX IF NOT EXISTS installs_last ON installs(last_day);
        CREATE TABLE IF NOT EXISTS active(day TEXT NOT NULL, idh TEXT NOT NULL, PRIMARY KEY(day, idh)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS daily(day TEXT PRIMARY KEY, active INTEGER NOT NULL DEFAULT 0, downloads INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS ratelimit(k TEXT NOT NULL, hour INTEGER NOT NULL, n INTEGER NOT NULL, PRIMARY KEY(k, hour)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS users(
            id INTEGER PRIMARY KEY, name TEXT UNIQUE NOT NULL COLLATE NOCASE, pass TEXT NOT NULL, totp TEXT NOT NULL,
            totp_last INTEGER NOT NULL DEFAULT 0, fails INTEGER NOT NULL DEFAULT 0, locked_until INTEGER NOT NULL DEFAULT 0,
            created INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS login_fail(k TEXT NOT NULL, t INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS login_fail_k ON login_fail(k, t);
    SQL);
    return $db;
}

function meta_get(string $k): ?string
{
    $q = db()->prepare('SELECT v FROM meta WHERE k = ?');
    $q->execute([$k]);
    $v = $q->fetchColumn();
    return $v === false ? null : $v;
}

function meta_set(string $k, string $v): void
{
    db()->prepare('INSERT INTO meta(k, v) VALUES(?, ?) ON CONFLICT(k) DO UPDATE SET v = excluded.v')->execute([$k, $v]);
}

/** A random secret created once per server and kept in the database. */
function secret(string $name): string
{
    $v = meta_get('secret:' . $name);
    if ($v !== null) return $v;
    db()->prepare('INSERT OR IGNORE INTO meta(k, v) VALUES(?, ?)')->execute(['secret:' . $name, bin2hex(random_bytes(32))]);
    return meta_get('secret:' . $name);
}

function today(): string { return gmdate('Y-m-d'); }

/** The visitor's address: from the proxy's X-Real-IP when the request came through the proxy. */
function client_ip(): string
{
    $r = $_SERVER['REMOTE_ADDR'] ?? '';
    if (in_array($r, RH_PROXY, true)) {
        $x = trim($_SERVER['HTTP_X_REAL_IP'] ?? '');
        if (filter_var($x, FILTER_VALIDATE_IP)) return $x;
    }
    return $r;
}

/**
 * The IP as a key for counters only. The salt is random and new every day; salts of past days are deleted,
 * so after that nobody (us included) can tell which address a key belonged to.
 */
function ip_key(string $purpose): string
{
    $day = today();
    $salt = meta_get('ipsalt:' . $day);
    if ($salt === null) {
        db()->prepare('INSERT OR IGNORE INTO meta(k, v) VALUES(?, ?)')->execute(['ipsalt:' . $day, bin2hex(random_bytes(32))]);
        db()->prepare("DELETE FROM meta WHERE k LIKE 'ipsalt:%' AND k <> ?")->execute(['ipsalt:' . $day]);
        $salt = meta_get('ipsalt:' . $day);
    }
    return substr(hash_hmac('sha256', $purpose . '|' . client_ip(), $salt), 0, 32);
}

/** Hourly counter. False when the limit for this hour is used up. */
function rate_ok(string $key, int $perHour): bool
{
    $h = intdiv(time(), 3600);
    $db = db();
    $db->prepare('DELETE FROM ratelimit WHERE hour < ?')->execute([$h - 1]);
    $db->prepare('INSERT INTO ratelimit(k, hour, n) VALUES(?, ?, 1) ON CONFLICT(k, hour) DO UPDATE SET n = n + 1')->execute([$key, $h]);
    $q = $db->prepare('SELECT n FROM ratelimit WHERE k = ? AND hour = ?');
    $q->execute([$key, $h]);
    return (int)$q->fetchColumn() <= $perHour;
}

function bump_daily(string $col): void
{
    if (!in_array($col, ['active', 'downloads'], true)) throw new InvalidArgumentException($col);
    db()->prepare("INSERT INTO daily(day, $col) VALUES(?, 1) ON CONFLICT(day) DO UPDATE SET $col = $col + 1")->execute([today()]);
}

// ------------------------------------------------------------------ GitHub releases (cached)

function http_get_json(string $url): ?array
{
    $ctx = stream_context_create(['http' => [
        'timeout' => 8,
        'header' => "User-Agent: RemoteHub-site\r\nAccept: application/vnd.github+json\r\n",
        'ignore_errors' => true,
    ]]);
    $body = @file_get_contents($url, false, $ctx);
    if ($body === false) return null;
    $status = 0;
    foreach ($http_response_header ?? [] as $h) if (preg_match('#^HTTP/\S+\s+(\d+)#', $h, $m)) $status = (int)$m[1];
    if ($status !== 200) return null;
    $j = json_decode($body, true);
    return is_array($j) ? $j : null;
}

/** Releases of the app: [['tag', 'date', 'downloads', 'msi_url'], ...], newest first. Cached for 15 minutes. */
function releases(): array
{
    $cached = meta_get('cache:releases');
    $at = (int)(meta_get('cache:releases_at') ?? 0);
    if ($cached !== null && time() - $at < 900) return json_decode($cached, true) ?: [];
    $j = http_get_json('https://api.github.com/repos/' . RH_REPO . '/releases?per_page=100');
    if ($j === null) {   // GitHub unreachable: keep the old copy for a while
        if ($cached !== null) { meta_set('cache:releases_at', (string)(time() - 600)); return json_decode($cached, true) ?: []; }
        return [];
    }
    $out = [];
    foreach ($j as $r) {
        if (!empty($r['draft'])) continue;
        $dl = 0; $msi = null;
        foreach ($r['assets'] ?? [] as $a) {
            if (preg_match('/-x64\.msi$/i', $a['name'] ?? '')) { $dl += (int)($a['download_count'] ?? 0); $msi = $a['browser_download_url'] ?? null; }
        }
        $out[] = ['tag' => (string)($r['tag_name'] ?? ''), 'date' => substr((string)($r['published_at'] ?? ''), 0, 10), 'downloads' => $dl, 'msi_url' => $msi];
    }
    meta_set('cache:releases', json_encode($out));
    meta_set('cache:releases_at', (string)time());
    return $out;
}

function e(?string $s): string { return htmlspecialchars((string)$s, ENT_QUOTES | ENT_SUBSTITUTE, 'UTF-8'); }

// ------------------------------------------------------------------ TOTP (RFC 6238, SHA-1, 6 digits, 30 s)

function base32_encode(string $bin): string
{
    $alpha = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
    $bits = '';
    foreach (str_split($bin) as $c) $bits .= str_pad(decbin(ord($c)), 8, '0', STR_PAD_LEFT);
    $out = '';
    foreach (str_split($bits, 5) as $chunk) $out .= $alpha[bindec(str_pad($chunk, 5, '0'))];
    return $out;
}

function base32_decode(string $s): string
{
    $alpha = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
    $bits = '';
    foreach (str_split(strtoupper(preg_replace('/[^A-Za-z2-7]/', '', $s))) as $c) $bits .= str_pad(decbin(strpos($alpha, $c)), 5, '0', STR_PAD_LEFT);
    $out = '';
    foreach (str_split($bits, 8) as $byte) if (strlen($byte) === 8) $out .= chr(bindec($byte));
    return $out;
}

function totp_code(string $secret32, int $step): string
{
    $h = hash_hmac('sha1', pack('J', $step), base32_decode($secret32), true);
    $o = ord($h[19]) & 0x0f;
    $n = ((ord($h[$o]) & 0x7f) << 24) | (ord($h[$o + 1]) << 16) | (ord($h[$o + 2]) << 8) | ord($h[$o + 3]);
    return str_pad((string)($n % 1000000), 6, '0', STR_PAD_LEFT);
}

/** The time step the code matches (±1 step for clock drift), or null. */
function totp_match(string $secret32, string $code): ?int
{
    if (!preg_match('/^\d{6}$/', $code)) return null;
    $now = intdiv(time(), 30);
    foreach ([0, -1, 1] as $d) if (hash_equals(totp_code($secret32, $now + $d), $code)) return $now + $d;
    return null;
}
