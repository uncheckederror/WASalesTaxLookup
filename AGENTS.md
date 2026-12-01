# Agent Guidance

## Repository boundaries

- Production source: `SalesTax/`
- Tests: `WASalesTax.Tests/`
- Deployment: `Dockerfile`, `docker-compose.yml`, `salestax.service`, `deploy/`, `scripts/`
- Generated artifacts: `bin/`, `obj/`, `TestResults/`, `*.zip`, downloaded `.csv`/`.txt`

Do not edit generated files or committed downloaded state archives. Change source and test files only.

## Canonical validation

Use:

```sh
dotnet restore WASalesTax.sln
dotnet build WASalesTax.sln -c Release --no-restore
dotnet test WASalesTax.Tests/WASalesTax.Tests.csproj -c Release --no-build --filter "Category!=Live"
dotnet test WASalesTax.Tests/WASalesTax.Tests.csproj -c Release --no-build --filter "Category=Live"
```

## Live tests

Live tests call Washington State DOR endpoints. Keep them intact and retry upstream outage cases once when appropriate.

## Snapshot and ingestion safety

- `TaxDataSnapshotStore` activation must be atomic.
- A failed candidate snapshot must preserve the last valid snapshot.
- `/health/live` describes process liveness.
- `/health/ready` describes snapshot readiness.
