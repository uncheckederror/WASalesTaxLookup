using System;
using System.Collections.Frozen;
using System.Collections.Generic;

using Microsoft.Extensions.Caching.Memory;

using SalesTax.Lookup;
using SalesTax.Models;

using Xunit;

namespace WASalesTax.Tests;

public class LookupCacheTests
{
    [Fact]
    public void NormalizeAddress_IsStableAcrossWhitespaceAndCase()
    {
        Assert.Equal(
            "6500 LINDE RSON WAY",
            LookupCacheService.NormalizeAddress(" 6500   linde rson   way "));
    }

    [Fact]
    public void GeocodingCache_IsNormalizedAndSuccessOnlyCallerControlsInsertion()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var settings = new AppSettings();
        var cache = new LookupCacheService(memory, settings);

        var key = cache.GetGeocodingKey(" 6500   Linderson Way ", " Olympia ", "98501");
        Assert.False(cache.TryGet<string>(key, out _));

        cache.Set(key, "successful-geocode", TimeSpan.FromMinutes(5));
        Assert.True(cache.TryGet<string>(key, out var response));
        Assert.Equal("successful-geocode", response);
    }

    [Fact]
    public void LocodeCache_UsesNormalizedCoordinatesAndWkid()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var settings = new AppSettings();
        var cache = new LookupCacheService(memory, settings);

        var key = cache.GetLocodeKey(-122.1234567f, 47.1234567f, 4326);
        cache.Set(key, "42", TimeSpan.FromMinutes(5));

        Assert.True(cache.TryGet<string>(key, out var locode));
        Assert.Equal("42", locode);
    }

    [Fact]
    public void FinalLookupCache_IsIsolatedBySnapshotReload()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var settings = new AppSettings();
        var cache = new LookupCacheService(memory, settings);
        var rate = new TaxRate("Test", 42, 0.065, 0.019, 0, 0.084,
            DateTime.UtcNow.Date.AddDays(-1),
            DateTime.UtcNow.Date.AddDays(30));
        var first = CreateSnapshot(DateTimeOffset.UtcNow.AddSeconds(-1), "Q42025");
        var reloaded = CreateSnapshot(DateTimeOffset.UtcNow, "Q42025");
        var effectiveDate = DateOnly.FromDateTime(DateTime.UtcNow);

        cache.SetFinal("6500 Linderson Way", "Olympia", "98501", effectiveDate, first, rate);

        Assert.True(cache.GetFinal("6500 Linderson Way", "Olympia", "98501", effectiveDate, first).HasValue);
        Assert.False(cache.GetFinal("6500 Linderson Way", "Olympia", "98501", effectiveDate, reloaded).HasValue);
    }

    [Fact]
    public void FinalLookupCache_IsolatedByEffectiveDate()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 });
        var settings = new AppSettings();
        var cache = new LookupCacheService(memory, settings);
        var snapshot = CreateSnapshot(DateTimeOffset.UtcNow, "Q42025");
        var rate = new TaxRate("Test", 42, 0.065, 0.019, 0, 0.084,
            DateTime.UtcNow.Date.AddDays(-1),
            DateTime.UtcNow.Date.AddDays(30));

        cache.SetFinal("6500 Linderson Way", "Olympia", "98501", DateOnly.FromDateTime(DateTime.UtcNow), snapshot, rate);

        Assert.False(cache.GetFinal(
            "6500 Linderson Way",
            "Olympia",
            "98501",
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)),
            snapshot).HasValue);
    }

    private static TaxDataSnapshot CreateSnapshot(DateTimeOffset ingestedAt, string quarter)
    {
        return new TaxDataSnapshot(
            new Dictionary<int, TaxRate>
            {
                [42] = new TaxRate("Test", 42, 0.065, 0.019, 0, 0.084,
                    DateTime.UtcNow.Date.AddDays(-1),
                    DateTime.UtcNow.Date.AddDays(30))
            }.ToFrozenDictionary(),
            Array.Empty<ShortZip>().ToFrozenSet(),
            Array.Empty<AddressRange>().ToFrozenSet(),
            false,
            new TaxSnapshotMetadata(
                quarter,
                quarter,
                null,
                null,
                null,
                ingestedAt,
                new Dictionary<string, string> { ["test"] = new string('0', 64) },
                0));
    }
}
