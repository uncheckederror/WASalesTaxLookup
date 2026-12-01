---
applyTo: "SalesTax/**/*.cs"
---

- Keep endpoint behavior compatible with the Washington State DOR legacy format.
- Validate effective dates with `TaxRate.IsEffectiveAt(DateTime.Now)`.
- Preserve `TryIngest*` fail-safe behavior: invalid archives or datasets return empty collections, not partial snapshots.
- Use `TaxDataSnapshotStore.TryActivate` for snapshot replacement.
