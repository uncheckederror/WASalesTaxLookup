using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SalesTax.Lookup;
using SalesTax.Models;
using Xunit;

namespace WASalesTax.Tests;

public class StartupRouteTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.NotFound)]
    public async Task EnableLegacy_ConfiguresLegacyRoute(bool enableLegacy, HttpStatusCode expectedLegacyStatus)
    {
        await using var factory = CreateFactory(enableLegacy);
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<SalesTax.Models.AppSettings>();
        Assert.Equal(enableLegacy, settings.EnableLegacy);

        var legacy = await client.GetAsync("/AddressRates.aspx?output=text&addr=123%20Main&city=&zip=98501", TestContext.Current.CancellationToken);
        var modern = await client.GetAsync("/GetTaxRate?addr=&city=&zip=", TestContext.Current.CancellationToken);
        var root = await client.GetAsync("/", TestContext.Current.CancellationToken);

        Assert.Equal(expectedLegacyStatus, legacy.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, modern.StatusCode);
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
    }

    [Theory]
    [InlineData("/scalar/v1", HttpStatusCode.OK)]
    [InlineData("/openapi/v1.json", HttpStatusCode.OK)]
    [InlineData("/.well-known/api-catalog", HttpStatusCode.OK)]
    [InlineData("/mcp", HttpStatusCode.MethodNotAllowed)]
    [InlineData("/llms.txt", HttpStatusCode.OK)]
    [InlineData("/AddressRates", HttpStatusCode.NotFound)]
    [InlineData("/PreciseRate?houseNumber=6500&streetName=Linderson%20Way&shortZipCode=98501&zipPlus4=6561", HttpStatusCode.NotFound)]
    [InlineData("/metrics", HttpStatusCode.OK)]
    [InlineData("/missing-route", HttpStatusCode.NotFound)]
    public async Task Startup_RouteMatrix_PreservesSupportedRoutes(string path, HttpStatusCode expectedStatus)
    {
        await using var factory = CreateFactory(false);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, response.StatusCode);
    }

    [Fact]
    public async Task GetTaxRate_StreetAddressAlias_IsMappedToAddr()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/GetTaxRate?streetAddress=6500%20Linderson%20Way&city=Olympia&zip=98501", TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501")]
    [InlineData("/GetTaxRate?streetAddress=6500%20Linderson%20Way&city=Olympia&zip=98501")]
    public async Task GetTaxRate_LindersonWay_FinalCacheState_Returns200(string path)
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();
        var snapshotStore = factory.Services.GetRequiredService<TaxDataSnapshotStore>();
        var cache = factory.Services.GetRequiredService<LookupCacheService>();
        var snapshot = snapshotStore.Current;
        var rate = snapshot.TaxRates.Values.First();

        cache.SetFinal(
            "6500 Linderson Way",
            "Olympia",
            "98501",
            DateOnly.FromDateTime(DateTime.UtcNow),
            snapshot,
            rate);

        var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"locationCode\"", body);
    }

    [Fact]
    public async Task MissingConnectionStrings_DoNotPreventHostStartupInTesting()
    {
        await using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["EnableLegacy"] = "false",
                        ["ConnectionStrings:BaseDataUrl"] = "",
                        ["ConnectionStrings:GeocodingServiceBaseURL"] = "",
                        ["ConnectionStrings:LOCODELookupBaseURL"] = ""
                    });
                });
            });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/GetTaxRate?addr=&city=&zip=", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MetricsEndpoint_ExposesPrometheusCounters()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/metrics", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("salestax_lookup_total", body);
        Assert.Contains("salestax_lookup_failure_total", body);
        Assert.Contains("text/plain", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task HealthEndpoints_ExposeLiveAndReadyStatus()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        var ready = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        var status = await client.GetAsync("/health/status", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        var statusBody = await status.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"status\":\"ready\"", statusBody);
        Assert.Contains("effectivePeriod", statusBody);
        Assert.Contains("lastSuccessfulIngestUtc", statusBody);
        Assert.Contains("archiveChecksums", statusBody);
        Assert.Contains("retainedCacheBytes", statusBody);
    }

    [Fact]
    public async Task ApiCatalog_AdvertisesDiscoveryMetadata()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/.well-known/api-catalog", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        Assert.Equal("1.0", root.GetProperty("schemaVersion").GetString());
        Assert.Equal("/openapi/v1.json", root.GetProperty("openapi").GetProperty("url").GetString());
        Assert.False(root.GetProperty("authentication").GetProperty("required").GetBoolean());
        Assert.False(root.GetProperty("rateLimit").GetProperty("enforced").GetBoolean());
        Assert.Equal("/", root.GetProperty("service").GetProperty("baseUrl").GetString());
        Assert.Equal("/llms.txt", root.GetProperty("service").GetProperty("agentInstructions").GetString());
        Assert.Equal("quarterly", root.GetProperty("service").GetProperty("updateCadence").GetString());
        Assert.True(root.GetProperty("service").GetProperty("supportedFormats").GetArrayLength() >= 3);
        Assert.Equal("/metrics", root.GetProperty("observability").GetProperty("metrics").GetString());
        Assert.Equal("UTC", root.GetProperty("effectiveDates").GetProperty("timezone").GetString());
        Assert.True(root.GetProperty("upstreamResilience").TryGetProperty("retryAttempts", out _));
        Assert.True(root.TryGetProperty("dataFreshness", out _));
        Assert.True(root.TryGetProperty("health", out _));

        var examples = root.GetProperty("examples");
        Assert.Contains(
            examples.EnumerateArray()
                .Select(example => example.GetProperty("url").GetString())
                .ToArray(),
            url => url!.Contains("6500", StringComparison.Ordinal)
                && url.Contains("Linderson", StringComparison.Ordinal));

        var legacyEndpoints = root.GetProperty("legacyEndpoints");
        Assert.Contains(
            legacyEndpoints.EnumerateArray()
                .Select(endpoint => endpoint.Clone())
                .ToArray(),
            endpoint => endpoint.GetProperty("deprecated").GetBoolean()
                && endpoint.GetProperty("replacement").GetString() == "/GetTaxRate");
    }

    [Fact]
    public async Task OpenApiDocument_AdvertisesAgentMetadataAndExamples()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = document.RootElement;
        var description = root.GetProperty("info").GetProperty("description").GetString();
        Assert.Contains("Authentication: none", description);
        Assert.Contains("Rate limits: none", description);
        Assert.Contains("6500 Linderson Way", description);
        Assert.DoesNotContain("Invalid streetAddress", description);
        Assert.DoesNotContain("streetAddress", description);
        Assert.True(root.GetProperty("info").TryGetProperty("x-authentication", out _));
        Assert.True(root.GetProperty("info").TryGetProperty("x-rate-limit", out _));
        Assert.True(root.GetProperty("info").TryGetProperty("x-data-freshness", out _));
        Assert.True(root.GetProperty("paths").TryGetProperty("/GetTaxRate", out _));
        var getTaxRateResponses = root.GetProperty("paths")
            .GetProperty("/GetTaxRate")
            .GetProperty("get")
            .GetProperty("responses");
        Assert.True(getTaxRateResponses.TryGetProperty("503", out _));
        var getTaxRateParameters = root.GetProperty("paths")
            .GetProperty("/GetTaxRate")
            .GetProperty("get")
            .GetProperty("parameters");
        Assert.Contains(
            getTaxRateParameters.EnumerateArray()
                .Select(parameter => parameter.GetProperty("name").GetString())
                .ToArray(),
            parameter => parameter == "addr");
        Assert.DoesNotContain(
            getTaxRateParameters.EnumerateArray()
                .Select(parameter => parameter.GetProperty("name").GetString())
                .ToArray(),
            parameter => parameter == "streetAddress");
        var parameters = getTaxRateParameters.EnumerateArray().ToArray();
        var addrParameter = parameters.Single(parameter => parameter.GetProperty("name").GetString() == "addr");
        var zipParameter = parameters.Single(parameter => parameter.GetProperty("name").GetString() == "zip");
        var cityParameter = parameters.Single(parameter => parameter.GetProperty("name").GetString() == "city");
        Assert.True(addrParameter.GetProperty("required").GetBoolean());
        Assert.True(zipParameter.GetProperty("required").GetBoolean());
        Assert.False(cityParameter.TryGetProperty("required", out var cityRequired)
            && cityRequired.GetBoolean());
        foreach (var optionalName in new[] { "city" })
        {
            var optionalParameter = getTaxRateParameters.EnumerateArray()
                .Single(parameter => parameter.GetProperty("name").GetString() == optionalName);
            Assert.False(optionalParameter.TryGetProperty("required", out var required)
                && required.GetBoolean());
        }
    }

    [Fact]
    public async Task LlmsText_AdvertisesAgentLookupBehavior()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/llms.txt", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("## Batch lookup", body);
        Assert.Contains("## Malformed input", body);
        Assert.Contains("Geocoding fallback", body);
        Assert.Contains("HTTP 503", body);
        Assert.Contains("quarterly", body);
        Assert.Contains("MCP registration", body);
        Assert.Contains("lookup_tax_rate", body);
        Assert.Contains("HTTP SDK example", body);
        Assert.Contains("/metrics", body);
        Assert.Contains("Changelog metadata", body);
        Assert.Contains("/AddressRates.aspx", body);
    }

    [Fact]
    public void AgentDocumentation_ContainsBadgesLinksAndExamples()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var root = directory;
            var readme = Path.Combine(root.FullName, "README.md");
            var examples = Path.Combine(root.FullName, "docs", "AGENT_EXAMPLES.md");
            if (File.Exists(readme) && File.Exists(examples))
            {
                var readmeBody = File.ReadAllText(readme);
                var examplesBody = File.ReadAllText(examples);

                Assert.Contains("## Agent and API discovery", readmeBody);
                Assert.Contains("actions/workflows/dotnet.yml/badge.svg", readmeBody);
                Assert.Contains("## Address-to-tax-rate lookup", examplesBody);
                Assert.Contains("## Batch lookup", examplesBody);
                Assert.Contains("## Malformed input", examplesBody);
                Assert.Contains("## Geocoding fallback", examplesBody);
                Assert.Contains("## Service not ready", examplesBody);
                Assert.Contains("## Quarterly refresh", examplesBody);
                return;
            }

            directory = directory.Parent;
        }

        Assert.Fail("README.md or docs/AGENT_EXAMPLES.md not found.");
    }

    [Fact]
    public void StartupDefaults_UsesHttpFallbackWhenNoBindingConfigured()
    {
        var empty = new ConfigurationBuilder().Build();
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["urls"] = "http://127.0.0.1:8080"
            })
            .Build();

        Assert.Equal("http://0.0.0.0:5000", StartupDefaults.ResolveFallbackUrl(empty));
        Assert.Null(StartupDefaults.ResolveFallbackUrl(configured));
    }

    [Fact]
    public void StartupDefaults_PreservesAspNetCoreUrlsOverride()
    {
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_URLS"] = "http://127.0.0.1:8081"
            })
            .Build();

        Assert.Null(StartupDefaults.ResolveFallbackUrl(configured));
    }

    [Fact]
    public void StartupDefaults_RejectsInvalidConfiguration()
    {
        var invalidRefresh = new AppSettings();
        invalidRefresh.Ingest.RefreshIntervalHours = 0;
        Assert.False(StartupDefaults.ValidateConfiguration(
            new ConfigurationBuilder().Build(),
            invalidRefresh,
            out _));

        var unsafeUrl = new AppSettings();
        unsafeUrl.ConnectionStrings.BaseDataUrl = "ftp://example.test/archive";
        Assert.False(StartupDefaults.ValidateConfiguration(
            new ConfigurationBuilder().Build(),
            unsafeUrl,
            out _));

        var conflicting = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["urls"] = "http://127.0.0.1:5000",
                ["ASPNETCORE_URLS"] = "http://127.0.0.1:5001"
            })
            .Build();
        Assert.False(StartupDefaults.ValidateConfiguration(
            conflicting,
            new AppSettings(),
            out _));

        var tempFile = Path.GetTempFileName();
        try
        {
            var invalidCache = new AppSettings();
            invalidCache.Ingest.CacheDirectory = tempFile;
            Assert.False(StartupDefaults.ValidateConfiguration(
                new ConfigurationBuilder().Build(),
                invalidCache,
                out _));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void StartupDefaults_RecognizesAddressInUseException()
    {
        var exception = new SocketException((int)SocketError.AddressAlreadyInUse);

        Assert.True(StartupDefaults.IsAddressInUse(exception));
        Assert.False(StartupDefaults.IsAddressInUse(new InvalidOperationException("Different failure")));
    }

    [Fact]
    public void SalesTaxService_UsesLoopbackUrlAndRepositoryDllPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var unitPath = Path.Combine(directory.FullName, "salestax.service");
            if (File.Exists(unitPath))
            {
                var unit = File.ReadAllText(unitPath);
                Assert.Contains("WorkingDirectory=/var/www/SalesTax", unit);
                Assert.Contains("ExecStart=/usr/bin/dotnet /var/www/SalesTax/SalesTax.dll", unit);
                Assert.Contains("ASPNETCORE_URLS=http://127.0.0.1:5000", unit);
                Assert.Contains("EnvironmentFile=-/etc/salestax/salestax.env", unit);
                return;
            }
            directory = directory.Parent;
        }

        Assert.Fail("salestax.service not found from test base directory.");
    }

    [Fact]
    public async Task SnapshotStore_PreservesLastValidSnapshotWhenReloadIsEmpty()
    {
        var store = new SalesTax.Models.TaxDataSnapshotStore();
        Assert.False(store.IsReady);

        var rate = new SalesTax.Models.TaxRate("Test", 42, 0.065, 0.019, 0, 0.084, System.DateTime.Now, new System.DateTime(2100, 12, 31));
        var valid = new SalesTax.Models.TaxDataSnapshot(
            new Dictionary<int, SalesTax.Models.TaxRate> { { 42, rate } }.ToFrozenDictionary(),
            new[] { new SalesTax.Models.ShortZip("98501", 42) }.ToFrozenSet(),
            new[] { new SalesTax.Models.AddressRange(1, 9999, 'E', "MAIN", "98501", "", "Q1", 42, 'N', "", "") }.ToFrozenSet());

        Assert.True(store.TryActivate(valid));
        Assert.True(store.IsReady);
        var active = store.Current;

        var empty = new SalesTax.Models.TaxDataSnapshot(
            new Dictionary<int, SalesTax.Models.TaxRate>().ToFrozenDictionary(),
            new SalesTax.Models.ShortZip[] { }.ToFrozenSet(),
            new SalesTax.Models.AddressRange[] { }.ToFrozenSet());

        Assert.False(store.TryActivate(empty));
        Assert.True(store.IsReady);
        Assert.Same(active, store.Current);

        var partialLegacy = new SalesTax.Models.TaxDataSnapshot(
            new Dictionary<int, SalesTax.Models.TaxRate> { { 42, rate } }.ToFrozenDictionary(),
            new SalesTax.Models.ShortZip[] { }.ToFrozenSet(),
            new[] { new SalesTax.Models.AddressRange(1, 9999, 'E', "MAIN", "98501", "", "Q1", 42, 'N', "", "") }.ToFrozenSet(),
            true);

        Assert.False(store.TryActivate(partialLegacy));
        Assert.Same(active, store.Current);

        var expired = new SalesTax.Models.TaxDataSnapshot(
            new Dictionary<int, SalesTax.Models.TaxRate>
            {
                {
                    43,
                    new SalesTax.Models.TaxRate("Expired", 43, 0.065, 0.019, 0, 0.084,
                        new System.DateTime(2020, 1, 1),
                        new System.DateTime(2020, 12, 31))
                }
            }.ToFrozenDictionary(),
            new SalesTax.Models.ShortZip[] { }.ToFrozenSet(),
            new SalesTax.Models.AddressRange[] { }.ToFrozenSet());

        Assert.False(store.TryActivate(expired));
        Assert.Same(active, store.Current);
    }

    [Fact]
    public void SnapshotStore_RejectsInvalidMetadataChecksum()
    {
        var store = new TaxDataSnapshotStore();
        var first = new TaxRate("First", 42, 0.065, 0.019, 0, 0.084,
            DateTime.UtcNow.Date.AddDays(-1),
            DateTime.UtcNow.Date.AddDays(30));
        var candidate = new TaxDataSnapshot(
            new Dictionary<int, TaxRate>
            {
                [42] = first
            }.ToFrozenDictionary(),
            Array.Empty<ShortZip>().ToFrozenSet(),
            Array.Empty<AddressRange>().ToFrozenSet(),
            false,
            new TaxSnapshotMetadata(
                "Q42025",
                "Q42025",
                null,
                null,
                null,
                DateTimeOffset.UtcNow,
                new Dictionary<string, string> { ["rates.zip"] = "not-a-sha256" },
                0));

        Assert.False(store.TryActivate(candidate));
        Assert.False(store.IsReady);
    }

    [Fact]
    public void SnapshotStore_RejectsExpiredAndMalformedCandidates()
    {
        var store = new TaxDataSnapshotStore();
        var expired = new TaxRate("Expired", 42, 0.065, 0.019, 0, 0.084,
            DateTime.UtcNow.Date.AddDays(-60),
            DateTime.UtcNow.Date.AddDays(-30));
        var candidate = new TaxDataSnapshot(
            new Dictionary<int, TaxRate> { [42] = expired }.ToFrozenDictionary(),
            Array.Empty<ShortZip>().ToFrozenSet(),
            Array.Empty<AddressRange>().ToFrozenSet());

        Assert.False(store.TryActivate(candidate));
        Assert.False(store.IsReady);

        var malformed = expired with
        {
            EffectiveDate = DateTime.UtcNow.Date.AddDays(-1),
            ExpirationDate = DateTime.UtcNow.Date.AddDays(30),
            State = double.NaN
        };
        var malformedCandidate = new TaxDataSnapshot(
            new Dictionary<int, TaxRate> { [42] = malformed }.ToFrozenDictionary(),
            Array.Empty<ShortZip>().ToFrozenSet(),
            Array.Empty<AddressRange>().ToFrozenSet());

        Assert.False(store.TryActivate(malformedCandidate));
        Assert.False(store.IsReady);
    }

    [Fact]
    public async Task SnapshotReload_LegacyLookupDoesNotReuseStaleCachedResult()
    {
        await using var factory = CreateFactory(true);
        using var client = factory.CreateClient();
        var store = factory.Services.GetRequiredService<SalesTax.Models.TaxDataSnapshotStore>();

        var path = "/AddressRates.aspx?output=text&addr=123%20Main&city=&zip=98501";
        var first = await client.GetAsync(path, TestContext.Current.CancellationToken);
        var firstBody = await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        var updatedRate = new SalesTax.Models.TaxRate(
            "Test",
            42,
            0.065,
            0.034,
            0,
            0.099,
            System.DateTime.Now.AddDays(-1),
            new System.DateTime(2100, 12, 31));
        var updated = new SalesTax.Models.TaxDataSnapshot(
            new Dictionary<int, SalesTax.Models.TaxRate> { { 42, updatedRate } }.ToFrozenDictionary(),
            new[] { new SalesTax.Models.ShortZip("98501", 42) }.ToFrozenSet(),
            new[] { new SalesTax.Models.AddressRange(1, 9999, 'E', "MAIN", "98501", "", "Q1", 42, 'N', "", "") }.ToFrozenSet(),
            true);

        Assert.True(store.TryActivate(updated));
        var second = await client.GetAsync(path, TestContext.Current.CancellationToken);
        var secondBody = await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.NotEqual(firstBody, secondBody);
        Assert.Contains(".099", secondBody);
    }

    private static WebApplicationFactory<Program> CreateFactory(bool enableLegacy)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.UseSetting("EnableLegacy", enableLegacy.ToString());
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["EnableLegacy"] = enableLegacy.ToString(),
                        ["ConnectionStrings:BaseDataUrl"] = "",
                        ["ConnectionStrings:GeocodingServiceBaseURL"] = "",
                        ["ConnectionStrings:LOCODELookupBaseURL"] = ""
                    });
                });
            });
    }
}
