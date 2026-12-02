using System;
using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Moq;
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
        Assert.Equal(6, settings.Ingest.RetentionArchiveCount);
        Assert.Equal(2L * 1024 * 1024 * 1024, settings.Ingest.RetentionMaxBytes);
    }

    [Fact]
    public void IngestSettings_BindFromEnvironmentStyleKeys()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ingest:CacheDirectory"] = "/var/cache/salestax",
                ["Ingest:RefreshIntervalHours"] = "6",
                ["Ingest:UsePreIngestedArchives"] = "false",
                ["Ingest:RetentionArchiveCount"] = "12",
                ["Ingest:RetentionMaxBytes"] = "1048576"
            })
            .Build();
        var settings = new AppSettings();

        configuration.Bind(settings);

        Assert.Equal("/var/cache/salestax", settings.Ingest.CacheDirectory);
        Assert.Equal(6, settings.Ingest.RefreshIntervalHours);
        Assert.False(settings.Ingest.UsePreIngestedArchives);
        Assert.Equal(12, settings.Ingest.RetentionArchiveCount);
        Assert.Equal(1048576, settings.Ingest.RetentionMaxBytes);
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

    [Fact]
    public void ForwardedHeadersSettings_BindFromEnvironmentStyleKeys()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ForwardedHeaders:Enabled"] = "true",
                ["ForwardedHeaders:KnownProxies:0"] = "127.0.0.1"
            })
            .Build();
        var settings = new AppSettings();

        configuration.Bind(settings);

        Assert.True(settings.ForwardedHeaders.Enabled);
        Assert.Equal(new[] { "127.0.0.1" }, settings.ForwardedHeaders.KnownProxies);
    }

    [Fact]
    public void AppSettingsValidator_RejectsInvalidConfigurationWithDiagnostic()
    {
        var configuration = new ConfigurationBuilder().Build();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns("Production");
        var settings = new AppSettings();
        settings.Ingest.RefreshIntervalHours = 0;

        var result = new AppSettingsValidator(configuration, environment.Object)
            .Validate(null, settings);

        Assert.True(result.Failed);
        Assert.Contains(
            result.Failures,
            failure => failure.Contains(
                "Ingest.RefreshIntervalHours must be between 1 and 168.",
                StringComparison.Ordinal));
    }

    [Fact]
    public void AppSettingsValidator_AllowsTestingEnvironment()
    {
        var configuration = new ConfigurationBuilder().Build();
        var environment = new Mock<IHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns("Testing");

        var result = new AppSettingsValidator(configuration, environment.Object)
            .Validate(null, new AppSettings());

        Assert.False(result.Failed);
    }

    [Fact]
    public void AppSettingsConfigureOptions_NormalizesCacheLimits()
    {
        var settings = new AppSettings();
        settings.LookupCache.GeocodingTtlSeconds = 1;
        settings.LookupCache.LocodeTtlSeconds = 10000;
        settings.LookupCache.FinalLookupTtlSeconds = -1;
        settings.LookupCache.MaxEntries = 1;

        new AppSettingsConfigureOptions().PostConfigure(null, settings);

        Assert.Equal(30, settings.LookupCache.GeocodingTtlSeconds);
        Assert.Equal(3600, settings.LookupCache.LocodeTtlSeconds);
        Assert.Equal(30, settings.LookupCache.FinalLookupTtlSeconds);
        Assert.Equal(100, settings.LookupCache.MaxEntries);
    }
}
