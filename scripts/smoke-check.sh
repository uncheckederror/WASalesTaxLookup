#!/usr/bin/env sh
set -eu

BASE_URL="${1:-http://127.0.0.1:5000}"

LIVE="$(curl -fsS --max-time 10 "$BASE_URL/health/live")"
printf '%s' "$LIVE" | grep -q '"status":"live"' || {
    echo "Liveness check failed."
    exit 1
}

READY="$(curl -fsS --max-time 30 "$BASE_URL/health/ready")"
printf '%s' "$READY" | grep -q '"status":"ready"' || {
    echo "Readiness response is missing ready status."
    exit 1
}
printf '%s' "$READY" | grep -q '"effectivePeriod"' || {
    echo "Readiness response is missing effectivePeriod."
    exit 1
}
printf '%s' "$READY" | grep -q '"lastSuccessfulIngestUtc"' || {
    echo "Readiness response is missing lastSuccessfulIngestUtc."
    exit 1
}

MODERN="$(curl -fsS --max-time 30 "$BASE_URL/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501")"
printf '%s' "$MODERN" | grep -E -q '"locationCode"[[:space:]]*:[[:space:]]*[1-9]' || {
    echo "Modern lookup response is missing locationCode."
    exit 1
}
LEGACY="$(curl -fsS --max-time 30 "$BASE_URL/AddressRates.aspx?output=xml&addr=6500%20Linderson%20way&city=&zip=98501")"
printf '%s' "$LEGACY" | grep -q 'loccode="' || {
    echo "Legacy lookup response is missing loccode."
    exit 1
}

echo "SalesTax smoke check passed."
