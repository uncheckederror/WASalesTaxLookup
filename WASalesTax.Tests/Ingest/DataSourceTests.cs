using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System.Globalization;
using System.Linq;
using Flurl.Http.Testing;
using SalesTax.Ingest;
using SalesTax.Models;
using SalesTax.Parsing;
using Xunit;

namespace WASalesTax.Tests.Ingest
{
    public class DataSourceTests
    {
        [Fact]
        public async Task LoadAsync_CanceledToken_ThrowsOperationCanceled()
        {
            var ingestor = new TaxDataSnapshotIngestor();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => ingestor.LoadAsync(
                    new AppSettings(),
                    maxAttempts: 1,
                    retryIntervalMinutes: 1,
                    cancellationToken: cancellation.Token));
        }

        private static string DateString(DateTime date)
        {
            return date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        }

        [Fact]
        public async Task GetTaxRatesURLAsync_ServerHasFile_ReturnsInitialUrl()
        {
            // Arrange
            var period = new Period(DateTime.Now);
            var rateBaseFile = $"Rates_{period.Year.ToString()[2..]}Q{period.PeriodNumber}";
            var dateSegment = $"/{period.Year}-{period.Month:00}/";

            using var server = new SimpleHttpFileServer(CreateZipBytes("dummy.txt", "hello world"));
            var baseUrl = server.BaseUrl;
            var expected = $"{baseUrl}{dateSegment}{rateBaseFile}.zip";

            // Act
            var result = await DataSource.GetTaxRatesURLAsync(baseUrl, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(expected, result);
        }

        [Fact]
        public async Task GetZipsURLAsync_ServerHasFile_ReturnsInitialUrl()
        {
            // Arrange
            var period = new Period(DateTime.Now);
            var zipBaseFile = $"Zip4Q{period.PeriodNumber}{period.Year.ToString()[2..]}C";
            var dateSegment = $"/{period.Year}-{period.Month:00}/";

            using var server = new SimpleHttpFileServer(CreateZipBytes("dummy.txt", "zip content"));
            var baseUrl = server.BaseUrl;
            var expected = $"{baseUrl}{dateSegment}{zipBaseFile}.zip";

            // Act
            var result = await DataSource.GetZipsURLAsync(baseUrl, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(expected, result);
        }

        [Fact]
        public async Task GetAddressesURLAsync_ServerHasFile_ReturnsInitialUrl()
        {
            // Arrange
            var period = new Period(DateTime.Now);
            var stateFile = $"State_{period.Year.ToString()[2..]}Q{period.PeriodNumber}";
            var dateSegment = $"/{period.Year}-{period.Month:00}/";

            using var server = new SimpleHttpFileServer(CreateZipBytes("dummy.txt", "addresses"));
            var baseUrl = server.BaseUrl;
            var expected = $"{baseUrl}{dateSegment}{stateFile}.zip";

            // Act
            var result = await DataSource.GetAddressesURLAsync(baseUrl, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(expected, result);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_DownloadThrows_ReturnsEmptyFrozenSet()
        {
            // Arrange
            // Use an address that refuses connection to force an exception in DownloadFileAsync
            var badUrl = "http://127.0.0.1:9/nonexistent.zip"; // port 9 is typically closed

            // Act
            var result = await DataSource.TryIngestAddressesAsync(badUrl, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.NotNull(result);
            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_DownloadThrows_ReturnsEmptyFrozenDictionary()
        {
            // Arrange
            var badUrl = "http://127.0.0.1:9/nonexistent.zip";

            // Act
            var result = await DataSource.TryIngestTaxRatesAsync(badUrl, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.NotNull(result);
            Assert.Empty(result);
        }

        private static byte[] CreateZipBytes(string entryName, string content)
        {
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                var entry = archive.CreateEntry(entryName);
                using var es = entry.Open();
                var data = Encoding.UTF8.GetBytes(content);
                es.Write(data, 0, data.Length);
            }
            ms.Position = 0;
            return ms.ToArray();
        }

        private sealed class SimpleHttpFileServer : IDisposable
        {
            private readonly HttpListener _listener;
            private readonly byte[] _payload;
            private readonly Func<string, byte[]>? _payloadFactory;
            public string BaseUrl { get; }

            public SimpleHttpFileServer(byte[] payload)
            {
                _payload = payload;
                _payloadFactory = null;
                _listener = new HttpListener();
                var port = GetRandomUnusedPort();
                BaseUrl = $"http://localhost:{port}";
                _listener.Prefixes.Add(BaseUrl + "/");
                _listener.Start();
                _listener.BeginGetContext(HandleRequest, null);
            }

            public SimpleHttpFileServer(Func<string, byte[]> payloadFactory)
            {
                _payload = Array.Empty<byte>();
                _payloadFactory = payloadFactory;
                _listener = new HttpListener();
                var port = GetRandomUnusedPort();
                BaseUrl = $"http://localhost:{port}";
                _listener.Prefixes.Add(BaseUrl + "/");
                _listener.Start();
                _listener.BeginGetContext(HandleRequest, null);
            }

            private void HandleRequest(IAsyncResult ar)
            {
                try
                {
                    var ctx = _listener.EndGetContext(ar);
                    var payload = _payloadFactory?.Invoke(ctx.Request.RawUrl ?? string.Empty) ?? _payload;
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/zip";
                    ctx.Response.ContentLength64 = payload.Length;
                    ctx.Response.OutputStream.Write(payload, 0, payload.Length);
                    ctx.Response.OutputStream.Close();
                    _listener.BeginGetContext(HandleRequest, null);
                }
                catch (ObjectDisposedException)
                {
                    // listener closed
                }
                catch
                {
                    // ignore other errors in test server
                }
            }

            private static int GetRandomUnusedPort()
            {
                var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                listener.Start();
                var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                listener.Stop();
                return port;
            }

            public void Dispose()
            {
                try
                {
                    _listener.Stop();
                    _listener.Close();
                }
                catch
                {
                    // ignore
                }
            }
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_ServerHasCsvInZip_ExtractsAndReturnsSet()
        {
            // Arrange
            var csvContent = "98101,foo,bar,1\n98102,foo,bar,2\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("zips.csv", csvContent));
            var url = server.BaseUrl + "/zips.zip";

            // Act
            var result = await DataSource.TryIngestShortZipCodesAsync(url, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.NotNull(result);
            Assert.Equal(2, result.Count);

            var found1 = false;
            var found2 = false;
            foreach (var s in result)
            {
                if (s.Zip == "98101" && s.LocationCode == 1) found1 = true;
                if (s.Zip == "98102" && s.LocationCode == 2) found2 = true;
            }

            Assert.True(found1);
            Assert.True(found2);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_DownloadThrows_ReturnsEmptyFrozenSet()
        {
            // Arrange
            var badUrl = "http://127.0.0.1:9/nonexistent.zip";

            // Act
            var result = await DataSource.TryIngestShortZipCodesAsync(badUrl, cancellationToken: TestContext.Current.CancellationToken);

            // Assert
            Assert.NotNull(result);
            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_ArchiveContainsTraversal_ReturnsEmptyFrozenSet()
        {
            var csvContent = "98101,foo,bar,1\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("../outside.csv", csvContent));
            var url = server.BaseUrl + "/zips.zip";

            var result = await DataSource.TryIngestShortZipCodesAsync(url, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_ArchiveContainsDuplicateEntries_ReturnsEmptySet()
        {
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                var first = archive.CreateEntry("addresses.txt");
                using (var stream = first.Open())
                {
                    stream.Write(Encoding.UTF8.GetBytes("ADDR_LOW,ADDR_HIGH\n1,999\n"));
                }
                var second = archive.CreateEntry("addresses.txt");
                using (var stream = second.Open())
                {
                    stream.Write(Encoding.UTF8.GetBytes("ADDR_LOW,ADDR_HIGH\n1000,1999\n"));
                }
            }
            ms.Position = 0;
            using var server = new SimpleHttpFileServer(ms.ToArray());

            var result = await DataSource.TryIngestAddressesAsync(
                server.BaseUrl + "/addresses.zip",
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_ArchiveBombCompressionRatio_ReturnsEmptySet()
        {
            var repeated = new string('0', 2 * 1024 * 1024);
            using var server = new SimpleHttpFileServer(
                CreateZipBytes("addresses.txt", repeated));

            var result = await DataSource.TryIngestAddressesAsync(
                server.BaseUrl + "/addresses.zip",
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_ValidZip_ReturnsParsedRate()
        {
            var csvContent =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Seattle,42,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("rates.csv", csvContent));
            var url = server.BaseUrl + "/rates.zip";

            var result = await DataSource.TryIngestTaxRatesAsync(url, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.TryGetValue(42, out var rate));
            Assert.Equal("Seattle", rate.Name);
            Assert.Equal(0.10, rate.Rate);
            Assert.Equal(DateTime.Now.AddYears(-1).Date, rate.EffectiveDate);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_ValidZip_ReturnsParsedRange()
        {
            var csvContent =
                "ADDR_LOW,ADDR_HIGH,ODD_EVEN,STREET,ZIP,PLUS4,PERIOD,CODE,RTA,PTBA_NAME,CEZ_NAME\n" +
                "1,999,E,MAIN,12345,6789,Q1,42,N,PTBA,CEZ\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("addresses.txt", csvContent));
            var url = server.BaseUrl + "/addresses.zip";

            var result = await DataSource.TryIngestAddressesAsync(url, cancellationToken: TestContext.Current.CancellationToken);

            var range = Assert.Single(result);
            Assert.Equal("MAIN", range.Street);
            Assert.Equal("12345", range.ZipCode);
            Assert.Equal("6789", range.ZipCodePlus4);
            Assert.Equal(42, range.LocationCode);
        }

        [Fact]
        public async Task GetTaxRatesURLAsync_NoFileFound_ThrowsInsteadOfLooping()
        {
            using var httpTest = new HttpTest();
            httpTest.RespondWith("Not Found", 404);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => DataSource.GetTaxRatesURLAsync("https://missing.test", cancellationToken: TestContext.Current.CancellationToken));

            Assert.True(httpTest.CallLog.Count <= 24);
        }

        [Fact]
        public async Task GetZipsURLAsync_NoFileFound_ThrowsInsteadOfLooping()
        {
            using var httpTest = new HttpTest();
            httpTest.RespondWith("Not Found", 404);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => DataSource.GetZipsURLAsync("https://missing.test", cancellationToken: TestContext.Current.CancellationToken));

            Assert.True(httpTest.CallLog.Count <= 24);
        }

        [Fact]
        public async Task GetAddressesURLAsync_NoFileFound_ThrowsInsteadOfLooping()
        {
            using var httpTest = new HttpTest();
            httpTest.RespondWith("Not Found", 404);

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => DataSource.GetAddressesURLAsync("https://missing.test", cancellationToken: TestContext.Current.CancellationToken));

            Assert.True(httpTest.CallLog.Count <= 24);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_MalformedDate_ReturnsEmptyDictionary()
        {
            var csvContent =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Seattle,42,0.065,0.035,0.0,0.10,not-a-date,{DateString(DateTime.Now.AddYears(1))}\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("rates.csv", csvContent));

            var result = await DataSource.TryIngestTaxRatesAsync(server.BaseUrl + "/rates.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_MissingColumns_ReturnsEmptySet()
        {
            var csvContent = "ADDR_LOW,ADDR_HIGH\n1,999\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("addresses.txt", csvContent));

            var result = await DataSource.TryIngestAddressesAsync(server.BaseUrl + "/addresses.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_MalformedCsvInZip_ReturnsEmptySet()
        {
            using var server = new SimpleHttpFileServer(CreateZipBytes("malformed_zips.csv", "98101,foo\n"));

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/zips.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_BlankNameOrInvalidDateRange_ReturnsEmptyDictionary()
        {
            var csvContent =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $",50,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n" +
                $"Seattle,51,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(1))},{DateString(DateTime.Now.AddYears(-1))}\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("rates.csv", csvContent));

            var result = await DataSource.TryIngestTaxRatesAsync(server.BaseUrl + "/rates.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_ConflictingLocationCodesUsesLowestCode()
        {
            var csvContent = "98101,foo,bar,50\n98101,baz,qux,51\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("conflicting-zips.csv", csvContent));

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/conflicting-zips.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.TryGetValue(new ShortZip("98101", 50), out _));
            Assert.False(result.TryGetValue(new ShortZip("98101", 51), out _));
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_DuplicateExactMappingIsDeduplicated()
        {
            var csvContent = "98101,foo,bar,50\n98101,baz,qux,50\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("duplicate-mapping-zips.csv", csvContent));

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/duplicate-mapping-zips.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Single(result);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_MalformedLocationCode_ReturnsEmptySet()
        {
            var csvContent = "98101,foo,bar,0\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("malformed-location-zips.csv", csvContent));

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/malformed-location-zips.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_BlankRequiredField_ReturnsEmptySet()
        {
            var csvContent =
                "ADDR_LOW,ADDR_HIGH,ODD_EVEN,STREET,ZIP,PLUS4,PERIOD,CODE,RTA,PTBA_NAME,CEZ_NAME\n" +
                "1,100,E,,98101,,Q1,50,N,PTBA,CEZ\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("blank-addresses.txt", csvContent));

            var result = await DataSource.TryIngestAddressesAsync(server.BaseUrl + "/blank-addresses.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_EmptyZip_ReturnsEmptySet()
        {
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
            }
            ms.Position = 0;
            using var server = new SimpleHttpFileServer(ms.ToArray());

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/empty.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_MultipleEntries_UsesFirstEntry()
        {
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                var first = archive.CreateEntry("first.csv");
                using (var firstStream = first.Open())
                {
                    firstStream.Write(Encoding.UTF8.GetBytes("98101,foo,bar,1\n"));
                }

                var second = archive.CreateEntry("second.csv");
                using (var secondStream = second.Open())
                {
                    secondStream.Write(Encoding.UTF8.GetBytes("98102,foo,bar,2\n"));
                }
            }
            ms.Position = 0;
            using var server = new SimpleHttpFileServer(ms.ToArray());

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/multiple.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Single(result);
            Assert.Equal("98101", Assert.Single(result).Zip);
            Assert.Equal(1, Assert.Single(result).LocationCode);
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_InvalidLocationCode_ReturnsEmptySet()
        {
            var csvContent = "98101,foo,bar,not-an-int\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("invalid_location_zips.csv", csvContent));

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/invalid_location.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task GetZipsURLAsync_FallbackResponse_ReturnsFallbackUrl()
        {
            using var httpTest = new HttpTest();
            httpTest
                .RespondWith("Not Found", 404)
                .RespondWith("zip", 200);

            var period = new Period(DateTime.Now);
            var result = await DataSource.GetZipsURLAsync("https://missing.test/", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Contains($"Zip4Q{period.PeriodNumber}{period.Year.ToString()[2..]}C", result);
            Assert.True(httpTest.CallLog.Count >= 2);
        }

        [Fact]
        public async Task GetAddressesURLAsync_FallbackResponse_ReturnsFallbackUrl()
        {
            using var httpTest = new HttpTest();
            httpTest
                .RespondWith("Not Found", 404)
                .RespondWith("addresses", 200);

            var period = new Period(DateTime.Now);
            var result = await DataSource.GetAddressesURLAsync("https://missing.test/", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Contains($"State_{period.Year.ToString()[2..]}Q{period.PeriodNumber}", result);
            Assert.True(httpTest.CallLog.Count >= 2);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_Utf8BomAndUnicodeName_ReturnsRate()
        {
            var csvContent =
                "\uFEFFName,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Séattle,43,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("utf8_rates.csv", csvContent));

            var result = await DataSource.TryIngestTaxRatesAsync(server.BaseUrl + "/utf8_rates.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.TryGetValue(43, out var rate));
            Assert.Equal("Séattle", rate.Name);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_DatedDuplicateLocationCodes_SelectsActiveRow()
        {
            var csvContent =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Expired,44,0.065,0.035,0.0,0.10,20200101,20201231\n" +
                $"Seattle,44,0.065,0.035,0.0,0.10,{DateTime.Now.AddDays(-30):yyyyMMdd},{DateTime.Now.AddDays(30):yyyyMMdd}\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("dated_duplicate_rates.csv", csvContent));

            var result = await DataSource.TryIngestTaxRatesAsync(server.BaseUrl + "/dated_duplicate_rates.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.TryGetValue(44, out var rate));
            Assert.Equal("Seattle", rate.Name);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_DuplicateAndMissingPlus4_ReturnsOnlyDistinctRanges()
        {
            var csvContent =
                "ADDR_LOW,ADDR_HIGH,ODD_EVEN,STREET,ZIP,PLUS4,PERIOD,CODE,RTA,PTBA_NAME,CEZ_NAME\n" +
                "1,100,E,MAIN,98101,,Q1,45,N,PTBA,\n" +
                "1,100,E,MAIN,98101,,Q1,45,N,PTBA,\n" +
                "101,200,O,SECOND,98102,1234,Q1,46,N,PTBA,CEZ\n";
            using var server = new SimpleHttpFileServer(CreateZipBytes("layout_addresses.txt", csvContent));

            var result = await DataSource.TryIngestAddressesAsync(server.BaseUrl + "/layout_addresses.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(2, result.Count);
        }

        [Fact]
        public async Task TaxDataSnapshotIngestor_ModernSuccess_ReturnsCompleteSnapshot()
        {
            var period = new Period(DateTime.Now);
            var csvContent =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Seattle,49,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
            using var server = new SimpleHttpFileServer(
                CreateZipBytes($"Rates_{period.Year.ToString()[2..]}Q{period.PeriodNumber}.csv", csvContent));
            var ingestor = new TaxDataSnapshotIngestor();

            var snapshot = await ingestor.LoadAsync(new AppSettings
            {
                EnableLegacy = false,
                ConnectionStrings = { BaseDataUrl = server.BaseUrl }
            }, cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(snapshot);
            Assert.True(snapshot.TaxRates.TryGetValue(49, out _));
            Assert.Empty(snapshot.ZipCodes);
            Assert.Empty(snapshot.AddressRanges);
            Assert.False(snapshot.EnableLegacy);
        }

        [Fact]
        public async Task TaxDataSnapshotIngestor_PartialLegacyFailure_ReturnsNull()
        {
            var period = new Period(DateTime.Now);
            var taxCsv =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Seattle,52,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
            using var server = new SimpleHttpFileServer(rawUrl =>
            {
                if (rawUrl.Contains("Rates_", StringComparison.OrdinalIgnoreCase))
                {
                    return CreateZipBytes(
                        $"Rates_{period.Year.ToString()[2..]}Q{period.PeriodNumber}.csv",
                        taxCsv);
                }
                if (rawUrl.Contains("Zip4", StringComparison.OrdinalIgnoreCase))
                {
                    return CreateZipBytes(
                        $"Zip4Q{period.PeriodNumber}{period.Year.ToString()[2..]}C.csv",
                        "98101,foo,bar,0\n");
                }
                return CreateZipBytes("unused.txt", "unused");
            });
            var ingestor = new TaxDataSnapshotIngestor();

            var snapshot = await ingestor.LoadAsync(new AppSettings
            {
                EnableLegacy = true,
                ConnectionStrings = { BaseDataUrl = server.BaseUrl }
            }, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Null(snapshot);
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_InterruptedReplacement_DoesNotReuseStaleCsv()
        {
            var validCsv =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Seattle,47,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
            using (var firstServer = new SimpleHttpFileServer(CreateZipBytes("stale_recovery_rates.csv", validCsv)))
            {
                var first = await DataSource.TryIngestTaxRatesAsync(firstServer.BaseUrl + "/stale_recovery_rates.zip", cancellationToken: TestContext.Current.CancellationToken);
                Assert.True(first.TryGetValue(47, out _));
            }

            var interruptedCsv =
                "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                $"Interrupted,48,0.065,0.035,0.0,0.10,not-a-date,{DateString(DateTime.Now.AddYears(1))}\n";
            using (var secondServer = new SimpleHttpFileServer(CreateZipBytes("stale_recovery_rates.csv", interruptedCsv)))
            {
                var recovered = await DataSource.TryIngestTaxRatesAsync(secondServer.BaseUrl + "/stale_recovery_rates.zip", cancellationToken: TestContext.Current.CancellationToken);
                Assert.Empty(recovered);
            }
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_CorruptZip_ReturnsEmptyDictionary()
        {
            using var server = new SimpleHttpFileServer(Encoding.UTF8.GetBytes("not a zip archive"));

            var result = await DataSource.TryIngestTaxRatesAsync(server.BaseUrl + "/corrupt.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public async Task TryIngestAddressesAsync_CorruptZip_ReturnsEmptySet()
        {
            using var server = new SimpleHttpFileServer(Encoding.UTF8.GetBytes("not a zip archive"));

            var result = await DataSource.TryIngestAddressesAsync(server.BaseUrl + "/corrupt.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public void ApplyCacheRetention_HonorsArchiveCountAndByteLimit()
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "salestax-retention-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                for (var index = 0; index < 4; index++)
                {
                    var path = Path.Combine(tempDirectory, $"archive-{index}.zip");
                    File.WriteAllBytes(path, new byte[128]);
                }

                DataSource.ApplyCacheRetention(tempDirectory, 2, 1024);

                Assert.Equal(2, Directory.GetFiles(tempDirectory, "*.zip").Length);
            }
            finally
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_PassesCustomRetentionLimits()
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "salestax-custom-retention-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                for (var index = 0; index < 3; index++)
                {
                    File.WriteAllBytes(
                        Path.Combine(tempDirectory, $"old-{index}.zip"),
                        new byte[128]);
                }

                var csvContent =
                    "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                    $"Custom,61,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
                using var server = new SimpleHttpFileServer(
                    CreateZipBytes("custom_rates.csv", csvContent));

                var result = await DataSource.TryIngestTaxRatesAsync(server.BaseUrl + "/custom_rates.zip", tempDirectory, 24, true, 1, 512, TestContext.Current.CancellationToken);

                Assert.True(result.TryGetValue(61, out _));
                var retained = Directory.GetFiles(tempDirectory, "*.zip");
                Assert.True(retained.Length <= 1);
                Assert.True(retained.Sum(path => new FileInfo(path).Length) <= 512);
            }
            finally
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

        [Fact]
        public async Task TryIngestTaxRatesAsync_FreshCacheDirectory_ReturnsCachedRates()
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "salestax-cache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                var csvContent =
                    "Name,Code,State,Local,RTA,Rate,Effective Date,Expiration Date\n" +
                    $"Seattle,60,0.065,0.035,0.0,0.10,{DateString(DateTime.Now.AddYears(-1))},{DateString(DateTime.Now.AddYears(1))}\n";
                var cacheArchive = Path.Combine(tempDirectory, "rates.zip");
                await File.WriteAllBytesAsync(cacheArchive, CreateZipBytes("rates.csv", csvContent), TestContext.Current.CancellationToken);

                var result = await DataSource.TryIngestTaxRatesAsync("http://127.0.0.1:9/rates.zip", tempDirectory, 24, true, cancellationToken: TestContext.Current.CancellationToken);

                Assert.True(result.TryGetValue(60, out var rate));
                Assert.Equal("Seattle", rate.Name);
            }
            finally
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

        [Fact]
        public void ComputeCacheChecksum_ReturnsSha256ForCachedArchive()
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), "salestax-checksum-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                var cacheArchive = Path.Combine(tempDirectory, "rates.zip");
                File.WriteAllBytes(cacheArchive, Encoding.UTF8.GetBytes("archive"));

                var checksum = DataSource.ComputeCacheChecksum(
                    tempDirectory,
                    "https://example.test/rates.zip");

                Assert.NotNull(checksum);
                Assert.Equal(64, checksum!.Length);
            }
            finally
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

        [Fact]
        public async Task TryIngestShortZipCodesAsync_DirectoryEntryOnly_ReturnsEmptySet()
        {
            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                archive.CreateEntry("folder/");
            }
            ms.Position = 0;
            using var server = new SimpleHttpFileServer(ms.ToArray());

            var result = await DataSource.TryIngestShortZipCodesAsync(server.BaseUrl + "/directory.zip", cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(result);
        }

        [Fact]
        public void TryValidateArchive_RejectsTooSmallArchive()
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                var archivePath = Path.Combine(tempDirectory, "rates.zip");
                File.WriteAllBytes(archivePath, [1, 2, 3]);

                var valid = DataSource.TryValidateArchive(
                    tempDirectory,
                    "https://example.test/rates.zip",
                    1024,
                    2L * 1024 * 1024,
                    out _,
                    out var size);

                Assert.False(valid);
                Assert.Equal(3, size);
            }
            finally
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

        [Fact]
        public void TryValidateArchive_ReturnsSha256AndSize()
        {
            var tempDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                var archivePath = Path.Combine(tempDirectory, "rates.zip");
                File.WriteAllBytes(archivePath, new byte[2048]);

                var valid = DataSource.TryValidateArchive(
                    tempDirectory,
                    "https://example.test/rates.zip",
                    1024,
                    4096,
                    out var checksum,
                    out var size);

                Assert.True(valid);
                Assert.Equal(2048, size);
                Assert.NotNull(checksum);
                Assert.Equal(64, checksum!.Length);
            }
            finally
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }

    }
}
