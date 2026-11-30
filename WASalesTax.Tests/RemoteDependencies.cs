using System;
using System.Collections.Generic;

using Flurl.Http;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

using SalesTax.Ingest;
using SalesTax.Models;

using System.Linq;
using System.Net.Http;
using System.Xml.Linq;
using System.Xml.XPath;
using System.Threading.Tasks;


using Xunit;
using Xunit.Abstractions;

namespace WASalesTax.Tests;
[Trait("Category", "Live")]
public class RemoteDependencies : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly ITestOutputHelper output;
    private readonly AppSettings configuration;
    private readonly HttpClient _client;
    private readonly WebApplicationFactory<Program> _factory;

    public RemoteDependencies(ITestOutputHelper output, WebApplicationFactory<Program> factory)
    {
        this.output = output;
        _factory = factory;
        _client = factory.CreateClient();
        var config = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json", optional: false)
            .Build();

        var AppSettings = new AppSettings();
        config.Bind(AppSettings);
        configuration = AppSettings;
    }

    [Fact]
    public async Task GeocodeAddress()
    {
        // Get the layer definitions for the Districts Report map service.
        // https://webgis.dor.wa.gov/arcgis/rest/services/Locators/WA_Address/GeocodeServer/findAddressCandidates?Address=1622+S+Graham+St&Address2=&Address3=&Neighborhood=&City=Seattle&Subregion=WA&Region=&Postal=&PostalExt=&CountryCode=&SingleLine=&outFields=&maxLocations=&matchOutOfRange=true&langCode=&locationType=&sourceCountry=&category=&location=&searchExtent=&outSR=&magicKey=&preferredLabelValues=&f=pjson
        var geocodeResponse = await configuration.ConnectionStrings.GeocodingServiceBaseURL
                               .PostUrlEncodedAsync(new
                               {
                                   Address = $"1622 S Graham St",
                                   City = "Seattle",
                                   Postal = "98108",
                                   matchOutOfRange = true,
                                   f = "json"
                               });

        var validAddresses = await geocodeResponse.GetJsonAsync<AddressGeocodeResponse>();

        Assert.NotEmpty(validAddresses.candidates);
        foreach (var result in validAddresses.candidates)
        {
            Assert.True(result.location.x < 0);
            Assert.True(result.location.y > 0);
        }
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(validAddresses));
    }

    [Fact]
    public async Task QueryForLOCODE()
    {
        // Get the layer definitions for the Districts Report map service.
        // https://webgis.dor.wa.gov/arcgis/rest/services/Programs/WADOR_SalesTax/MapServer/4/query?where=&text=&objectIds=&time=&timeRelation=esriTimeRelationOverlaps&geometry=-122.311388543841%2C+47.547320805635&geometryType=esriGeometryPoint&inSR=4326&spatialRel=esriSpatialRelIntersects&distance=&units=esriSRUnit_Foot&relationParam=&outFields=LOCCODE&returnGeometry=false&returnTrueCurves=false&maxAllowableOffset=&geometryPrecision=&outSR=&havingClause=&returnIdsOnly=false&returnCountOnly=false&orderByFields=&groupByFieldsForStatistics=&outStatistics=&returnZ=false&returnM=false&gdbVersion=&historicMoment=&returnDistinctValues=false&resultOffset=&resultRecordCount=&returnExtentOnly=false&sqlFormat=none&datumTransformation=&parameterValues=&rangeValues=&quantizationParameters=&featureEncoding=esriDefault&f=pjson
        var point = new Location(-122.311388543841f, 47.547320805635f);
        var locodeResponse = await configuration.ConnectionStrings.LOCODELookupBaseURL
                               .PostUrlEncodedAsync(new
                               {
                                   esriTimeRelationOverlay = "esriTimeRelationOverlaps",
                                   geometry = $"{point.x}, {point.y}",
                                   geometryType = "esriGeometryPoint",
                                   inSR = 4326,
                                   spatialRel = "esriSpatialRelIntersects",
                                   outFields = "LOCCODE",
                                   f = "json"
                               });

        var locodes = await locodeResponse.GetJsonAsync<LOCODEQueryResponse>();

        Assert.NotEmpty(locodes.features);
        foreach (var result in locodes.features)
        {
            Assert.False(string.IsNullOrWhiteSpace(result.attributes.LOCCODE));
        }
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(locodes));
    }

    [Fact]
    public async Task GeocodeToLOCODE()
    {
        var geocodeResponse = await configuration.ConnectionStrings.GeocodingServiceBaseURL
                   .PostUrlEncodedAsync(new
                   {
                       Address = $"1622 S Graham St",
                       City = "Seattle",
                       Postal = "98108",
                       matchOutOfRange = true,
                       f = "json"
                   });

        var validAddresses = await geocodeResponse.GetJsonAsync<AddressGeocodeResponse>();

        var topAddress = validAddresses.candidates.FirstOrDefault().location;

        var locodeResponse = await configuration.ConnectionStrings.LOCODELookupBaseURL
                   .PostUrlEncodedAsync(new
                   {
                       esriTimeRelationOverlay = "esriTimeRelationOverlaps",
                       geometry = $"{topAddress.x}, {topAddress.y}",
                       geometryType = "esriGeometryPoint",
                       inSR = 4326,
                       spatialRel = "esriSpatialRelIntersects",
                       outFields = "LOCCODE",
                       f = "json"
                   });

        var locodes = await locodeResponse.GetJsonAsync<LOCODEQueryResponse>();

        Assert.NotEmpty(locodes.features);
        foreach (var result in locodes.features)
        {
            Assert.False(string.IsNullOrWhiteSpace(result.attributes.LOCCODE));
        }
        output.WriteLine(validAddresses.candidates.FirstOrDefault().address);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(locodes));
    }

    [Fact]
    public async Task GetTaxRates()
    {
        var url = await DataSource.GetTaxRatesURLAsync(configuration.ConnectionStrings.BaseDataUrl);

        Assert.False(string.IsNullOrWhiteSpace(url));

        var rates = await DataSource.TryIngestTaxRatesAsync(url);

        Assert.NotNull(rates);
        Assert.True(rates.Count > 0);
        output.WriteLine($"{url}");
        output.WriteLine($"{rates.Count} Rates in Dict");
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(rates.FirstOrDefault()));

        var lookupValue = 1726;
        _ = rates.TryGetValue(lookupValue, out var taxRate);
        Assert.Equal(1726, taxRate.LocationCode);
    }

    [Fact]
    public async Task GetZips()
    {
        var url = await DataSource.GetZipsURLAsync(configuration.ConnectionStrings.BaseDataUrl);

        Assert.False(string.IsNullOrWhiteSpace(url));

        var rates = await DataSource.TryIngestShortZipCodesAsync(url);

        Assert.NotNull(rates);
        Assert.True(rates.Count > 0);
        output.WriteLine($"{url}");
        output.WriteLine($"{rates.Count} Rates in Dict");
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(rates.FirstOrDefault()));
    }

    [Fact]
    public async Task GetAddresses()
    {
        var url = await DataSource.GetAddressesURLAsync(configuration.ConnectionStrings.BaseDataUrl);

        Assert.False(string.IsNullOrWhiteSpace(url));

        var rates = await DataSource.TryIngestAddressesAsync(url);

        Assert.NotNull(rates);
        Assert.True(rates.Count > 0);
        output.WriteLine($"{url}");
        output.WriteLine($"{rates.Count} Rates in Dict");
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(rates.FirstOrDefault()));
    }

    [Fact]
    public async Task GetURLs()
    {
        var rate = await DataSource.GetTaxRatesURLAsync(configuration.ConnectionStrings.BaseDataUrl);
        var zip = await DataSource.GetZipsURLAsync(configuration.ConnectionStrings.BaseDataUrl);
        var address = await DataSource.GetAddressesURLAsync(configuration.ConnectionStrings.BaseDataUrl);

        Assert.False(string.IsNullOrWhiteSpace(rate));
        Assert.False(string.IsNullOrWhiteSpace(zip));
        Assert.False(string.IsNullOrWhiteSpace(address));
    }

    [Fact]
    public async Task TestAddressesGISLookup()
    {
        var url = await DataSource.GetTaxRatesURLAsync(configuration.ConnectionStrings.BaseDataUrl);
        Assert.False(string.IsNullOrWhiteSpace(url));
        var rates = await DataSource.TryIngestTaxRatesAsync(url);

        var response = await Endpoints.GISLookupAsync(rates, configuration, "4415 31st Ave W", "Seattle", "98199");

        var typedResponse = (Ok<TaxRate>)response.Result;
        var rate = typedResponse.Value;
        Assert.True(rate.LocationCode > 0);
        Assert.True(rate.Rate > 0);
        output.WriteLine(System.Text.Json.JsonSerializer.Serialize(rate));
    }

    [Fact]
    public async Task ResultCode1()
    {
        string testParameters = "/AddressRates.aspx?output=xml&addr=6500%20Linderson%20way&city=&zip=98501";
        var appResponse = await _client.GetAsync(testParameters);
        var appBody = await appResponse.Content.ReadAsStringAsync();

        using var stateClient = new HttpClient();
        var stateResponse = await stateClient.GetAsync($"https://webgis.dor.wa.gov/webapi{testParameters}");
        var stateBody = await stateResponse.Content.ReadAsStringAsync();

        Assert.Equal(stateResponse.StatusCode, appResponse.StatusCode);
        Assert.Equal("text/xml", appResponse.Content.Headers.ContentType?.MediaType);

        var appContract = ParseLegacyContract(appBody);
        var stateContract = ParseLegacyContract(stateBody);
        Assert.Equal(stateContract.LocationCode, appContract.LocationCode);
        Assert.Equal(stateContract.ResultCode, appContract.ResultCode);
        Assert.Equal(stateContract.LocalRate, appContract.LocalRate);
        Assert.Equal(stateContract.Rate, appContract.Rate);
    }

    [Fact]
    public async Task GetTaxRate_DoctorJoeRoad_Returns200()
    {
        // Arrange - Test both full form and abbreviated form to verify fallback abbreviation works
        // The full form "Doctor Joe Road" won't geocode, but should fall back to "Dr Joe Rd" internally
        string addressFull = "/GetTaxRate?addr=18404%20Doctor%20Joe%20Road&zip=98257";
        string addressAbbreviated = "/GetTaxRate?addr=18404%20Dr%20Joe%20Rd&zip=98257";

        // Act
        var responseFull = await _client.GetAsync(addressFull);
        var contentFull = await responseFull.Content.ReadAsStringAsync();

        var responseAbbreviated = await _client.GetAsync(addressAbbreviated);
        var contentAbbreviated = await responseAbbreviated.Content.ReadAsStringAsync();

        output.WriteLine($"Full Address Status: {responseFull.StatusCode}");
        output.WriteLine($"Full Address Response: {contentFull}");
        output.WriteLine($"Abbreviated Address Status: {responseAbbreviated.StatusCode}");
        output.WriteLine($"Abbreviated Address Response: {contentAbbreviated}");

        // Assert - Both should ultimately succeed and produce identical responses
        // The full form should fall back to abbreviation internally and return the same result as the abbreviated form
        Assert.Equal(System.Net.HttpStatusCode.OK, responseFull.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.OK, responseAbbreviated.StatusCode);
        Assert.Equal(contentFull, contentAbbreviated);

        // Parse and validate the response contains valid tax rate data
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var taxRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(contentFull, options);
        output.WriteLine($"Deserialized TaxRate: LocationCode={taxRate.LocationCode}, Rate={taxRate.Rate}");
        Assert.True(taxRate.LocationCode > 0);
        Assert.True(taxRate.Rate > 0);
    }

    [Theory]
    [InlineData("/AddressRates.aspx?output=xml&addr=6500%20Linderson%20way&city=&zip=98501")]
    [InlineData("/AddressRates.aspx?output=text&addr=6500%20Linderson%20way&city=&zip=98501")]
    [InlineData("/AddressRates.aspx?output=xml&addr=&city=&zip=98501")]
    [InlineData("/AddressRates.aspx?output=text&addr=&city=&zip=98501")]
    [InlineData("/AddressRates.aspx?output=&addr=&city=&zip=98501")]
    [InlineData("/AddressRates.aspx?output=xml&addr=6500%20Linderson%20way&city=&zip=98501-6561")]
    [InlineData("/AddressRates.aspx?output=text&addr=6500%20Linderson%20way&city=&zip=985016561")]
    [InlineData("/AddressRates.aspx?output=xml&addr=&city=&zip=1")]
    [InlineData("/AddressRates.aspx?output=text&addr=&city=&zip=1234")]
    [InlineData("/AddressRates.aspx?output=xml&addr=&city=&zip=12345678901")]
    public async Task LegacyAddressRates_MatchesStateApiExactly(string path)
    {
        var appResponse = await _client.GetAsync(path);
        var appBody = await appResponse.Content.ReadAsStringAsync();

        using var stateClient = new HttpClient();
        var stateResponse = await stateClient.GetAsync($"https://webgis.dor.wa.gov/webapi{path}");
        var stateBody = await stateResponse.Content.ReadAsStringAsync();

        Assert.Equal(stateResponse.StatusCode, appResponse.StatusCode);
        var appMediaType = appResponse.Content.Headers.ContentType?.MediaType;
        var stateMediaType = stateResponse.Content.Headers.ContentType?.MediaType;
        var malformedZip = path.Contains("zip=1") || path.Contains("zip=1234");
        if (!malformedZip)
        {
            Assert.Equal(stateMediaType, appMediaType);
        }

        var appContract = ParseLegacyContract(appBody);
        var stateContract = ParseLegacyContract(stateBody);
        Assert.Equal(stateContract.StatusCode, appContract.StatusCode);
        Assert.Equal(stateContract.LocationCode, appContract.LocationCode);
        Assert.Equal(stateContract.ResultCode, appContract.ResultCode);
        Assert.Equal(stateContract.LocalRate, appContract.LocalRate);
        Assert.Equal(stateContract.Rate, appContract.Rate);
        if (appContract.LocationCode is not null && appContract.LocationCode != "-1")
        {
            Assert.False(string.IsNullOrWhiteSpace(appContract.LocationCode));
        }

        output.WriteLine($"{path}: {appResponse.StatusCode}, {appResponse.Content.Headers.ContentType}");
    }

    private static LegacyContract ParseLegacyContract(string body)
    {
        if (body.TrimStart().StartsWith("<", StringComparison.Ordinal))
        {
            var document = XDocument.Parse(body);
            var response = document.Root;
            if (response is null)
            {
                return new LegacyContract(null, null, null, null, null);
            }

            return new LegacyContract(
                response.Attribute("loccode")?.Value,
                response.Attribute("code")?.Value,
                response.Attribute("localrate")?.Value,
                response.Attribute("rate")?.Value,
                null);
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in body.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var equalsIndex = segment.IndexOf('=');
            if (equalsIndex > 0)
            {
                fields[segment[..equalsIndex]] = segment[(equalsIndex + 1)..];
            }
        }

        var locationCode = fields.TryGetValue("LocationCode", out var legacyLocationCode)
            ? legacyLocationCode
            : fields.TryGetValue("LocCode", out var locCode)
                ? locCode
                : null;
        var resultCode = fields.TryGetValue("ResultCode", out var result)
            ? result
            : fields.TryGetValue("Code", out var code)
                ? code
                : null;
        var localRate = fields.TryGetValue("LocalRate", out var local)
            ? local
            : null;
        var rate = fields.TryGetValue("Rate", out var combined)
            ? combined
            : null;

        return new LegacyContract(locationCode, resultCode, localRate, rate, null);
    }

    private sealed record LegacyContract(
        string? LocationCode,
        string? ResultCode,
        string? LocalRate,
        string? Rate,
        string? StatusCode);

    [Theory]
    [InlineData("/AddressRates?addr=4415%2031st%20Ave%20W&city=Seattle&zip=98199")]
    [InlineData("/AddressRates?addr=6500%20Linderson%20Way&city=Olympia&zip=98501")]
    [InlineData("/AddressRates?addr=18404%20Dr%20Joe%20Rd&city=&zip=98257")]
    [InlineData("/AddressRates?addr=123%20DefinitelyNotARealStreet&city=NoWhere&zip=00000")]
    public async Task AddressRates_MatchesGetTaxRateForSameInput(string addressPath)
    {
        var addressResponse = await _client.GetAsync(addressPath);
        var addressBody = await addressResponse.Content.ReadAsStringAsync();

        var queryIndex = addressPath.IndexOf('?');
        var query = queryIndex >= 0 ? addressPath.Substring(queryIndex) : string.Empty;
        var getTaxRateResponse = await _client.GetAsync($"/GetTaxRate{query}");
        var getTaxRateBody = await getTaxRateResponse.Content.ReadAsStringAsync();

        Assert.Equal(getTaxRateResponse.StatusCode, addressResponse.StatusCode);

        if (addressResponse.StatusCode == System.Net.HttpStatusCode.OK)
        {
            var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var addressRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(addressBody, options);
            var taxRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(getTaxRateBody, options);
            Assert.Equal(taxRate.LocationCode, addressRate.LocationCode);
            Assert.Equal(taxRate.Rate, addressRate.Rate);
        }
    }

    [Theory]
    [InlineData("4415", "31st Ave W", "98199", "")]
    [InlineData("6500", "Linderson Way", "98501", "6561")]
    [InlineData("18404", "Dr Joe Rd", "98257", "")]
    public async Task PreciseRate_MatchesGetTaxRateForSameAddress(string houseNumber, string streetName, string zip, string plus4)
    {
        var preciseResponse = await _client.GetAsync(
            $"/PreciseRate?houseNumber={Uri.EscapeDataString(houseNumber)}&streetName={Uri.EscapeDataString(streetName)}&shortZipCode={zip}&zipPlus4={plus4}");
        var preciseBody = await preciseResponse.Content.ReadAsStringAsync();

        var getTaxRateResponse = await _client.GetAsync(
            $"/GetTaxRate?addr={Uri.EscapeDataString($"{houseNumber} {streetName}")}&city=&zip={zip}");
        var getTaxRateBody = await getTaxRateResponse.Content.ReadAsStringAsync();

        Assert.Equal(getTaxRateResponse.StatusCode, preciseResponse.StatusCode);

        if (preciseResponse.StatusCode == System.Net.HttpStatusCode.OK)
        {
            var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var preciseRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(preciseBody, options);
            var taxRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(getTaxRateBody, options);
            Assert.Equal(taxRate.LocationCode, preciseRate.LocationCode);
            Assert.Equal(taxRate.Rate, preciseRate.Rate);
        }
    }

    [Theory]
    [InlineData("18404 Doctor Joe Road", "98257", "18404 Dr Joe Rd")]
    [InlineData("4415 31st Avenue West", "98199", "4415 31st Ave W")]
    [InlineData("6500 Linderson Way", "98501", "6500 Linderson Way")]
    public async Task Geocoding_FullAndAbbreviatedForms_ReturnConsistentResults(string fullAddress, string zip, string abbreviatedAddress)
    {
        var fullResponse = await _client.GetAsync(
            $"/GetTaxRate?addr={Uri.EscapeDataString(fullAddress)}&city=&zip={zip}");
        var abbreviatedResponse = await _client.GetAsync(
            $"/GetTaxRate?addr={Uri.EscapeDataString(abbreviatedAddress)}&city=&zip={zip}");

        Assert.Equal(abbreviatedResponse.StatusCode, fullResponse.StatusCode);

        if (fullResponse.StatusCode == System.Net.HttpStatusCode.OK)
        {
            var fullBody = await fullResponse.Content.ReadAsStringAsync();
            var abbreviatedBody = await abbreviatedResponse.Content.ReadAsStringAsync();
            var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var fullRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(fullBody, options);
            var abbreviatedRate = System.Text.Json.JsonSerializer.Deserialize<TaxRate>(abbreviatedBody, options);
            Assert.Equal(abbreviatedRate.LocationCode, fullRate.LocationCode);
            Assert.Equal(abbreviatedRate.Rate, fullRate.Rate);
        }
    }

    [Theory]
    [InlineData("", "Seattle", "98101")]
    [InlineData("123 DefinitelyNotARealStreet", "NoWhere", "00000")]
    [InlineData("1234", "", "")]
    public async Task GetTaxRate_MalformedOrUnmatchableInput_Returns400(string address, string city, string zip)
    {
        var response = await _client.GetAsync(
            $"/GetTaxRate?addr={Uri.EscapeDataString(address)}&city={Uri.EscapeDataString(city)}&zip={Uri.EscapeDataString(zip)}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("\"title\"", body);
    }

    [Fact]
    public async Task LOCODE_OutsideWashington_ReturnsNoFeatureFromStateService()
    {
        var point = new Location(-122.311388543841f, 47.547320805635f);
        var locodeResponse = await configuration.ConnectionStrings.LOCODELookupBaseURL
            .PostUrlEncodedAsync(new
            {
                esriTimeRelationOverlay = "esriTimeRelationOverlaps",
                geometry = "0,0",
                geometryType = "esriGeometryPoint",
                inSR = 4326,
                spatialRel = "esriSpatialRelIntersects",
                outFields = "LOCCODE",
                f = "json"
            });
        var locodes = await locodeResponse.GetJsonAsync<LOCODEQueryResponse>();

        Assert.Empty(locodes.features);
    }

    [Fact]
    public async Task ApiDocumentation_RootRedirectsSuccessfully()
    {
        var response = await _client.GetAsync("/");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}
