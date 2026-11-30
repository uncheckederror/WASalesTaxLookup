#!/usr/bin/env sh
set -eu

BASE_URL="${1:-http://127.0.0.1:5000}"

LIVE="$(curl -fsS --max-time 10 "$BASE_URL/health/live")"
printf '%s' "$LIVE" | grep -q '"status":"live"' || {
    echo "Liveness check failed."
    exit 1
}

curl -fsS --max-time 30 "$BASE_URL/health/ready" >/dev/null
curl -fsS --max-time 30 "$BASE_URL/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501" >/dev/null

echo "SalesTax smoke check passed."
