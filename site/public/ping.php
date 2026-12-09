<?php
/*
 * POST /remotehub/api/ping — the app's anonymous "I'm in use" signal, at most once a day.
 *
 * Body (JSON, nothing else is accepted):
 *   {"id": "<32 hex: random install id made by the app>", "v": "2.6.4", "lang": "ru|en",
 *    "os": "10.0.26200", "kind": "msi|portable"}
 *
 * The id is stored only as a keyed hash (HMAC with a secret that never leaves this server).
 * The IP address is not stored: it is used for flood protection only, as a key whose salt changes daily.
 */
declare(strict_types=1);
require getenv('RH_LIB') . '/lib.php';   // the folder comes from the PHP-FPM pool (env[RH_LIB])

header('Content-Type: application/json');
header('Cache-Control: no-store');
header('X-Robots-Tag: noindex');

function done(int $code, array $body): never { http_response_code($code); echo json_encode($body); exit; }

if (($_SERVER['REQUEST_METHOD'] ?? '') !== 'POST') done(405, ['error' => 'POST only']);
$raw = file_get_contents('php://input', false, null, 0, 1024);
$j = json_decode((string)$raw, true);
if (!is_array($j)) done(400, ['error' => 'bad json']);

$id   = strtolower((string)($j['id'] ?? ''));
$v    = (string)($j['v'] ?? '');
$lang = (string)($j['lang'] ?? '');
$os   = (string)($j['os'] ?? '');
$kind = (string)($j['kind'] ?? '');
if (!preg_match('/^[0-9a-f]{32}$/', $id)
    || !preg_match('/^\d{1,3}\.\d{1,3}\.\d{1,4}$/', $v)
    || !in_array($lang, ['ru', 'en'], true)
    || !preg_match('/^\d{1,2}\.\d{1,2}\.\d{1,6}$/', $os)
    || !in_array($kind, ['msi', 'portable'], true)) done(400, ['error' => 'bad fields']);

try {
    if (!rate_ok('ping:' . ip_key('ping'), 30)) done(429, ['error' => 'too many']);

    $db = db();
    $idh = substr(hash_hmac('sha256', $id, secret('install-id')), 0, 32);
    $day = today();
    $db->beginTransaction();
    $db->prepare('INSERT INTO installs(idh, first_day, last_day, version, lang, os, kind) VALUES(?, ?, ?, ?, ?, ?, ?)
                  ON CONFLICT(idh) DO UPDATE SET last_day = excluded.last_day, version = excluded.version,
                  lang = excluded.lang, os = excluded.os, kind = excluded.kind')
       ->execute([$idh, $day, $day, $v, $lang, $os, $kind]);
    $ins = $db->prepare('INSERT OR IGNORE INTO active(day, idh) VALUES(?, ?)');
    $ins->execute([$day, $idh]);
    if ($ins->rowCount() > 0) bump_daily('active');
    // usage days older than 35 days are not needed: the daily totals stay
    $db->prepare('DELETE FROM active WHERE day < ?')->execute([gmdate('Y-m-d', time() - RH_KEEP_ACTIVE_DAYS * 86400)]);
    $db->commit();
} catch (Throwable $ex) {
    error_log('remotehub ping: ' . $ex->getMessage());
    done(500, ['error' => 'server']);
}
done(200, ['ok' => true]);
