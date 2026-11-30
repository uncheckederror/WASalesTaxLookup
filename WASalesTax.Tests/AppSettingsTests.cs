using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using SalesTax.Ingest;
using SalesTax.Models;
using Xunit;

namespace WASalesTax.Tests;

public class AppSettingsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Configuration_BindsEnableLegacy(bool enableLegacy)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["EnableLegacy"] = enableLegacy.ToString(),
                ["ConnectionStrings:BaseDataUrl"] = "https://data.test/",
                ["ConnectionStrings:GeocodingServiceBaseURL"] = "https://geocode.test/",
                ["ConnectionStrings:LOCODELookupBaseURL"] = "https://locode.test/"
            })
            .Build();
        var settings = new AppSettings();

        configuration.Bind(settings);

        Assert.Equal(enableLegacy, settings.EnableLegacy);
        Assert.Equal("https://data.test/", settings.ConnectionStrings.BaseDataUrl);
        Assert.Equal("https://geocode.test/", settings.ConnectionStrings.GeocodingServiceBaseURL);
        Assert.Equal("https://locode.test/", settings.ConnectionStrings.LOCODELookupBaseURL);
    }

    [Fact]
    public void AppSettings_Defaults_AreSafe()
    {
        var settings = new AppSettings();

        Assert.False(settings.EnableLegacy);
        Assert.Equal(string.Empty, settings.ConnectionStrings.BaseDataUrl);
        Assert.Equal(string.Empty, settings.ConnectionStrings.GeocodingServiceBaseURL);
        Assert.Equal(string.Empty, settings.ConnectionStrings.LOCODELookupBaseURL);
        Assert.Equal(24, settings.Ingest.RefreshIntervalHours);
        Assert.True(settings.Ingest.UsePreIngestedArchives);
        Assert.Equal(string.Empty, settings.Ingest.CacheDirectory);
        Assert.Equal(3, settings.Ingest.StartupRetryAttempts);
        Assert.Equal(3, settings.Ingest.RecoveryRetryAttempts);
        Assert.Equal(5, settings.Ingest.RetryIntervalMinutes);
    }

    [Fact]
    public void IngestSettings_BindFromEnvironmentStyleKeys()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ingest:CacheDirectory"] = "/var/cache/salestax",
                ["Ingest:RefreshIntervalHours"] = "6",
                ["Ingest:UsePreIngestedArchives"] = "false"
            })
            .Build();
        var settings = new AppSettings();

        configuration.Bind(settings);

        Assert.Equal("/var/cache/salestax", settings.Ingest.CacheDirectory);
        Assert.Equal(6, settings.Ingest.RefreshIntervalHours);
        Assert.False(settings.Ingest.UsePreIngestedArchives);
    }

    [Fact]
    public void RetryPlan_IsBoundedAndUsesConfiguredMinimums()
    {
        var settings = new AppSettings();
        settings.Ingest.StartupRetryAttempts = 0;
        settings.Ingest.RecoveryRetryAttempts = 0;
        settings.Ingest.RetryIntervalMinutes = 0;

        var startupPlan = TaxDataSnapshotIngestor.ResolveRetryPlan(settings);

        Assert.Equal(1, startupPlan.Attempts);
        Assert.Equal(1, startupPlan.IntervalMinutes);
    }
}
