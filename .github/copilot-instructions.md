# Repository Agent Instructions

- Use .NET 11 and the solution-level `WASalesTax.sln`.
- Preserve live state-API compatibility tests and do not weaken assertions to hide failures.
- Run `dotnet restore WASalesTax.sln`, `dotnet build WASalesTax.sln -c Release --no-restore`, deterministic tests, and live tests when changing behavior.
- Keep snapshot activation atomic: never partially replace the active tax, ZIP, and address snapshot.
- When changing ingestion or deployment behavior, add focused tests and keep `/health/live` and `/health/ready` semantics explicit.
- Do not commit secrets, generated binaries, coverage output, downloaded state archives, or local cache files.
