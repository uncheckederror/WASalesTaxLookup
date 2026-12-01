# Architecture

## Startup and snapshot lifecycle

1. Startup configuration is bound into `AppSettings`.
2. Tax, ZIP, and address archives are downloaded and validated.
3. A complete candidate `TaxDataSnapshot` is activated atomically.
4. `/health/live` reports process liveness.
5. `/health/ready` reports snapshot readiness.
6. Quarterly reloads validate a candidate before replacing the active snapshot.

## Lookup flow

- `/GetTaxRate` and `/AddressRates` read from the active immutable snapshot.
- Legacy 5/9/10-digit ZIP paths preserve the DOR-compatible response format.
- External geocoding and LOCODE calls are isolated behind `Endpoints.GISLookupAsync`.

## Cache flow

Configured archives are downloaded to the cache directory. Cached files are reused only within the configured refresh interval. New downloads replace cached files atomically, and retention limits remove oldest archive files.

## Component diagram

```mermaid
flowchart LR
    Client --> Proxy[Reverse Proxy]
    Proxy --> App[SalesTax ASP.NET App]
    App --> Snapshot[TaxDataSnapshot]
    App --> Health[Health Endpoints]
    App --> Geocode[Washington Geocoder]
    App --> LOCODE[Washington LOCODE]
    App --> Cache[Quarterly Archive Cache]
    Cache --> DOR[WA DOR Archives]
```
