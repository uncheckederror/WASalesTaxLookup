# Self-Hosting WASalesTaxLookup

The application publishes readiness and liveness endpoints:

- `GET /health/live` always reports process liveness.
- `GET /health/ready` returns 200 only after all required datasets are ingested.
- `GET /health/status` exposes ingested quarter, effective period, source URLs, and last-success time.

## Docker

Copy `.env.example` to `.env`, adjust values if needed, and start:

```sh
docker compose up --build -d
```

The API listens on loopback port `5000` by default. Compose publishes only
`127.0.0.1:${SALESTAX_PORT:-5000}` to avoid exposing the container directly;
put Nginx or Caddy in front for external TLS.
Quarterly archives are stored in the `salestax-cache` volume and may be refreshed every
`RefreshIntervalHours`.

The runtime uses .NET 11 Runtime Async V2 through
`<Features>runtime-async=on</Features>` in `Directory.Build.props`. Geocoding and LOCODE
upstream calls use a named resilient `HttpClient` and cancellation is propagated through
MCP, HTTP, reload, cache, and archive I/O paths.

To check readiness:

```sh
curl -fsS http://127.0.0.1:5000/health/ready
```

## Environment variables

ASP.NET Core environment variables use double underscores for nested settings:

| Variable | Default | Purpose |
|---|---|---|
| `ASPNETCORE_URLS` | `http://0.0.0.0:5000` | Kestrel listener |
| `EnableLegacy` | `true` | Enables the legacy `/AddressRates.aspx` route |
| `ConnectionStrings__BaseDataUrl` | Washington State DOR data directory | Source for ZIP archives |
| `ConnectionStrings__GeocodingServiceBaseURL` | Washington State geocoder | Address geocoding service |
| `ConnectionStrings__LOCODELookupBaseURL` | Washington State LOCODE service | Coordinate-to-LOCODE lookup |
| `Ingest__CacheDirectory` | empty | Optional persistent archive cache directory |
| `Ingest__RefreshIntervalHours` | `24` | Maximum archive cache age |
| `Ingest__UsePreIngestedArchives` | `true` | Use valid cached archives if refresh fails |
| `Ingest__StartupRetryAttempts` | `3` | Bounded startup ingestion retry attempts |
| `Ingest__RecoveryRetryAttempts` | `3` | Bounded quarterly reload retry attempts |
| `Ingest__RetryIntervalMinutes` | `5` | Delay between bounded ingestion retries |
| `Ingest__RetentionArchiveCount` | `6` | Maximum cached archives retained |
| `Ingest__RetentionMaxBytes` | `2147483648` | Maximum cache size in bytes |

Environment variables override `appsettings.json` values.

## Linux systemd

Install the published files under `/var/www/SalesTax`, copy `salestax.service` to
`/etc/systemd/system/salestax.service`, and create `/etc/salestax/salestax.env` with
environment overrides if needed.

```sh
sudo systemctl daemon-reload
sudo systemctl enable --now salestax.service
sudo systemctl status salestax.service
```

The unit uses `http://127.0.0.1:5000` by default. An environment file or systemd
drop-in can override `ASPNETCORE_URLS`.

The service runs as the dedicated `salestax` system account. Create and start it with:

```sh
sudo scripts/install-systemd.sh ./SalesTax/bin/Release/net11.0/publish
```

For later releases:

```sh
sudo scripts/update-systemd.sh ./SalesTax/bin/Release/net11.0/publish
```

Create `/var/cache/salestax` and `/var/www/SalesTax`, grant ownership to `salestax`,
and ensure the environment file at `/etc/salestax/salestax.env` is readable only
by root and the service account.

## Windows service

Publish the app for `win-x64`, install it under `C:\Services\SalesTax`, and configure
an environment service with `ASPNETCORE_URLS=http://127.0.0.1:5000`.
The service should start `SalesTax.exe` and use `C:\Services\SalesTax` as its working directory.
For production Windows hosting, use NSSM or Windows Service tooling and point it at the
published executable.

## Reverse proxies

Samples are provided in `deploy/nginx/salestax.conf` and `deploy/caddy/Caddyfile`.
The app should be available only on loopback and the reverse proxy should terminate TLS.

For Nginx with Let's Encrypt, install Certbot and the Nginx plugin, then obtain a
certificate:

```sh
sudo certbot --nginx -d salestax.example.com
```

Caddy can obtain and renew certificates automatically. Replace
`salestax.example.com` in `deploy/caddy/Caddyfile`, copy it to `/etc/caddy/Caddyfile`,
and start Caddy.
