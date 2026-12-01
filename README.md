# WASalesTaxLookup

WASalesTaxLookup is a .NET 10 web API for looking up Washington State sales tax rates for addresses and ZIP codes. It provides a modern JSON endpoint, compatibility endpoints for existing DOR integrations, interactive API documentation, and machine-readable discovery for agents and MCP clients.

[![.NET](https://github.com/uncheckederror/WASalesTaxLookup/actions/workflows/dotnet.yml/badge.svg)](https://github.com/uncheckederror/WASalesTaxLookup/actions/workflows/dotnet.yml)
[![License](https://img.shields.io/github/license/uncheckederror/WASalesTaxLookup)](LICENSE)

## Agent and API discovery

- [API catalog](https://wataxlookup.acceleratenetworks.com/.well-known/api-catalog)
- [OpenAPI document](https://wataxlookup.acceleratenetworks.com/openapi/v1.json)
- [Scalar API reference](https://wataxlookup.acceleratenetworks.com/scalar/v1)
- [MCP server](https://wataxlookup.acceleratenetworks.com/mcp)
- [LLM instructions](https://wataxlookup.acceleratenetworks.com/llms.txt)
- [Agent lookup examples](docs/AGENT_EXAMPLES.md)

The service uses a public/no-authentication API. The HTTP interface is documented in OpenAPI, and the MCP server exposes read-only lookup, health, and snapshot metadata tools.

## Endpoints

### Modern API

| Method | Path | Purpose |
| --- | --- | --- |
| `GET` | `/GetTaxRate` | Return the effective sales tax rate for a Washington address. |
| `GET` | `/health/live` | Report process liveness. |
| `GET` | `/health/ready` | Report whether the active tax snapshot is ready. |
| `GET` | `/health/status` | Return snapshot freshness and source metadata. |
| `GET` | `/metrics` | Expose Prometheus text-format counters and lookup metrics. |
| `GET` | `/openapi/v1.json` | Return the OpenAPI document. |
| `GET` | `/scalar/v1` | Open the interactive Scalar API reference. |

Example:

```text
GET /GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501
```

### Legacy compatibility

These endpoints are deprecated for new integrations. Use `/GetTaxRate` when possible.

| Method | Path | Compatibility behavior |
| --- | --- | --- |
| `GET` | `/AddressRates.aspx` | DOR-style XML or text response format. |
| `GET` | `/AddressRates` | Legacy address lookup compatibility. |
| `GET` | `/PreciseRate` | Legacy precise lookup compatibility, including `zipPlus4` precision. |

## Snapshot refresh behavior

On startup, the application downloads or loads cached Washington tax archives and activates a complete candidate snapshot before reporting ready. A hosted reload service checks for newer archives every `Ingest__RefreshIntervalHours` (24 hours by default).

Reloads use:

- `Ingest__RecoveryRetryAttempts` for bounded recovery retries.
- `Ingest__RetryIntervalMinutes` for retry spacing.
- Atomic snapshot activation after archive, quarter, effective-date, checksum, and required-dataset validation.

A failed or invalid reload preserves the last valid active snapshot. Restarting or redeploying is not required for scheduled refreshes.

## Quick start

### .NET 10

Requirements:

- .NET 10 SDK
- Network access to the configured Washington State DOR and GIS endpoints

```powershell
dotnet restore WASalesTax.sln
dotnet run --project SalesTax/SalesTax.csproj
```

Open `http://localhost:5000/scalar/v1` unless the application is configured with a different URL.

### Docker

The Compose service publishes only on the loopback host interface by default.

```powershell
docker compose up --build
```

Then open `http://127.0.0.1:5000/scalar/v1`.

For production settings and deployment options, see [docs/SELF_HOSTING.md](docs/SELF_HOSTING.md).

## MCP tooling

The public Streamable HTTP MCP server is available at `/mcp`. It requires no API key or bearer token and exposes read-only tools:

- `lookup_tax_rate`: look up a Washington State tax rate.
- `lookup_legacy_address_rates`: call the deprecated DOR compatibility format.
- `get_health_status`: report liveness/readiness information.
- `get_snapshot_metadata`: report effective period, source URLs, checksums, freshness, and cache retention.

See [docs/AGENT_EXAMPLES.md](docs/AGENT_EXAMPLES.md) for address-to-rate and batch lookup examples.

## Lookup caching

Successful geocoding, LOCODE, and final lookup results use bounded in-memory caches with short configurable TTLs. Final lookup cache keys include normalized address/ZIP, the UTC effective date, snapshot quarter/period, and snapshot reload identity.

Malformed input, not-ready responses, upstream failures, and not-found responses are not cached.

## Documentation

- [Architecture](docs/ARCHITECTURE.md)
- [Agent examples](docs/AGENT_EXAMPLES.md)
- [Validation](docs/VALIDATION.md)
- [Runbook](docs/RUNBOOK.md)
- [Self-hosting](docs/SELF_HOSTING.md)
- [Fixture boundaries](docs/FIXTURES.md)
- [Edit boundaries](docs/EDIT_BOUNDARIES.md)
- [Contributing](CONTRIBUTING.md)

## DOR source

This implementation follows the Washington State Department of Revenue sales tax lookup interface: [DOR lookup URL interface](https://dor.wa.gov/taxes-rates/retail-sales-tax/destination-based-sales-tax-and-streamlined-sales-tax/wa-sales-tax-rate-lookup-url-interface).
