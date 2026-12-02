using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Linq;
using System.Threading.Tasks;
using Flurl.Http.Testing;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using SalesTax.Models;
using SalesTax.Parsing;
using Xunit;

namespace WASalesTax.Tests;

public class PropertyAndRecoveryTests
{
    [Fact]
    public async Task TaxDataSnapshotStore_ConcurrentActivationsRemainAtomic()
    {
        var store = new TaxDataSnapshotStore();
        var rate = new TaxRate("Test", 42, 0.065, 0.019, 0.0, 0.084,
            DateTime.UtcNow.AddDays(-1), DateTime.UtcNow.AddDays(1));
        var snapshot = new TaxDataSnapshot(
            new Dictionary<int, TaxRate> { [42] = rate }.ToFrozenDictionary(),
            Array.Empty<ShortZip>().ToFrozenSet(),
            Array.Empty<AddressRange>().ToFrozenSet(),
            false,
            new TaxSnapshotMetadata(
                "Q42026",
                "Q42026",
                null,
                null,
                null,
                DateTimeOffset.UtcNow));

        var results = await Task.WhenAll(
            Enumerable.Range(0, 32)
                .Select(_ => Task.Run(() => store.TryActivate(snapshot))));

        Assert.All(results, Assert.True);
        Assert.True(store.IsReady);
        Assert.Equal(snapshot, store.Current);
    }

    [Fact]
    public void AddressLexParser_PropertyMatrix_RemainsSafeAndFinite()
    {
        var random = new Random(24681357);
        var housePrefixes = new[] { "", "N ", "S ", "W ", "E ", "OLD ", "NW " };
        var streetNames = new[] { "MAIN", "10TH", "PINE", "HIGHWAY", "JOHNSON", "W 10TH", "LINDEN", "STATE" };
        var streetTypes = new[] { "", "ST", "AVE", "RD", "DR", "HWY", "WAY", "LN", "CT" };
        var suffixes = new[] { "", "N", "S", "W", "E", "UNIT 4", "#2", "APT 12" };

        for (var x = 0; x < 500; x++)
        {
            var house = random.Next(1, 99999);
            var text = $"{house} {housePrefixes[random.Next(housePrefixes.Length)]}" +
                       $"{streetNames[random.Next(streetNames.Length)]} " +
                       $"{streetTypes[random.Next(streetTypes.Length)]} " +
                       suffixes[random.Next(suffixes.Length)].Trim();
            text = text.Replace("  ", " ").Trim();

            var lex = new Lex(text);
            var tokenCount = 0;
            while (lex.NextToken(out var token))
            {
                Assert.True(tokenCount++ < text.Length + 2);
                Assert.InRange(lex.Position, 0, text.Length + 1);
                if (token == LexTokenType.ADDRLEX_EOF)
                {
                    break;
                }
            }

            var address = new AddressLineTokenizer(text);
            Assert.Equal(text, address.m_rawStreet);

            if (address.Street is not null)
            {
                var range = new AddressRange(
                    random.Next(1, 100),
                    random.Next(100, 100000),
                    random.Next(2) == 0 ? 'E' : 'O',
                    streetNames[random.Next(streetNames.Length)],
                    "98101",
                    "",
                    "Q1",
                    42,
                    'N',
                    "PTBA",
                    "CEZ");

                var score = address.Match(range);
                Assert.True(double.IsFinite(score));
            }
        }
    }

    [Fact]
    public void Period_PropertyMatrix_AllMonthsAndQuartersStayInvariant()
    {
        for (var year = 1900; year <= 2100; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                var period = new Period(new DateTime(year, month, 15));
                Assert.Equal(year, period.Year);
                Assert.InRange(period.PeriodNumber, 1, 4);
                Assert.Equal((month - 1) / 3 + 1, period.PeriodNumber);
                Assert.Equal($"Q{period.PeriodNumber}{year}", period.PeriodLit);
                var next = period.NextPeriod;
                Assert.Equal(period.PeriodNumber == 4 ? 1 : period.PeriodNumber + 1, next.PeriodNumber);
                Assert.Equal(period.PeriodNumber == 4 ? year + 1 : year, next.Year);
            }
        }
    }

    [Theory]
    [InlineData(500)]
    [InlineData(501)]
    [InlineData(9999)]
    [InlineData(10000)]
    [InlineData(10001)]
    [InlineData(99999)]
    public void AddressLineTokenizer_HouseBoundary_MatchRemainsFinite(int houseNumber)
    {
        var address = new AddressLineTokenizer($"{houseNumber} MAIN ST");
        var range = new AddressRange(1, 10000, 'E', "MAIN", "98101", "", "Q1", 42, 'N', "PTBA", "CEZ");

        var score = address.Match(range);

        Assert.True(double.IsFinite(score));
    }

    [Fact]
    public async Task GISLookupAsync_RepeatedGeocoding500_ReturnsBadRequestEachTime()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var httpTest = new HttpTest();
            httpTest.RespondWith("Server Error", 500);

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), CreateRecoveryAppSettings(), addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            Assert.IsType<InternalServerError<Microsoft.AspNetCore.Mvc.ProblemDetails>>(result.Result);
        }
    }

    [Fact]
    public async Task GISLookupAsync_RepeatedLOCODE500_ReturnsBadRequestEachTime()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
                .RespondWith("Server Error", 500);

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), CreateRecoveryAppSettings(), addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            Assert.IsType<InternalServerError<Microsoft.AspNetCore.Mvc.ProblemDetails>>(result.Result);
        }
    }

    [Fact]
    public async Task GISLookupAsync_GeocodingFailureThenSuccess_Recovers()
    {
        using var httpTest = new HttpTest();
        httpTest
            .RespondWith("Server Error", 500)
            .RespondWithJson(new AddressGeocodeResponse(
                new Spatialreference(4326, 4326),
                new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
            .RespondWithJson(new LOCODEQueryResponse(new[]
            {
                new Feature(new Attributes("42"))
            }));
        var appSettings = CreateRecoveryAppSettings();
        var taxRates = new Dictionary<int, TaxRate>
        {
            { 42, new TaxRate("Test", 42, 0.065, 0.035, 0, 0.10, DateTime.Now, DateTime.Now) }
        }.ToFrozenDictionary();

        var recovered = await Endpoints.GISLookupAsync(taxRates, appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);
        Assert.IsType<Ok<TaxRate>>(recovered.Result);
    }

    [Fact]
    public async Task GISLookupAsync_LOCODEFailureThenSuccess_Recovers()
    {
        using var httpTest = new HttpTest();
        httpTest
            .RespondWithJson(new AddressGeocodeResponse(
                new Spatialreference(4326, 4326),
                new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
            .RespondWith("Server Error", 500)
            .RespondWith("Server Error", 500)
            .RespondWith("Server Error", 500)
            .RespondWithJson(new AddressGeocodeResponse(
                new Spatialreference(4326, 4326),
                new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
            .RespondWithJson(new LOCODEQueryResponse(new[]
            {
                new Feature(new Attributes("42"))
            }));
        var appSettings = CreateRecoveryAppSettings();
        var taxRates = new Dictionary<int, TaxRate>
        {
            { 42, new TaxRate("Test", 42, 0.065, 0.035, 0, 0.10, DateTime.Now, DateTime.Now) }
        }.ToFrozenDictionary();

        var failed = await Endpoints.GISLookupAsync(taxRates, appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);
        Assert.IsType<InternalServerError<Microsoft.AspNetCore.Mvc.ProblemDetails>>(failed.Result);

        var recovered = await Endpoints.GISLookupAsync(taxRates, appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);
        Assert.IsType<Ok<TaxRate>>(recovered.Result);
    }

    private static AppSettings CreateRecoveryAppSettings()
    {
        SalesTax.Observability.UpstreamResilience.ResetCircuitsForTesting();
        return new AppSettings
        {
            ConnectionStrings =
            {
                GeocodingServiceBaseURL = "https://recovery-geocode.test/find",
                LOCODELookupBaseURL = "https://recovery-locode.test/query"
            }
        };
    }
}
