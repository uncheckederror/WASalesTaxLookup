# Contributing

## Setup

```sh
dotnet restore WASalesTax.sln
make build
```

## Validation

Run deterministic tests, live compatibility tests, build, and vulnerability checks:

```sh
make test
make live-test
make build
dotnet list WASalesTax.sln package --vulnerable --include-transitive
```

Live tests require access to Washington State DOR endpoints and may vary with upstream state data.

## Deployment validation

```sh
docker compose config
docker build -t salestax:dev .
./scripts/smoke-check.sh
```
