# Validation

Canonical Windows validation:

```powershell
.\scripts\validate.ps1
```

Canonical Linux/macOS validation:

```sh
./scripts/validate.sh
```

Deterministic-only validation:

```powershell
.\scripts\validate.ps1 -NoLive
```

Deployment validation:

```sh
docker compose config
docker build -t salestax:dev .
./scripts/smoke-check.sh
```

Package vulnerability gate:

```sh
dotnet list WASalesTax.sln package --vulnerable --include-transitive
```

Release validation gates:

- Restore and Release build.
- Format verification.
- Deterministic tests with `Category!=Live`.
- Live Washington State DOR compatibility tests with `Category=Live`.
- NuGet vulnerability audit.
- Linux and Windows publish.
- Docker Compose validation and liveness/readiness smoke.
- Artifact checksums and container SBOM/provenance.

Runtime Async V2 is enabled centrally in `Directory.Build.props` with
`<Features>runtime-async=on</Features>`. It does not require an
`EnablePreviewFeatures` property.
