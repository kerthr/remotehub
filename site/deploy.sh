#!/usr/bin/env bash
# Puts the site on the server: ./site/deploy.sh   (from the repository root)
# The real paths and host come from site/deploy.env (not in git; see site/deploy.env.example).
#   site/public       -> $WEB                 web files, read-only for www-data
#   docs/screenshots  -> $WEB/screenshots
#   site/opt          -> $LIB                 shared code and admin CLI, not reachable from the web
#   site/server       -> Apache conf + PHP-FPM pool (templates filled in by site/server/install.sh)
# The database and sessions live in $DATA (www-data only) and are not overwritten.
# sudo on the server asks for the password in this terminal.
set -euo pipefail
cd "$(dirname "$0")/.."
[ -f site/deploy.env ] || { echo "site/deploy.env is missing (copy site/deploy.env.example)" >&2; exit 1; }
# shellcheck disable=SC1091
. site/deploy.env
tar -czf - site/public site/opt site/server site/deploy.env docs/screenshots | ssh "$HOST" 'umask 077; cat > /tmp/rh-deploy.tgz'
ssh -t "$HOST" 'd=$(mktemp -d) && tar -xzf /tmp/rh-deploy.tgz -C "$d" && rm -f /tmp/rh-deploy.tgz && sudo bash "$d/site/server/install.sh" "$d"; rc=$?; rm -rf "$d"; exit $rc'
