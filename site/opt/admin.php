<?php
/*
 * Accounts for /remotehub/statistic. Run on the server as www-data (the owner of the database):
 *
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php add <name>        new account: password + authenticator app
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php passwd <name>     new password
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php reset-2fa <name>  new authenticator secret
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php unlock <name>     clear the lock after failed attempts
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php del <name>
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php list
 *   sudo -u www-data php8.6 /opt/remotehub/admin.php forget <InstallId>   delete one installation's statistics on request
 *
 * Passwords are typed here without echo and stored as Argon2id hashes; nothing is passed on the command line.
 */
declare(strict_types=1);
if (PHP_SAPI !== 'cli') { http_response_code(404); exit; }
require __DIR__ . '/lib.php';

function out(string $s): void { fwrite(STDOUT, $s . PHP_EOL); }
function fail(string $s): never { fwrite(STDERR, $s . PHP_EOL); exit(1); }

function ask_hidden(string $prompt): string
{
    fwrite(STDOUT, $prompt);
    $tty = posix_isatty(STDIN);
    if ($tty) shell_exec('stty -echo');
    $v = fgets(STDIN);
    if ($tty) { shell_exec('stty echo'); fwrite(STDOUT, PHP_EOL); }
    return rtrim((string)$v, "\r\n");
}

function new_password(): string
{
    $p = ask_hidden('Пароль (не меньше 12 символов): ');
    if (mb_strlen($p) < 12) fail('Слишком короткий пароль.');
    if (ask_hidden('Ещё раз: ') !== $p) fail('Пароли не совпадают.');
    return password_hash($p, PASSWORD_ARGON2ID, ARGON);
}

/** Shows the secret (and a QR code when qrencode is installed), then asks for a code to make sure it works. */
function new_totp(string $name): string
{
    $secret = base32_encode(random_bytes(20));
    $uri = 'otpauth://totp/' . rawurlencode('RemoteHub stats:' . $name) . '?secret=' . $secret . '&issuer=' . rawurlencode('RemoteHub stats') . '&algorithm=SHA1&digits=6&period=30';
    out('');
    out('Добавьте в приложение-аутентификатор (Google Authenticator, Aegis, Bitwarden, 2FAS…):');
    if (trim((string)shell_exec('command -v qrencode'))) {
        passthru('qrencode -t ANSIUTF8 ' . escapeshellarg($uri));
    }
    out('  ключ вручную: ' . trim(chunk_split($secret, 4, ' ')));
    out('');
    for ($i = 0; $i < 3; $i++) {
        fwrite(STDOUT, 'Код из приложения: ');
        $code = trim((string)fgets(STDIN));
        if (totp_match($secret, $code) !== null) return $secret;
        out('Код не подошёл (проверьте время на телефоне).');
    }
    fail('Аутентификатор не подтверждён, ничего не сохранено.');
}

function user(string $name): array
{
    $q = db()->prepare('SELECT * FROM users WHERE name = ?');
    $q->execute([$name]);
    return $q->fetch() ?: fail("Нет учётной записи «{$name}».");
}

$cmd = $argv[1] ?? '';
$name = $argv[2] ?? '';
if (!in_array($cmd, ['list', 'forget'], true) && !preg_match('/^[\p{L}\p{N}._-]{2,64}$/u', $name)) {
    fail("Использование: admin.php add|passwd|reset-2fa|unlock|del <имя>  или  admin.php list");
}
$db = db();
switch ($cmd) {
    case 'add':
        $q = $db->prepare('SELECT 1 FROM users WHERE name = ?'); $q->execute([$name]);
        if ($q->fetchColumn()) fail("«{$name}» уже есть.");
        $hash = new_password();
        $totp = new_totp($name);
        $db->prepare('INSERT INTO users(name, pass, totp, created) VALUES(?, ?, ?, ?)')->execute([$name, $hash, $totp, time()]);
        out("Готово: «{$name}» может входить на /remotehub/statistic.");
        break;
    case 'passwd':
        $u = user($name);
        $db->prepare('UPDATE users SET pass = ?, fails = 0, locked_until = 0 WHERE id = ?')->execute([new_password(), $u['id']]);
        out('Пароль изменён.');
        break;
    case 'reset-2fa':
        $u = user($name);
        $db->prepare('UPDATE users SET totp = ?, totp_last = 0 WHERE id = ?')->execute([new_totp($name), $u['id']]);
        out('Аутентификатор заменён.');
        break;
    case 'unlock':
        $u = user($name);
        $db->prepare('UPDATE users SET fails = 0, locked_until = 0 WHERE id = ?')->execute([$u['id']]);
        $db->exec('DELETE FROM login_fail');
        out('Блокировка снята.');
        break;
    case 'del':
        $u = user($name);
        $db->prepare('DELETE FROM users WHERE id = ?')->execute([$u['id']]);
        out('Удалено.');
        break;
    case 'forget':
        $id = strtolower(trim($name));
        if (!preg_match('/^[0-9a-f]{32}$/', $id)) fail('Номер установки — 32 шестнадцатеричных символа (поле InstallId в settings.json).');
        $idh = substr(hash_hmac('sha256', $id, secret('install-id')), 0, 32);
        $n = $db->prepare('DELETE FROM installs WHERE idh = ?'); $n->execute([$idh]);
        $db->prepare('DELETE FROM active WHERE idh = ?')->execute([$idh]);
        out($n->rowCount() ? 'Данные установки удалены.' : 'Такой установки в базе нет.');
        break;
    case 'list':
        foreach ($db->query('SELECT name, created, fails, locked_until FROM users ORDER BY name') as $u)
            out(sprintf('%-24s создан %s%s', $u['name'], gmdate('Y-m-d', (int)$u['created']),
                $u['locked_until'] > time() ? ', заблокирован до ' . gmdate('H:i', (int)$u['locked_until']) . ' UTC' : ''));
        break;
    default:
        fail('Неизвестная команда.');
}
