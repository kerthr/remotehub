#!/usr/bin/env bash
# Puts the site on the server: ./site/deploy.sh [ssh-host]   (default host alias: frsite)
#   site/public       -> /var/www/fr-services/remotehub   (web root, read-only for www-data)
#   docs/screenshots  -> /var/www/fr-services/remotehub/screenshots
#   site/opt          -> /opt/remotehub                    (shared code and admin CLI, not reachable from the web)
#   site/server       -> Apache conf + PHP-FPM pool
# The database and sessions live in /var/lib/remotehub (www-data only) and are never touched here.
set -euo pipefail
cd "$(dirname "$0")/.."
host=${1:-frsite}
tar -czf - site/public site/opt site/server docs/screenshots | ssh "$host" 'cat > /tmp/remotehub-site.tgz'
ssh "$host" 'bash -s' <<'REMOTE'
set -euo pipefail
d=$(mktemp -d); trap 'rm -rf "$d" /tmp/remotehub-site.tgz' EXIT
tar -xzf /tmp/remotehub-site.tgz -C "$d"
web=/var/www/fr-services/remotehub
sudo install -d -o root -g root -m 755 "$web" "$web/screenshots" /opt/remotehub
sudo install -d -o www-data -g www-data -m 700 /var/lib/remotehub /var/lib/remotehub/sessions
sudo install -o root -g root -m 644 "$d"/site/public/* "$web/"
sudo install -o root -g root -m 644 "$d"/docs/screenshots/*.png "$web/screenshots/"
sudo install -o root -g root -m 644 "$d"/site/opt/*.php /opt/remotehub/
sudo install -o root -g root -m 644 "$d"/site/server/apache-remotehub.conf /etc/apache2/conf-available/remotehub.conf
sudo install -o root -g root -m 644 "$d"/site/server/fpm-remotehub.conf /etc/php/8.6/fpm/pool.d/remotehub.conf
# the default pool of 8.6 is not used by anything
if [ -f /etc/php/8.6/fpm/pool.d/www.conf ]; then sudo mv /etc/php/8.6/fpm/pool.d/www.conf /etc/php/8.6/fpm/pool.d/www.conf.disabled; fi
sudo php-fpm8.6 -t 2>&1 | tail -1
sudo systemctl reload php8.6-fpm || sudo systemctl restart php8.6-fpm
sudo apache2ctl configtest 2>&1 | grep -v AH00558
sudo systemctl reload apache2
echo deployed
REMOTE
