# Agent Examples

## Address-to-tax-rate lookup

Use the modern public endpoint:

```text
GET /GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501
```

Representative result shape:

```json
{
  "name": "Olympia",
  "locationCode": 1726,
  "state": 0.065,
  "local": 0.019,
  "rta": 0,
  "rate": 0.084,
  "effectiveDate": "2026-01-01T00:00:00",
  "expirationDate": "2026-03-31T00:00:00"
}
```

The `addr` parameter must contain a house number and street name. Supply `city`, `zip`, or both. Do not include unit, apartment, or office numbers.

For MCP clients, call:

```json
{
  "name": "lookup_tax_rate",
  "arguments": {
    "addr": "6500 Linderson Way",
    "city": "Olympia",
    "zip": "98501"
  }
}
```

## Batch lookup

There is no server-side batch endpoint. Iterate over addresses in the calling agent or client and issue one public request or MCP tool call per address:

```json
[
  {"addr":"6500 Linderson Way","city":"Olympia","zip":"98501"},
  {"addr":"4415 31st Avenue West","city":"Seattle","zip":"98199"},
  {"addr":"18404 Doctor Joe Road","zip":"98257"}
]
```

Aggregate successful JSON results locally. Apply bounded concurrency and rate-limit awareness even though the service itself does not currently enforce an application-level rate limit.

## Malformed input

Blank or malformed address input returns HTTP 400:

```text
GET /GetTaxRate?addr=&city=&zip=
```

An invalid 5-digit ZIP format or an unknown address also produces a validation or lookup HTTP 400. MCP calls return `isError=true` with a structured `invalid_input` or `lookup_failed` error code.

## Geocoding fallback

The lookup first geocodes the address exactly as supplied. If the geocoder returns no candidates, it retries with an abbreviated street form, such as `Avenue` to `Ave` or `Doctor` to `Dr`. An upstream geocoding or LOCODE failure is safely mapped to HTTP 500; MCP returns `upstream_failure`.

## Service not ready

Before snapshot ingestion completes or if required datasets cannot be ingested, lookup endpoints return HTTP 503 with a problem response:

```json
{
  "status": 503,
  "title": "Service not ready",
  "detail": "Required tax datasets have not been ingested successfully."
}
```

MCP agents should call `get_health_status` first or check `/health/ready`. MCP lookup tools return `not_ready` until the snapshot becomes ready.

## Quarterly refresh

The service loads Washington tax archives during startup and reloads the active snapshot on a quarterly refresh cadence. Cached archives and bounded retries are used to preserve availability. A failed reload leaves the last valid snapshot active; `/health/status` and `get_snapshot_metadata` expose the effective period and last successful ingest timestamp.

## Legacy compatibility

`/AddressRates.aspx` is deprecated. XML is available with `output=xml`; text/HTML is available otherwise. Use `/GetTaxRate` for new integrations.

The route is enabled only when `EnableLegacy=true` (the default). It is not a modern API route.
