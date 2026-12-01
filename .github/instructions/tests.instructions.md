---
applyTo: "WASalesTax.Tests/**/*.cs"
---

- Keep deterministic tests under `Category!=Live`.
- Keep state-API compatibility tests under `Category=Live`.
- Use table-driven tests for ZIP, date, parser, and startup edge cases.
- Assert HTTP status, parsed fields, and exact readiness semantics; avoid raw-byte-only assumptions.
