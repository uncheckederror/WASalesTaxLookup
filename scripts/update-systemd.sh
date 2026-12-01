#!/usr/bin/env sh
set -eu

PUBLISH_DIR="${1:-./SalesTax/bin/Release/net10.0/publish}"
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
cp -a "$PUBLISH_DIR"/. "$INSTALL_DIR"/
chown -R "$SERVICE_USER":"$SERVICE_USER" "$INSTALL_DIR" "$CACHE_DIR"
install -m 0644 salestax.service /etc/systemd/system/salestax.service
systemctl daemon-reload
systemctl start salestax.service
systemctl status --no-pager salestax.service
