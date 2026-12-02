# Repository Agent Instructions

- Use .NET 11 and the solution-level `WASalesTax.sln`.
- Keep Runtime Async V2 enabled with `<Features>runtime-async=on</Features>` in `Directory.Build.props`; do not add preview feature flags.
- Keep source-generated JSON narrow to `TaxRate`; do not broaden `JsonSerializerContext` without benchmark evidence.
- Preserve live state-API compatibility tests and do not weaken assertions to hide failures.
- Run `dotnet restore WASalesTax.sln`, `dotnet format WASalesTax.sln --verify-no-changes --no-restore`, `dotnet build WASalesTax.sln -c Release --no-restore`, deterministic tests, live tests, and package/deployment validation when changing behavior.
- Keep README, `docs/*.md`, `llms.txt`, and `docs/index.html` aligned with net11.0 endpoints and behavior.
- Keep snapshot activation atomic: never partially replace the active tax, ZIP, and address snapshot.
- When changing ingestion or deployment behavior, add focused tests and keep `/health/live` and `/health/ready` semantics explicit.
- Do not commit secrets, generated binaries, coverage output, downloaded state archives, or local cache files.
