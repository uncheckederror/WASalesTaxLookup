# Edit boundaries

- Edit source and tests for behavior changes.
- Do not edit generated `bin/`, `obj/`, `TestResults/`, downloaded ZIP/CSV/TXT files, or
  local cache directories.
- Deployment and environment changes belong in `Dockerfile`, `docker-compose.yml`,
  `salestax.service`, `deploy/`, `scripts/`, and `docs/`.
- Generated coverage reports may be recreated but should not be committed.
