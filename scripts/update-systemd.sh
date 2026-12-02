#!/usr/bin/env sh
set -eu

PUBLISH_DIR="${1:-./SalesTax/bin/Release/net11.0/publish}"
INSTALL_DIR="/var/www/SalesTax"
CACHE_DIR="/var/cache/salestax"
SERVICE_USER="salestax"

if [ "$(id -u)" -ne 0 ]; then
    echo "Run this updater with sudo."
    exit 1
fi
if [ ! -d "$PUBLISH_DIR" ]; then
    echo "Publish directory not found: $PUBLISH_DIR"
    exit 1
fi

systemctl stop salestax.service
BACKUP_DIR="$(mktemp -d /var/backups/salestax.XXXXXX)"
STAGING_DIR="$(mktemp -d /var/lib/salestax-staging.XXXXXX)"
cp -a "$INSTALL_DIR"/. "$BACKUP_DIR"/
cp -a "$PUBLISH_DIR"/. "$STAGING_DIR"/
(cd "$STAGING_DIR" && find . -type f -print0 | sort -z | xargs -0 sha256sum) > "$STAGING_DIR/SHA256SUMS"
chown -R "$SERVICE_USER":"$SERVICE_USER" "$STAGING_DIR"
cp -a "$STAGING_DIR"/. "$INSTALL_DIR"/
chown -R "$SERVICE_USER":"$SERVICE_USER" "$INSTALL_DIR" "$CACHE_DIR"
install -m 0644 salestax.service /etc/systemd/system/salestax.service
systemctl daemon-reload
systemctl start salestax.service
if curl -fsS --max-time 30 http://127.0.0.1:5000/health/ready >/dev/null; then
    systemctl status --no-pager salestax.service
else
    systemctl stop salestax.service
    rm -rf "$INSTALL_DIR"
    cp -a "$BACKUP_DIR" "$INSTALL_DIR"
    chown -R "$SERVICE_USER":"$SERVICE_USER" "$INSTALL_DIR" "$CACHE_DIR"
    systemctl daemon-reload
    systemctl start salestax.service
    echo "Update smoke check failed; rolled back to backup."
    exit 1
fi
