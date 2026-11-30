using System.Collections.Frozen;
using SalesTax.Models;

namespace SalesTax.Models;

public sealed record TaxDataSnapshot(
    FrozenDictionary<int, TaxRate> TaxRates,
    FrozenSet<ShortZip> ZipCodes,
    FrozenSet<AddressRange> AddressRanges,
    bool EnableLegacy = false);

public sealed class TaxDataSnapshotStore
{
    private readonly object sync = new();
    private TaxDataSnapshot snapshot = new(
        new Dictionary<int, TaxRate>().ToFrozenDictionary(),
        new ShortZip[] { }.ToFrozenSet(),
        new AddressRange[] { }.ToFrozenSet());

    public TaxDataSnapshot Current
    {
        get
        {
            lock (sync)
            {
                return snapshot;
            }
        }
    }

    public bool IsReady
    {
        get
        {
            lock (sync)
            {
                return isReady;
            }
        }
    }

    private bool isReady;

    public void Activate(TaxDataSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        lock (sync)
        {
            snapshot = candidate;
            isReady = true;
        }
    }

    public bool TryActivate(TaxDataSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        lock (sync)
        {
            if (candidate.TaxRates.Count == 0)
            {
                return false;
            }
            if (candidate.EnableLegacy &&
                (candidate.ZipCodes.Count == 0 || candidate.AddressRanges.Count == 0))
            {
                return false;
            }

            snapshot = candidate;
            isReady = true;
            return true;
        }
    }
}
