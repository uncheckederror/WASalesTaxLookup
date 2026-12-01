param(
    [string]$BaseUrl = "http://127.0.0.1:5000"
)

$live = Invoke-RestMethod -Uri "$BaseUrl/health/live" -TimeoutSec 10
if ($live.status -ne "live") {
    throw "Liveness check failed."
}

$readyResponse = Invoke-WebRequest -Uri "$BaseUrl/health/ready" -TimeoutSec 30
if ($readyResponse.StatusCode -ne 200) {
    throw "Readiness check failed with HTTP $($readyResponse.StatusCode)."
}
if ($readyResponse.Content -notmatch '"status":"ready"' -or
    $readyResponse.Content -notmatch '"effectivePeriod"' -or
    $readyResponse.Content -notmatch '"lastSuccessfulIngestUtc"') {
    throw "Readiness response omitted freshness fields."
}

$lookup = Invoke-RestMethod -Uri "$BaseUrl/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501" -TimeoutSec 30
if ($null -eq $lookup.LocationCode -or $lookup.LocationCode -le 0) {
    throw "Lookup smoke check returned no location code."
}

$legacyResponse = Invoke-WebRequest -Uri "$BaseUrl/AddressRates.aspx?output=xml&addr=6500%20Linderson%20way&city=&zip=98501" -TimeoutSec 30
if ($legacyResponse.StatusCode -ne 200 -or
    $legacyResponse.Content -notmatch 'loccode="' -or
    $legacyResponse.Content -notmatch 'code="') {
    throw "Legacy lookup smoke check returned an invalid contract."
}

Write-Output "SalesTax smoke check passed."
