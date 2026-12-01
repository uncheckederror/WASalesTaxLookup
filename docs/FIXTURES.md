# Fixtures and external boundaries

Deterministic fixtures live beside the tests and use local HTTP listeners for archive
downloads. Live tests in `RemoteDependencies.cs` exercise Washington State DOR endpoints
and are intentionally excluded from deterministic test runs.

Do not cache live endpoint responses in committed fixtures. Add new fixed expected values
only when they are stable, and represent upstream state data changes with semantic field
assertions rather than raw full-response strings.
