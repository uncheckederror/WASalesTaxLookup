using System.Collections.Frozen;
using SalesTax.Models;

namespace SalesTax.Models;

public sealed record TaxSnapshotMetadata(
    string IngestedQuarter,
    string EffectivePeriod,
    string? TaxRatesSourceUrl,
    string? ZipCodesSourceUrl,
    string? AddressRangesSourceUrl,
    DateTimeOffset LastSuccessfulIngestUtc,
    Dictionary<string, string>? ArchiveChecksums = null,
    long RetainedCacheBytes = 0);

public sealed record TaxDataSnapshot(
    FrozenDictionary<int, TaxRate> TaxRates,
    FrozenSet<ShortZip> ZipCodes,
    FrozenSet<AddressRange> AddressRanges,
    bool EnableLegacy = false,
    TaxSnapshotMetadata? Metadata = null);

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
        TryActivate(candidate);
    }

    public bool TryActivate(TaxDataSnapshot candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        lock (sync)
        {
            if (candidate.Metadata is not null)
            {
                if (candidate.Metadata.LastSuccessfulIngestUtc == default)
                {
                    return false;
                }
                if (string.IsNullOrWhiteSpace(candidate.Metadata.IngestedQuarter)
                    || !candidate.Metadata.IngestedQuarter.StartsWith('Q')
                    || candidate.Metadata.IngestedQuarter.Length != 6)
                {
                    return false;
                }
                if (candidate.Metadata.RetainedCacheBytes < 0)
                {
                    return false;
                }
                if (candidate.Metadata.ArchiveChecksums is not null)
                {
                    foreach (var checksum in candidate.Metadata.ArchiveChecksums)
                    {
                        if (string.IsNullOrWhiteSpace(checksum.Key)
                            || string.IsNullOrWhiteSpace(checksum.Value)
                            || checksum.Value.Length != 64)
                        {
                            return false;
                        }
                    }
                }
            }
            if (candidate.TaxRates.Count == 0)
            {
                return false;
            }
            if (candidate.EnableLegacy &&
                (candidate.ZipCodes.Count == 0 || candidate.AddressRanges.Count == 0))
            {
                return false;
            }
            var hasActiveRate = false;
            foreach (var rate in candidate.TaxRates.Values)
            {
                var effective = DateOnly.FromDateTime(rate.EffectiveDate);
                var expiration = DateOnly.FromDateTime(rate.ExpirationDate);
                if (effective > expiration)
                {
                    return false;
                }
                if (!double.IsFinite(rate.State)
                    || !double.IsFinite(rate.Local)
                    || !double.IsFinite(rate.RTA)
                    || !double.IsFinite(rate.Rate)
                    || rate.State < 0
                    || rate.Local < 0
                    || rate.RTA < 0
                    || rate.Rate < 0)
                {
                    return false;
                }
                if (rate.IsEffectiveAt(DateTime.UtcNow))
                {
                    hasActiveRate = true;
                }
            }
            if (!hasActiveRate)
            {
                return false;
            }

            snapshot = candidate;
            isReady = true;
            return true;
        }
    }
}
