#!/usr/bin/env sh
set -eu

PUBLISH_DIR="${1:-./SalesTax/bin/Release/net11.0/publish}"
INSTALL_DIR="/var/www/SalesTax"
CACHE_DIR="/var/cache/salestax"
SERVICE_USER="salestax"

if [ "$(id -u)" -ne 0 ]; then
    echo "Run this installer with sudo."
    exit 1
fi
if [ ! -d "$PUBLISH_DIR" ]; then
    echo "Publish directory not found: $PUBLISH_DIR"
    exit 1
fi

getent group "$SERVICE_USER" >/dev/null || groupadd --system "$SERVICE_USER"
id "$SERVICE_USER" >/dev/null 2>&1 || useradd --system --gid "$SERVICE_USER" --home-dir /var/lib/salestax --shell /usr/sbin/nologin "$SERVICE_USER"

install -d -o "$SERVICE_USER" -g "$SERVICE_USER" "$INSTALL_DIR"
install -d -o "$SERVICE_USER" -g "$SERVICE_USER" "$CACHE_DIR"

STAGING_DIR="$(mktemp -d /var/lib/salestax-staging.XXXXXX)"
cp -a "$PUBLISH_DIR"/. "$STAGING_DIR"/
(cd "$STAGING_DIR" && find . -type f -print0 | sort -z | xargs -0 sha256sum) > "$STAGING_DIR/SHA256SUMS"
chown -R "$SERVICE_USER":"$SERVICE_USER" "$STAGING_DIR"
cp -a "$STAGING_DIR"/. "$INSTALL_DIR"/
chown -R "$SERVICE_USER":"$SERVICE_USER" "$INSTALL_DIR" "$CACHE_DIR"

install -m 0644 salestax.service /etc/systemd/system/salestax.service
install -d -m 0755 /etc/salestax
if [ ! -f /etc/salestax/salestax.env ]; then
    install -m 0640 /dev/null /etc/salestax/salestax.env
    chown root:"$SERVICE_USER" /etc/salestax/salestax.env
fi

systemctl daemon-reload
systemctl enable --now salestax.service
systemctl status --no-pager salestax.service
