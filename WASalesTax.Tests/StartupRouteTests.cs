using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace WASalesTax.Tests;

public class StartupRouteTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.OK)]
    public async Task EnableLegacy_ConfiguresLegacyRoute(bool enableLegacy, HttpStatusCode expectedLegacyStatus)
    {
        await using var factory = CreateFactory(enableLegacy);
        using var client = factory.CreateClient();

        var legacy = await client.GetAsync("/AddressRates.aspx?output=text&addr=123%20Main&city=&zip=98501");
        var modern = await client.GetAsync("/GetTaxRate?addr=&city=&zip=");
        var root = await client.GetAsync("/");

        Assert.Equal(expectedLegacyStatus, legacy.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, modern.StatusCode);
        Assert.Equal(HttpStatusCode.OK, root.StatusCode);
    }

    [Theory]
    [InlineData("/AddressRates", HttpStatusCode.BadRequest)]
    [InlineData("/PreciseRate?houseNumber=123&streetName=Main&shortZipCode=98101&zipPlus4=", HttpStatusCode.BadRequest)]
    [InlineData("/PreciseRate?houseNumber=123&streetName=Main&shortZipCode=98501&zipPlus4=", HttpStatusCode.BadRequest)]
    [InlineData("/scalar/v1", HttpStatusCode.OK)]
    [InlineData("/openapi/v1.json", HttpStatusCode.OK)]
    [InlineData("/missing-route", HttpStatusCode.NotFound)]
    public async Task Startup_RouteMatrix_PreservesSupportedRoutes(string path, HttpStatusCode expectedStatus)
    {
        await using var factory = CreateFactory(false);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path);

        Assert.Equal(expectedStatus, response.StatusCode);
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
                    config.AddInMemoryCollection(new Dictionary<string, string>
                    {
                        ["EnableLegacy"] = "false",
                        ["ConnectionStrings:BaseDataUrl"] = "",
                        ["ConnectionStrings:GeocodingServiceBaseURL"] = "",
                        ["ConnectionStrings:LOCODELookupBaseURL"] = ""
                    });
                });
            });
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/GetTaxRate?addr=&city=&zip=");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateFactory(bool enableLegacy)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Testing");
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string>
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
