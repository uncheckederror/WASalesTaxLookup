---
applyTo: "{Dockerfile,docker-compose.yml,salestax.service,scripts/**,.github/workflows/**,deploy/**,docs/**}"
---

- Keep loopback publication as the default; do not expose container ports directly unless explicitly configured.
- Preserve environment-variable override paths and systemd cache ownership.
- CI deployment gates must build, validate Compose, and smoke test liveness/readiness before release artifacts publish.
