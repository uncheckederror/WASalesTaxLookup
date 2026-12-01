using System.Globalization;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Caching.Memory;

using SalesTax.Models;

namespace SalesTax.Lookup;

public sealed class LookupCacheService
{
    private readonly IMemoryCache cache;
    private readonly LookupCacheSettings settings;

    public LookupCacheService(IMemoryCache cache, AppSettings settings)
    {
        this.cache = cache;
        this.settings = settings.LookupCache;
    }

    public TimeSpan GeocodingTtl =>
        TimeSpan.FromSeconds(BoundedTtl(settings.GeocodingTtlSeconds, 30, 3600));
    public TimeSpan LocodeTtl =>
        TimeSpan.FromSeconds(BoundedTtl(settings.LocodeTtlSeconds, 30, 3600));

    public static string NormalizeAddress(string address)
    {
        return Regex.Replace(address?.Trim() ?? string.Empty, @"\s+", " ").ToUpperInvariant();
    }

    public static string NormalizeCity(string city)
    {
        return Regex.Replace(city?.Trim() ?? string.Empty, @"\s+", " ").ToUpperInvariant();
    }

    public static string NormalizeZip(string zip)
    {
        return Regex.Replace(zip?.Trim() ?? string.Empty, @"[-\s]", string.Empty).ToUpperInvariant();
    }

    public bool TryGet<T>(string key, out T value)
    {
        return cache.TryGetValue(key, out value!);
    }

    public void Set<T>(string key, T value, TimeSpan ttl)
    {
        cache.Set(key, value, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ttl,
            Size = 1
        });
    }

    public string? GetGeocoding(string addr, string city, string zip)
    {
        var key = $"geocode|{NormalizeAddress(addr)}|{NormalizeCity(city)}|{NormalizeZip(zip)}";
        return cache.TryGetValue(key, out string? value) ? value : null;
    }

    public void SetGeocoding(string addr, string city, string zip, string serializedResponse)
    {
        if (string.IsNullOrWhiteSpace(serializedResponse))
        {
            return;
        }
        var key = $"geocode|{NormalizeAddress(addr)}|{NormalizeCity(city)}|{NormalizeZip(zip)}";
        cache.Set(key, serializedResponse, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(BoundedTtl(settings.GeocodingTtlSeconds, 30, 3600)),
            Size = 1
        });
    }

    public string? GetLocode(float x, float y, int wkid)
    {
        var key = $"locode|{x.ToString("R", CultureInfo.InvariantCulture)}|{y.ToString("R", CultureInfo.InvariantCulture)}|{wkid}";
        return cache.TryGetValue(key, out string? value) ? value : null;
    }

    public void SetLocode(float x, float y, int wkid, string locode)
    {
        if (string.IsNullOrWhiteSpace(locode))
        {
            return;
        }
        var key = $"locode|{x.ToString("R", CultureInfo.InvariantCulture)}|{y.ToString("R", CultureInfo.InvariantCulture)}|{wkid}";
        cache.Set(key, locode, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(BoundedTtl(settings.LocodeTtlSeconds, 30, 3600)),
            Size = 1
        });
    }

    public TaxRate? GetFinal(
        string addr,
        string city,
        string zip,
        DateOnly effectiveDate,
        TaxDataSnapshot snapshot)
    {
        var identity = SnapshotIdentity(snapshot);
        var key = $"final|{NormalizeAddress(addr)}|{NormalizeCity(city)}|{NormalizeZip(zip)}|{effectiveDate:yyyy-MM-dd}|{identity}";
        return cache.TryGetValue(key, out TaxRate value) ? value : null;
    }

    public void SetFinal(
        string addr,
        string city,
        string zip,
        DateOnly effectiveDate,
        TaxDataSnapshot snapshot,
        TaxRate taxRate)
    {
        var identity = SnapshotIdentity(snapshot);
        var key = $"final|{NormalizeAddress(addr)}|{NormalizeCity(city)}|{NormalizeZip(zip)}|{effectiveDate:yyyy-MM-dd}|{identity}";
        cache.Set(key, taxRate, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(BoundedTtl(settings.FinalLookupTtlSeconds, 30, 3600)),
            Size = 1
        });
    }

    public string GetGeocodingKey(string addr, string city, string zip)
    {
        return $"geocode|{NormalizeAddress(addr)}|{NormalizeCity(city)}|{NormalizeZip(zip)}";
    }

    public string GetLocodeKey(float x, float y, int wkid)
    {
        return $"locode|{x.ToString("R", CultureInfo.InvariantCulture)}|{y.ToString("R", CultureInfo.InvariantCulture)}|{wkid}";
    }

    private static string SnapshotIdentity(TaxDataSnapshot snapshot)
    {
        var metadata = snapshot.Metadata;
        if (metadata is null)
        {
            return "testing-snapshot";
        }
        var checksum = metadata.ArchiveChecksums is null
            ? "no-checksum"
            : string.Join(",", metadata.ArchiveChecksums.OrderBy(pair => pair.Key)
                .Select(pair => $"{pair.Key}:{pair.Value}"));
        return $"{metadata.IngestedQuarter}|{metadata.EffectivePeriod}|{metadata.LastSuccessfulIngestUtc.UtcTicks}|{checksum}";
    }

    private static int BoundedTtl(int ttl, int minimum, int maximum)
    {
        return Math.Clamp(ttl, minimum, maximum);
    }
}
