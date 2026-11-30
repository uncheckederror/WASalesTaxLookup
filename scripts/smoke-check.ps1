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

$lookup = Invoke-RestMethod -Uri "$BaseUrl/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501" -TimeoutSec 30
if ($null -eq $lookup.LocationCode -or $lookup.LocationCode -le 0) {
    throw "Lookup smoke check returned no location code."
}

Write-Output "SalesTax smoke check passed."
