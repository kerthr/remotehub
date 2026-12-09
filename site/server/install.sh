#!/usr/bin/env bash
# Runs on the server as root (deploy.sh calls it): install.sh <unpacked folder>
# Reads the real paths from <folder>/site/deploy.env and fills them into the templates.
set -euo pipefail
src=$1
# shellcheck disable=SC1091
. "$src/site/deploy.env"
: "${WEB:?}" "${LIB:?}" "${DATA:?}" "${POOL:?}" "${PROXY:?}"
for v in "$WEB" "$LIB" "$DATA"; do [[ "$v" == /* && "$v" != */ ]] || { echo "bad path: $v" >&2; exit 1; }; done
[[ "$POOL" =~ ^[a-z0-9]+$ ]] || { echo "bad pool name" >&2; exit 1; }

fill() { sed -e "s#@WEB@#$WEB#g" -e "s#@LIB@#$LIB#g" -e "s#@DATA@#$DATA#g" -e "s#@POOL@#$POOL#g" "$1"; }

# one-time move from old locations (OLD_* in deploy.env)
if [ -n "${OLD_DATA:-}" ] && [ -f "$OLD_DATA/stats.sqlite" ] && [ ! -f "$DATA/stats.sqlite" ]; then
    systemctl stop php8.6-fpm
    install -d -o www-data -g www-data -m 700 "$DATA"
    for f in stats.sqlite stats.sqlite-wal stats.sqlite-shm; do
        [ -f "$OLD_DATA/$f" ] && mv "$OLD_DATA/$f" "$DATA/$f"
    done
    echo "moved the database"
fi

install -d -o root -g root -m 755 "$WEB" "$WEB/screenshots" "$LIB"
install -d -o www-data -g www-data -m 700 "$DATA" "$DATA/sessions"
install -o root -g root -m 644 "$src"/site/public/* "$WEB/"
install -o root -g root -m 644 "$src"/docs/screenshots/*.png "$WEB/screenshots/"
install -o root -g root -m 644 "$src"/site/opt/*.php "$LIB/"
printf "<?php\n// server-only settings for the RemoteHub site (written by install.sh)\nreturn ['proxy' => ['%s'], 'data' => '%s'];\n" "$PROXY" "$DATA" > "$LIB/config.php"
chmod 644 "$LIB/config.php"
fill "$src/site/server/apache-remotehub.conf" > /etc/apache2/conf-available/remotehub.conf
fill "$src/site/server/fpm-remotehub.conf" > "/etc/php/8.6/fpm/pool.d/$POOL.conf"
chmod 644 /etc/apache2/conf-available/remotehub.conf "/etc/php/8.6/fpm/pool.d/$POOL.conf"
[ -f /etc/php/8.6/fpm/pool.d/www.conf ] && mv /etc/php/8.6/fpm/pool.d/www.conf /etc/php/8.6/fpm/pool.d/www.conf.disabled

# old locations: remove after the move
if [ -n "${OLD_POOL:-}" ] && [ "$OLD_POOL" != "$POOL" ]; then rm -f "/etc/php/8.6/fpm/pool.d/$OLD_POOL.conf"; fi
if [ -n "${OLD_WEB:-}" ] && [ "$OLD_WEB" != "$WEB" ] && [ -d "$OLD_WEB" ]; then rm -rf "$OLD_WEB"; echo "removed old web folder"; fi
if [ -n "${OLD_LIB:-}" ] && [ "$OLD_LIB" != "$LIB" ] && [ -d "$OLD_LIB" ]; then rm -rf "$OLD_LIB"; echo "removed old code folder"; fi
if [ -n "${OLD_DATA:-}" ] && [ "$OLD_DATA" != "$DATA" ] && [ -d "$OLD_DATA" ] && [ ! -f "$OLD_DATA/stats.sqlite" ]; then rm -rf "$OLD_DATA"; echo "removed old data folder"; fi

a2enmod -q proxy_fcgi headers >/dev/null
a2enconf -q remotehub >/dev/null
php-fpm8.6 -t 2>&1 | tail -1
systemctl restart php8.6-fpm
apache2ctl configtest 2>&1 | grep -v AH00558
systemctl reload apache2
echo "installed"
