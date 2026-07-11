using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using SalesTax.Ingest;
using SalesTax.Parsing;
using Xunit;

namespace WASalesTax.Tests.Ingest
{
    public class DataSourceTests
    {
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
            var result = await DataSource.GetTaxRatesURLAsync(baseUrl);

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
            var result = await DataSource.GetZipsURLAsync(baseUrl);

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
            var result = await DataSource.GetAddressesURLAsync(baseUrl);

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
            var result = await DataSource.TryIngestAddressesAsync(badUrl);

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
            var result = await DataSource.TryIngestTaxRatesAsync(badUrl);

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
            public string BaseUrl { get; }

            public SimpleHttpFileServer(byte[] payload)
            {
                _payload = payload;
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
                    // Always respond with the zip payload for any path
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "application/zip";
                    ctx.Response.ContentLength64 = _payload.Length;
                    ctx.Response.OutputStream.Write(_payload, 0, _payload.Length);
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
            var result = await DataSource.TryIngestShortZipCodesAsync(url);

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
            var result = await DataSource.TryIngestShortZipCodesAsync(badUrl);

            // Assert
            Assert.NotNull(result);
            Assert.Empty(result);
        }

    }
}
