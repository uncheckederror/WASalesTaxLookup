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
