using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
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
    }
}
