# WASalesTaxLookup
A re-implementation of the WA DOR's WA Sale Tax Rate Lookup URL interface project.

[![.NET](https://github.com/uncheckederror/WASalesTaxLookup/actions/workflows/dotnet.yml/badge.svg)](https://github.com/uncheckederror/WASalesTaxLookup/actions/workflows/dotnet.yml)
[![License](https://img.shields.io/github/license/uncheckederror/WASalesTaxLookup)](LICENSE)

**Agent discovery:** [API catalog](https://wataxlookup.acceleratenetworks.com/.well-known/api-catalog) · [OpenAPI](https://wataxlookup.acceleratenetworks.com/openapi/v1.json) · [Scalar docs](https://wataxlookup.acceleratenetworks.com/scalar/v1) · [MCP](https://wataxlookup.acceleratenetworks.com/mcp) · [LLM instructions](https://wataxlookup.acceleratenetworks.com/llms.txt) · [Agent examples](docs/AGENT_EXAMPLES.md)

# Why we built this
Getting the correct sale tax rate for ecommerce transactions in Washington State can be tricky because tax rates vary by municipality. Making this process as simple, fast, and reliable as possible is a good way to support a high-quality checkout experience.

# How we built this
The state published the source code for their current API on their website:
[Source code for the existing API](https://dor.wa.gov/washington-sales-tax-rate-library-source-code)

But this project was developed 14 years ago, as a Windows only app, and it contains a variety of functionality that isn't strictly necessary for the ecommerce use case. To leverage these opportunities for enhancement this project is a ground up re-implementation of the DOR's existing sales tax API. 

This is a .NET 10 Web API app that exposes a REST API with friendly Scalar documentation and OpenAPI 3 support. You can reuse your existing API integrations with the state's sales tax API, by simply switching in the base URL while retaining the specific HTTP route and parameters. This is because we have directly re-implemented the state's existing API to make to make switching to this stand-alone app as low-effort as possible.

Alternatively the /GetTaxRate endpoint will respond with a simplifed JSON payload containing the tax rate you need to complete your checkout process.

## MCP tool integration

The public Streamable HTTP MCP server is available at `/mcp`. It requires no API key or user authentication and exposes these read-only tools:

* `lookup_tax_rate`: look up a Washington sales tax rate; `addr` is required, `city` and `zip` are optional but at least a ZIP or city should be supplied.
* `lookup_legacy_address_rates`: call deprecated `/AddressRates.aspx` compatibility behavior; set `output` to `xml` or `text` and use `lookup_tax_rate` for new integrations.
* `get_health_status`: report liveness and snapshot readiness.
* `get_snapshot_metadata`: report effective period, source URLs, freshness, checksums, and cache retention.

Tool calls return structured JSON and set `isError`/`is_error` on validation, readiness, or upstream failures without exposing raw exception details. Machine-readable discovery is available at `/.well-known/api-catalog` and `/openapi/v1.json`.

The data required to perform sales tax rate lookups is ingested from the [DOR's data download page](https://dor.wa.gov/taxes-rates/sales-and-use-tax-rates/downloadable-database) when the application starts. A hosted snapshot reload service then checks for the latest quarter on the `Ingest__RefreshIntervalHours` schedule (24 hours by default). Reload attempts are bounded by `Ingest__RecoveryRetryAttempts`, and use `Ingest__RetryIntervalMinutes` between retries. If a reload fails or produces an invalid snapshot, the last valid snapshot remains active; restart or redeploy is not required for scheduled refreshes.
For Docker, Linux systemd, Windows service, reverse proxy, and cached archive deployment details, see [SELF_HOSTING.md](docs/SELF_HOSTING.md).

Because .NET 10 is multiplatform this project offers support for Windows and Linux. It may work on OS X, but this has not been tested.

[Read more about building this project here.](https://thomasryan.dev/2025/01/wa-sales-tax-lookup-api-new-year.html)

# How to use this API
Read through our [API docs](https://wataxlookup.acceleratenetworks.com/scalar/v1) and make some test requests.

[Documentation on the DOR's existing API](https://dor.wa.gov/taxes-rates/retail-sales-tax/destination-based-sales-tax-and-streamlined-sales-tax/wa-sales-tax-rate-lookup-url-interface) which applies to this API as well.

# How to run this locally
* Clone this repo
* Install the [latest version of .NET 10](https://dotnet.microsoft.com/download) on your system
* Open a shell in your local copy of this repo
* cd into the SalesTax folder
* Execute the "dotnet run" command
* Use a browser navigate to the localhost URL provided in the shell window
* View the interactive docs at "/scalar/v1"

# Troubleshooting
All of the data the app requires is ingested on start up. You can verify that everything is working correctly by executing a test request from the API docs. 
