<?php
/*
 * RemoteHub landing page with the language chosen by the visitor's country.
 * Serves index.html from the same folder, so the page itself exists only once.
 *
 * Order: ?lang=ru|en in the address → the choice saved in a cookie → the visitor's country
 * → the browser language → English. The visitor's IP address is not stored or logged by this script.
 *
 * Where the country comes from (the first one available):
 *   - Cloudflare: the CF-IPCountry header (Network → IP Geolocation, on by default);
 *   - nginx / Apache GeoIP modules: GEOIP_COUNTRY_CODE, GEOIP2_COUNTRY_CODE, MM_COUNTRY_CODE;
 *   - a proxy that sets X-Country-Code;
 *   - the PHP geoip extension, if installed.
 * Without any of them the browser language decides.
 */

require getenv('RH_LIB') . '/lib.php';   // the folder comes from the PHP-FPM pool (env[RH_LIB])

const RU_COUNTRIES = ['RU', 'BY', 'KZ', 'KG'];   // countries that get Russian by default

function visitor_country(): ?string
{
    foreach (['HTTP_CF_IPCOUNTRY', 'GEOIP_COUNTRY_CODE', 'GEOIP2_COUNTRY_CODE', 'MM_COUNTRY_CODE', 'HTTP_X_COUNTRY_CODE'] as $k) {
        $v = strtoupper(trim($_SERVER[$k] ?? ''));
        if (preg_match('/^[A-Z]{2}$/', $v) && $v !== 'XX' && $v !== 'T1') return $v;   // XX unknown, T1 Tor
    }
    if (function_exists('geoip_country_code_by_name') && !empty($_SERVER['REMOTE_ADDR'])) {
        $v = @geoip_country_code_by_name($_SERVER['REMOTE_ADDR']);
        if ($v) return strtoupper($v);
    }
    return null;
}

function browser_wants_russian(): bool
{
    // the first language in Accept-Language, e.g. "ru-RU,ru;q=0.9,en;q=0.8"
    $first = strtolower(substr(trim($_SERVER['HTTP_ACCEPT_LANGUAGE'] ?? ''), 0, 2));
    return in_array($first, ['ru', 'be', 'kk'], true);
}

function pick_language(): array
{
    $q = strtolower($_GET['lang'] ?? '');
    if ($q === 'ru' || $q === 'en') return [$q, 'query'];
    $c = strtolower($_COOKIE['lang'] ?? '');
    if ($c === 'ru' || $c === 'en') return [$c, 'cookie'];
    $country = visitor_country();
    if ($country !== null) return [in_array($country, RU_COUNTRIES, true) ? 'ru' : (browser_wants_russian() ? 'ru' : 'en'), 'country'];
    return [browser_wants_russian() ? 'ru' : 'en', 'browser'];
}

[$lang, $source] = pick_language();
if ($source === 'query') {
    setcookie('lang', $lang, ['expires' => time() + 365 * 86400, 'path' => '/', 'samesite' => 'Lax', 'secure' => true]);
}

$html = @file_get_contents(__DIR__ . '/index.html');
if ($html === false) { http_response_code(500); exit('index.html not found'); }

// the latest version from GitHub, cached on the server: the visitor's browser does not talk to GitHub
$ver = '';
try { $ver = releases()[0]['tag'] ?? ''; } catch (Throwable $ex) {}
$html = str_replace('<small id="ver"></small>', '<small id="ver">' . e($ver) . '</small>', $html);

// the language is set in the page before it reaches the browser: no flash of the other language,
// and search engines see the right title and description
$html = preg_replace('/<html lang="[a-z]+">/', '<html lang="' . $lang . '" data-server-lang="' . $lang . '">', $html, 1);
if ($lang === 'en') {
    $html = preg_replace('#<title>.*?</title>#s', '<title>RemoteHub — connection manager for Windows</title>', $html, 1);
    $html = preg_replace('#<meta name="description" content="[^"]*">#',
        '<meta name="description" content="RemoteHub: SSH, RDP, VNC, SFTP, FTP, Telnet, serial port and local consoles in tabs of one window. Free and open source.">', $html, 1);
}

header('Content-Type: text/html; charset=utf-8');
header('Content-Language: ' . $lang);
// caches must keep separate copies per country / browser language / cookie
header('Vary: Accept-Language, CF-IPCountry, Cookie');
echo $html;
