<?php
/*
 * /remotehub/download — the site's download button: counts one download for today (a number only,
 * nothing about the visitor) and sends the browser to the latest MSI on GitHub.
 */
declare(strict_types=1);
require getenv('RH_LIB') . '/lib.php';   // the folder comes from the PHP-FPM pool (env[RH_LIB])

$fallback = 'https://github.com/' . RH_REPO . '/releases/latest';
$url = $fallback;
try {
    foreach (releases() as $r) { if (!empty($r['msi_url'])) { $url = $r['msi_url']; break; } }
    // bots and repeated clicks from one address count once per hour
    if (rate_ok('dl:' . ip_key('dl'), 1)) bump_daily('downloads');
} catch (Throwable $ex) {
    error_log('remotehub download: ' . $ex->getMessage());
}
if (!str_starts_with($url, 'https://github.com/')) $url = $fallback;
header('Cache-Control: no-store');
header('X-Robots-Tag: noindex');
header('Location: ' . $url, true, 302);
