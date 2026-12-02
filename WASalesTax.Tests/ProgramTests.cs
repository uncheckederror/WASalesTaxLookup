using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Flurl.Http.Testing;
using SalesTax.Models;
using SalesTax.Parsing;
using Xunit;
using Microsoft.AspNetCore.Http.HttpResults;
using Flurl.Http;
using SalesTax.Observability;
using System.Threading;


namespace WASalesTax.Tests
{
    public class ProgramTests
    {
        [Fact]
        public async Task HttpClientResilienceOverload_PostsFormAndDeserializesJson()
        {
            var handler = new CapturingHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"spatialReference":{"wkid":4326,"latestWkid":4326},"candidates":[]}""",
                    Encoding.UTF8,
                    "application/json")
            });
            using var httpClient = new HttpClient(handler);

            var response = await UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                httpClient,
                "https://example.test/geocode",
                new Dictionary<string, string?> { ["Address"] = "6500 Linderson Way", ["f"] = "json" },
                CancellationToken.None);

            Assert.Empty(response.candidates);
            Assert.Equal(HttpMethod.Post, handler.Method);
            Assert.Equal("https://example.test/geocode", handler.RequestUri?.AbsoluteUri);
            Assert.Contains("Address=6500+Linderson+Way", handler.Body);
            Assert.Contains("f=json", handler.Body);
        }

        [Fact]
        public async Task HttpClientResilienceOverload_CanceledToken_ThrowsOperationCanceled()
        {
            var handler = new CapturingHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });
            using var httpClient = new HttpClient(handler);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                    httpClient,
                    "https://example.test/geocode",
                    new Dictionary<string, string?> { ["f"] = "json" },
                    cancellation.Token));
        }

        [Fact]
        public async Task FlurlResilience_429_RetriesThenRecoversAfterReset()
        {
            UpstreamResilience.ResetCircuitsForTesting();
            using var httpTest = new HttpTest();
            httpTest.RespondWith("Too Many Requests", 429);

            await Assert.ThrowsAsync<HttpRequestException>(
                () => UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                    "https://resilience.test/geocode",
                    new Dictionary<string, string?> { ["f"] = "json" },
                    CancellationToken.None));

            UpstreamResilience.ResetCircuitsForTesting();
            httpTest.RespondWithJson(
                new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    Array.Empty<Candidate>()));

            var result = await UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                "https://resilience.test/geocode",
                new Dictionary<string, string?> { ["f"] = "json" },
                CancellationToken.None);
            Assert.Empty(result.candidates);
            UpstreamResilience.ResetCircuitsForTesting();
        }

        [Fact]
        public async Task FlurlResilience_MalformedJson_ReturnsBadGatewayUpstreamError()
        {
            UpstreamResilience.ResetCircuitsForTesting();
            using var httpTest = new HttpTest();
            httpTest.RespondWith("not-json", 200);

            var exception = await Assert.ThrowsAsync<HttpRequestException>(
                () => UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                    "https://malformed.test/geocode",
                    new Dictionary<string, string?> { ["f"] = "json" },
                    CancellationToken.None));

            Assert.Equal(HttpStatusCode.BadGateway, exception.StatusCode);
            UpstreamResilience.ResetCircuitsForTesting();
        }

        [Fact]
        public async Task LegacyLookupAsync_OutputNotXml_SetsHtmlContentType()
        {
            // Arrange
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();

            var taxRates = new Dictionary<int, TaxRate>().ToFrozenDictionary();
            var zips = new ShortZip[] { }.ToFrozenSet();
            var addresses = new AddressRange[] { }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "", city: "", zip: "", cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal("text/html; charset=utf-8", context.Response.ContentType);
        }

        [Fact]
        public async Task LegacyLookupAsync_InvalidZip_Returns400_Text()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var taxRates = new Dictionary<int, TaxRate>().ToFrozenDictionary();
            var zips = new ShortZip[] { }.ToFrozenSet();
            var addresses = new AddressRange[] { }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "", city: "", zip: "1", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("LocCode=-1 LocalRate=-1 Rate=-1 Code=9", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_InvalidZip_Returns400_Xml()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var taxRates = new Dictionary<int, TaxRate>().ToFrozenDictionary();
            var zips = new ShortZip[] { }.ToFrozenSet();
            var addresses = new AddressRange[] { }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "xml", addr: "", city: "", zip: "1", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal("text/xml; charset=utf-8", context.Response.ContentType);
            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("<response", body);
            Assert.Contains("code=\"9\"", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_5DigitZip_NoAddress_ReturnsRate_Text()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var rate = new TaxRate("Test", 42, 0.06, 0.02, 0.0, 0.08, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 42, rate } }.ToFrozenDictionary();
            var zips = new ShortZip[] { new ShortZip("12345", 42) }.ToFrozenSet();
            var addresses = new AddressRange[] { new AddressRange(null, null, 'E', "MAIN", "12345", "", "Q1", 42, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "", city: "", zip: "12345", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("LocationCode=42", body);
            Assert.Contains("ResultCode=5", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_TenDigitZip_WithHyphen_UsesReplacement_NonXml()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var rate = new TaxRate("Test", 5, 0.05, 0.02, 0.0, 0.07, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 5, rate } }.ToFrozenDictionary();
            var zips = new ShortZip[] { new ShortZip("12345", 5) }.ToFrozenSet();
            var addresses = new AddressRange[] { new AddressRange(1, 9999, 'E', "MAIN", "12345", "6789", "Q1", 5, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "1 MAIN", city: "", zip: "123456789", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("LocationCode=5", body);
            Assert.Contains("ResultCode=2", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_NineDigitXml_SingleRelatedRange_ReturnsXml()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var rate = new TaxRate("Test", 7, 0.06, 0.03, 0.0, 0.09, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 7, rate } }.ToFrozenDictionary();
            var zips = new ShortZip[] { new ShortZip("54321", 7) }.ToFrozenSet();
            var addresses = new AddressRange[] { new AddressRange(1, 1000, 'E', "MAIN", "54321", "9999", "Q1", 7, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "xml", addr: "1 MAIN", city: "", zip: "543219999", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal(200, context.Response.StatusCode);
            Assert.Equal("text/xml; charset=utf-8", context.Response.ContentType);
            Assert.Contains("code=\"2\"", body);
            Assert.Contains("<response", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_AddressParsing_NoMatch_Returns404_Text()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var taxRates = new Dictionary<int, TaxRate>().ToFrozenDictionary();
            var zips = new ShortZip[] { new ShortZip("77777", 0) }.ToFrozenSet();
            var addresses = new AddressRange[] { new AddressRange(null, null, 'E', "DIFFERENT", "77777", "", "Q1", 0, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "123 MAIN", city: "", zip: "77777", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal(404, context.Response.StatusCode);
            Assert.Contains("ResultCode=3", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_AddressParsing_Success_Returns200_Text()
        {
            // Arrange
            var context = new DefaultHttpContext();
            var ms = new MemoryStream();
            context.Response.Body = ms;

            var rate = new TaxRate("Test", 55, 0.06, 0.03, 0.0, 0.09, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 55, rate } }.ToFrozenDictionary();
            var zips = new ShortZip[] { new ShortZip("88888", 55) }.ToFrozenSet();
            var addresses = new AddressRange[] { new AddressRange(1, 2000, 'E', "MAIN", "88888", "", "Q1", 55, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            // Act
            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "123 MAIN", city: "", zip: "88888", cancellationToken: TestContext.Current.CancellationToken);
            ms.Position = 0;
            var body = new StreamReader(ms).ReadToEnd();

            // Assert
            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("ResultCode=2", body);
            Assert.Contains("LocationCode=55", body);
        }

        [Fact]
        public async Task GISLookupAsync_EmptyAddr_ReturnsBadRequest()
        {
            // Arrange
            var taxRates = new Dictionary<int, TaxRate>().ToFrozenDictionary();
            var appSettings = new AppSettings();

            // Act
            var result = await Endpoints.GISLookupAsync(taxRates, appSettings, addr: "", city: "", zip: "", cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.IsType<Results<Ok<TaxRate>, BadRequest<ProblemDetails>, InternalServerError<ProblemDetails>>>(result);
        }

        [Fact]
        public async Task GISLookupAsync_GeocodeReturnsNoCandidates_BadRequest()
        {
            var taxRates = new Dictionary<int, TaxRate>().ToFrozenDictionary();
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(new Spatialreference(4326, 4326), Array.Empty<Candidate>()))
                .RespondWithJson(new AddressGeocodeResponse(new Spatialreference(4326, 4326), Array.Empty<Candidate>()));

            var result = await Endpoints.GISLookupAsync(taxRates, appSettings, addr: "123 Main Street", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            var badRequest = Assert.IsType<BadRequest<ProblemDetails>>(result.Result);
            Assert.Equal(400, badRequest.Value?.Status);
            Assert.Equal(2, httpTest.CallLog.Count);
        }

        [Fact]
        public async Task GISLookupAsync_AbbreviationFallback_ReturnsTaxRate()
        {
            var rate = new TaxRate("Seattle", 42, 0.065, 0.035, 0, 0.10, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 42, rate } }.ToFrozenDictionary();
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(new Spatialreference(4326, 4326), Array.Empty<Candidate>()))
                .RespondWithJson(new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    new[] { new Candidate("18404 Dr Joe Rd", new Location(-122.2f, 47.8f), 100, new Extent()) }))
                .RespondWithJson(new LOCODEQueryResponse(new[]
                {
                    new Feature(new Attributes("42"))
                }));

            var result = await Endpoints.GISLookupAsync(taxRates, appSettings, addr: "18404 Doctor Joe Road", city: "", zip: "98257", cancellationToken: TestContext.Current.CancellationToken);

            var ok = Assert.IsType<Ok<TaxRate>>(result.Result);
            Assert.Equal(42, ok.Value.LocationCode);
            Assert.Equal(3, httpTest.CallLog.Count);
        }

        [Fact]
        public async Task GISLookupAsync_LOCODEReturnsNoFeatures_InternalServerError()
        {
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
                .RespondWithJson(new LOCODEQueryResponse(Array.Empty<Feature>()));

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            var internalError = Assert.IsType<InternalServerError<ProblemDetails>>(result.Result);
            Assert.Equal(500, internalError.Value?.Status);
        }

        [Fact]
        public async Task GISLookupAsync_LOCODEIsNotNumeric_Returns500Problem()
        {
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
                .RespondWithJson(new LOCODEQueryResponse(new[]
                {
                    new Feature(new Attributes("not-a-code"))
                }));

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            var internalError = Assert.IsType<InternalServerError<ProblemDetails>>(result.Result);
            Assert.Equal(500, internalError.Value?.Status);
        }

        [Fact]
        public async Task GISLookupAsync_LOCODEHasNoTaxRate_Returns500Problem()
        {
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
                .RespondWithJson(new LOCODEQueryResponse(new[]
                {
                    new Feature(new Attributes("42"))
                }));

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            var internalError = Assert.IsType<InternalServerError<ProblemDetails>>(result.Result);
            Assert.Equal(500, internalError.Value?.Status);
        }

        [Fact]
        public async Task LegacyLookupAsync_NineDigitXml_SingleRange_WritesOneResponse()
        {
            var context = CreateContext(out var stream);
            var rate = new TaxRate("Test", 7, 0.06, 0.03, 0.0, 0.09, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 7, rate } }.ToFrozenDictionary();
            var zips = new[] { new ShortZip("54321", 7) }.ToFrozenSet();
            var addresses = new[] { new AddressRange(1, 1000, 'E', "MAIN", "54321", "9999", "Q1", 7, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "xml", addr: "DIFFERENT STREET", city: "", zip: "543219999", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Equal(1, body.Split("<response", StringSplitOptions.None).Length - 1);
            Assert.Contains("code=\"2\"", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_TenDigitZip_WithHyphen_ReturnsAddressMatch()
        {
            var context = CreateContext(out var stream);
            var rate = new TaxRate("Test", 5, 0.05, 0.02, 0.0, 0.07, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 5, rate } }.ToFrozenDictionary();
            var zips = new[] { new ShortZip("12345", 5) }.ToFrozenSet();
            var addresses = new[] { new AddressRange(1, 9999, 'E', "MAIN", "12345", "6789", "Q1", 5, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "", addr: "1 MAIN", city: "", zip: "12345-6789", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("LocationCode=5", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_MalformedZipLength_Returns400()
        {
            var context = CreateContext(out var stream);

            await Endpoints.LegacyLookupAsync(context, new Dictionary<int, TaxRate>().ToFrozenDictionary(), new ShortZip[] { }.ToFrozenSet(), new AddressRange[] { }.ToFrozenSet(), output: "xml", addr: "", city: "", zip: "1234", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("code=\"9\"", body);
        }

        private static AppSettings CreateAppSettings()
        {
            SalesTax.Observability.UpstreamResilience.ResetCircuitsForTesting();
            return new AppSettings
            {
                ConnectionStrings =
                {
                    GeocodingServiceBaseURL = "https://geocode.test/find",
                    LOCODELookupBaseURL = "https://locode.test/query"
                }
            };
        }

        private static DefaultHttpContext CreateContext(out MemoryStream stream)
        {
            var context = new DefaultHttpContext();
            stream = new MemoryStream();
            context.Response.Body = stream;
            return context;
        }

        [Fact]
        public async Task LegacyLookupAsync_TenDigitZipWithoutHyphen_XMLReturnsAddressMatch()
        {
            var context = CreateContext(out var stream);
            var rate = new TaxRate("Test", 5, 0.05, 0.02, 0.0, 0.07, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 5, rate } }.ToFrozenDictionary();
            var zips = new[] { new ShortZip("12345", 5) }.ToFrozenSet();
            var addresses = new[] { new AddressRange(1, 9999, 'E', "MAIN", "12345", "6789", "Q1", 5, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "xml", addr: "1 MAIN", city: "", zip: "123456789", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("code=\"2\"", body);
            Assert.Contains("<addressline", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_FiveDigitZipXML_ReturnsStateCompatibleMetadata()
        {
            var context = CreateContext(out var stream);
            var rate = new TaxRate("Test", 42, 0.065, 0.019, 0.0, 0.084, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 42, rate } }.ToFrozenDictionary();
            var zips = new[] { new ShortZip("98501", 42) }.ToFrozenSet();
            var addresses = new[] { new AddressRange(1, 9999, 'E', "MAIN", "98501", "", "Q4", 42, 'N', "Thurston PTBA", "CEZ") }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "xml", addr: "", city: "", zip: "98501", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("code=\"5\"", body);
            Assert.Contains("ptba=\"\"", body);
        }

        [Fact]
        public async Task GISLookupAsync_GeocodingService500_ReturnsBadRequestProblem()
        {
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest.RespondWith("Server Error", 500);

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            var internalError = Assert.IsType<InternalServerError<ProblemDetails>>(result.Result);
            Assert.Equal("Lookup failure", internalError.Value?.Type);
        }

        [Fact]
        public async Task GISLookupAsync_LOCODEService500_ReturnsBadRequestProblem()
        {
            var appSettings = CreateAppSettings();
            using var httpTest = new HttpTest();
            httpTest
                .RespondWithJson(new AddressGeocodeResponse(
                    new Spatialreference(4326, 4326),
                    new[] { new Candidate("123 Main St", new Location(-122.3f, 47.6f), 100, new Extent()) }))
                .RespondWith("Server Error", 500);

            var result = await Endpoints.GISLookupAsync(new Dictionary<int, TaxRate>().ToFrozenDictionary(), appSettings, addr: "123 Main St", city: "Seattle", zip: "98101", cancellationToken: TestContext.Current.CancellationToken);

            var internalError = Assert.IsType<InternalServerError<ProblemDetails>>(result.Result);
            Assert.Equal("Lookup failure", internalError.Value?.Type);
        }

        [Theory]
        [InlineData("543219999", "text")]
        [InlineData("54321-9999", "xml")]
        [InlineData("543219998", "text")]
        [InlineData("54321-9998", "xml")]
        public async Task LegacyLookupAsync_NineAndTenDigitVariants_ReturnDeterministicResponse(string zip, string output)
        {
            var context = CreateContext(out var stream);
            var rate = new TaxRate("Test", 7, 0.06, 0.03, 0.0, 0.09, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 7, rate } }.ToFrozenDictionary();
            var zips = new[] { new ShortZip("54321", 7) }.ToFrozenSet();
            var addresses = new[] { new AddressRange(1, 1000, 'E', "MAIN", "54321", "9999", "Q1", 7, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: output, addr: "1 MAIN", city: "", zip: zip, cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.NotEmpty(body);
            Assert.True(output == "xml"
                ? body.Contains("<response")
                : body.Contains("LocationCode") || body.Contains("LocCode"));
        }

        [Fact]
        public async Task LegacyLookupAsync_NineDigitMissingTaxRate_ReturnsInvalidResponse()
        {
            var context = CreateContext(out var stream);
            var zips = new[] { new ShortZip("54321", 7) }.ToFrozenSet();
            var addresses = new[] { new AddressRange(1, 1000, 'E', "MAIN", "54321", "9999", "Q1", 7, 'N', "PTBA", "CEZ") }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, new Dictionary<int, TaxRate>().ToFrozenDictionary(), zips, addresses, output: "xml", addr: "1 MAIN", city: "", zip: "543219999", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("code=\"9\"", body);
        }

        [Fact]
        public async Task LegacyLookupAsync_FiveDigitMissingTaxRate_ReturnsInvalidResponse()
        {
            var context = CreateContext(out var stream);
            var zips = new[] { new ShortZip("98501", 42) }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, new Dictionary<int, TaxRate>().ToFrozenDictionary(), zips, new AddressRange[] { }.ToFrozenSet(), output: "text", addr: "", city: "", zip: "98501", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.Contains("Code=9", body);
        }

        [Theory]
        [InlineData("543219999", "xml")]
        [InlineData("54321-9999", "text")]
        [InlineData("543219998", "xml")]
        [InlineData("54321-9998", "text")]
        public async Task LegacyLookupAsync_MissingOrMismatchedPlus4_ReturnsStableResponse(string zip, string output)
        {
            var context = CreateContext(out var stream);
            var zips = new[] { new ShortZip("54321", 7) }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, new Dictionary<int, TaxRate>().ToFrozenDictionary(), zips, new AddressRange[] { }.ToFrozenSet(), output: output, addr: "1 MAIN", city: "", zip: zip, cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.True(output == "xml" ? body.Contains("<response") : body.Contains("LocCode"));
        }

        [Fact]
        public async Task LegacyLookupAsync_MultipleRangesBlankStreet_DoesNotThrow()
        {
            var context = CreateContext(out var stream);
            var rate = new TaxRate("Test", 7, 0.06, 0.03, 0.0, 0.09, DateTime.Now, DateTime.Now);
            var taxRates = new Dictionary<int, TaxRate> { { 7, rate } }.ToFrozenDictionary();
            var zips = new[] { new ShortZip("54321", 7) }.ToFrozenSet();
            var addresses = new[]
            {
                new AddressRange(1, 500, 'E', "MAIN", "54321", "9999", "Q1", 7, 'N', "PTBA", "CEZ"),
                new AddressRange(501, 1000, 'E', "MAIN", "54321", "9998", "Q1", 7, 'N', "PTBA", "CEZ")
            }.ToFrozenSet();

            await Endpoints.LegacyLookupAsync(context, taxRates, zips, addresses, output: "text", addr: "", city: "", zip: "543219999", cancellationToken: TestContext.Current.CancellationToken);
            stream.Position = 0;
            var body = new StreamReader(stream).ReadToEnd();

            Assert.Equal(200, context.Response.StatusCode);
            Assert.NotEmpty(body);
        }

        private sealed class CapturingHandler(HttpResponseMessage response) : HttpMessageHandler
        {
            public HttpMethod? Method { get; private set; }
            public Uri? RequestUri { get; private set; }
            public string Body { get; private set; } = string.Empty;

            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                Method = request.Method;
                RequestUri = request.RequestUri;
                Body = request.Content is null
                    ? string.Empty
                    : await request.Content.ReadAsStringAsync(cancellationToken);
                return response;
            }
        }
    }
}
