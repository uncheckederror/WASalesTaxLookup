# Operations Runbook

## Readiness

Check liveness and readiness:

```sh
curl -fsS http://127.0.0.1:5000/health/live
curl -fsS http://127.0.0.1:5000/health/ready
curl -fsS http://127.0.0.1:5000/health/status
```

## Linux systemd

Use `scripts/install-systemd.sh` for first install and `scripts/update-systemd.sh` for staged updates.

## Cache troubleshooting

- Verify cache directory ownership and write permissions.
- Inspect `/health/status` for effective quarter and archive checksums.
- If cached archives are stale, set `Ingest__RefreshIntervalHours` or clear the cache volume.

## Known live-state dependencies

The live suite depends on Washington State DOR geocoding, LOCODE, and archive endpoints. Upstream outages or archive revisions can cause live-test failures even when deterministic tests pass.

## Runtime and deployment

The application targets net11.0 and enables Runtime Async V2 centrally with
`<Features>runtime-async=on</Features>`. There is no preview flag.
Container publication remains loopback-only by default and release smoke checks must
pass both `/health/live` and `/health/ready` before publication.
