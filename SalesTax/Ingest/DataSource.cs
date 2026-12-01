using Flurl.Http;

using nietras.SeparatedValues;

using SalesTax.Models;
using SalesTax.Parsing;

using Serilog;

using System.Collections.Frozen;
using System.Globalization;
using System.IO.Compression;

namespace SalesTax.Ingest
{
    public sealed class TaxDataSnapshotIngestor
    {
        public static (int Attempts, int IntervalMinutes) ResolveRetryPlan(AppSettings settings)
        {
            return (
                Math.Max(1, settings.Ingest.StartupRetryAttempts),
                Math.Max(1, settings.Ingest.RetryIntervalMinutes));
        }

        private static string? SanitizeSourceUrl(string? sourceUrl)
        {
            if (string.IsNullOrWhiteSpace(sourceUrl))
            {
                return null;
            }
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
            {
                return null;
            }
            return uri.GetLeftPart(UriPartial.Path);
        }

        private static Dictionary<string, string> GetArchiveChecksums(
            string? cacheDirectory,
            IEnumerable<string?> sourceUrls)
        {
            var checksums = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(cacheDirectory))
            {
                return checksums;
            }
            foreach (var sourceUrl in sourceUrls.Where(url => !string.IsNullOrWhiteSpace(url)))
            {
                var checksum = DataSource.ComputeCacheChecksum(cacheDirectory, sourceUrl!);
                if (checksum is not null)
                {
                    checksums[sourceUrl!] = checksum;
                }
            }
            return checksums;
        }

        private static long GetRetainedCacheBytes(string? cacheDirectory)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory) || !Directory.Exists(cacheDirectory))
            {
                return 0;
            }
            return Directory.GetFiles(cacheDirectory)
                .Sum(path => new FileInfo(path).Length);
        }

        public async Task<TaxDataSnapshot?> LoadAsync(
            AppSettings settings,
            int maxAttempts = 1,
            int retryIntervalMinutes = 5)
        {
            maxAttempts = Math.Max(1, maxAttempts);
            retryIntervalMinutes = Math.Max(1, retryIntervalMinutes);

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var candidate = await LoadOnceAsync(settings);
                if (candidate is not null)
                {
                    return candidate;
                }
                if (attempt < maxAttempts)
                {
                    Log.Warning(
                        "[Ingest] Snapshot attempt {Attempt}/{MaxAttempts} failed; retrying in {Minutes} minutes.",
                        attempt,
                        maxAttempts,
                        retryIntervalMinutes);
                    await Task.Delay(TimeSpan.FromMinutes(retryIntervalMinutes));
                }
            }

            return null;
        }

        private async Task<TaxDataSnapshot?> LoadOnceAsync(AppSettings settings)
        {
            try
            {
                var cacheDirectory = string.IsNullOrWhiteSpace(settings.Ingest.CacheDirectory)
                    ? null
                    : settings.Ingest.CacheDirectory;
                var refreshIntervalHours = Math.Max(1, settings.Ingest.RefreshIntervalHours);
                var usePreIngestedArchives = settings.Ingest.UsePreIngestedArchives;
                var retentionArchiveCount = Math.Max(1, settings.Ingest.RetentionArchiveCount);
                var retentionMaxBytes = Math.Max(
                    1024 * 1024,
                    settings.Ingest.RetentionMaxBytes);

                var ratesUrl = await DataSource.GetTaxRatesURLAsync(
                    settings.ConnectionStrings.BaseDataUrl,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes);
                var rates = await DataSource.TryIngestTaxRatesAsync(
                    ratesUrl,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes);
                if (rates.Count == 0)
                {
                    Log.Fatal("[Ingest] Tax rates dataset is empty.");
                    return null;
                }
                if (!DataSource.TryValidateArchive(
                    cacheDirectory,
                    ratesUrl,
                    Math.Max(1, settings.Ingest.ArchiveMinimumBytes),
                    Math.Max(settings.Ingest.ArchiveMinimumBytes, settings.Ingest.ArchiveMaximumBytes),
                    out _,
                    out _))
                {
                    Log.Fatal("[Ingest] Tax-rates archive failed size or integrity validation.");
                    return null;
                }
                var period = Period.CurrentPeriod();
                var now = DateTimeOffset.UtcNow;
                var archiveChecksums = GetArchiveChecksums(
                    cacheDirectory,
                    [ratesUrl]);
                var metadata = new TaxSnapshotMetadata(
                    period.PeriodLit,
                    period.PeriodLit,
                    SanitizeSourceUrl(ratesUrl),
                    null,
                    null,
                    now,
                    archiveChecksums,
                    GetRetainedCacheBytes(cacheDirectory));

                if (!settings.EnableLegacy)
                {
                    return new TaxDataSnapshot(
                        rates,
                        new ShortZip[] { }.ToFrozenSet(),
                        new AddressRange[] { }.ToFrozenSet(),
                        false,
                        metadata);
                }

                var zipsUrl = await DataSource.GetZipsURLAsync(
                    settings.ConnectionStrings.BaseDataUrl,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes);
                var zips = await DataSource.TryIngestShortZipCodesAsync(
                    zipsUrl,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes);
                if (zips.Count == 0)
                {
                    Log.Fatal("[Ingest] Short ZIP dataset is empty.");
                    return null;
                }
                if (!DataSource.TryValidateArchive(
                    cacheDirectory,
                    zipsUrl,
                    Math.Max(1, settings.Ingest.ArchiveMinimumBytes),
                    Math.Max(settings.Ingest.ArchiveMinimumBytes, settings.Ingest.ArchiveMaximumBytes),
                    out _,
                    out _))
                {
                    Log.Fatal("[Ingest] Short-ZIP archive failed size or integrity validation.");
                    return null;
                }

                var addressesUrl = await DataSource.GetAddressesURLAsync(
                    settings.ConnectionStrings.BaseDataUrl,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes);
                var addresses = await DataSource.TryIngestAddressesAsync(
                    addressesUrl,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes);
                if (addresses.Count == 0)
                {
                    Log.Fatal("[Ingest] Address range dataset is empty.");
                    return null;
                }
                if (!DataSource.TryValidateArchive(
                    cacheDirectory,
                    addressesUrl,
                    Math.Max(1, settings.Ingest.ArchiveMinimumBytes),
                    Math.Max(settings.Ingest.ArchiveMinimumBytes, settings.Ingest.ArchiveMaximumBytes),
                    out _,
                    out _))
                {
                    Log.Fatal("[Ingest] Address-range archive failed size or integrity validation.");
                    return null;
                }

                metadata = metadata with
                {
                    ZipCodesSourceUrl = SanitizeSourceUrl(zipsUrl),
                    AddressRangesSourceUrl = SanitizeSourceUrl(addressesUrl),
                    LastSuccessfulIngestUtc = DateTimeOffset.UtcNow,
                    ArchiveChecksums = GetArchiveChecksums(
                        cacheDirectory,
                        [ratesUrl, zipsUrl, addressesUrl]),
                    RetainedCacheBytes = GetRetainedCacheBytes(cacheDirectory)
                };

                return new TaxDataSnapshot(rates, zips, addresses, true, metadata);
            }
            catch (Exception ex)
            {
                Log.Fatal("[Ingest] Transactional snapshot load failed.");
                Log.Fatal(ex.Message);
                return null;
            }
        }
    }

    public sealed class QuarterlySnapshotReloadService : BackgroundService
    {
        private readonly TaxDataSnapshotStore store;
        private readonly AppSettings settings;
        private readonly TaxDataSnapshotIngestor ingestor;
        private readonly TimeSpan reloadInterval;
        private readonly SalesTax.Observability.SalesTaxMetrics metrics;

        public QuarterlySnapshotReloadService(
            TaxDataSnapshotStore store,
            AppSettings settings,
            TaxDataSnapshotIngestor ingestor,
            SalesTax.Observability.SalesTaxMetrics metrics)
        {
            this.store = store;
            this.settings = settings;
            this.ingestor = ingestor;
            this.metrics = metrics;
            reloadInterval = TimeSpan.FromHours(Math.Max(1, settings.Ingest.RefreshIntervalHours));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(reloadInterval, stoppingToken);
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                var candidate = await ingestor.LoadAsync(
                    settings,
                    settings.Ingest.RecoveryRetryAttempts,
                    settings.Ingest.RetryIntervalMinutes);
                if (candidate is not null)
                {
                    var activated = store.TryActivate(candidate);
                    metrics.IngestionCompleted(activated);
                    Log.Information(
                        "[Ingest] Quarterly snapshot reload Outcome={Outcome} Quarter={Quarter}",
                        activated ? "activated" : "rejected",
                        candidate.Metadata?.IngestedQuarter);
                }
                else
                {
                    metrics.IngestionCompleted(false);
                    Log.Warning("[Ingest] Quarterly snapshot reload Outcome={Outcome}; preserving the last valid snapshot.",
                        "failed");
                }
            }
        }
    }

    public class DataSource
    {
        public static void ApplyCacheRetention(
            string cacheDirectory,
            int retentionArchiveCount,
            long retentionMaxBytes)
        {

            var files = Directory.Exists(cacheDirectory)
                ? Directory.GetFiles(cacheDirectory)
                    .Where(path => !path.Contains(".downloads", StringComparison.OrdinalIgnoreCase))
                    .Select(path => new FileInfo(path))
                    .Where(info => info.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(info => info.LastWriteTimeUtc)
                    .ToArray()
                : [];

            foreach (var file in files.Skip(retentionArchiveCount))
            {
                file.Delete();
            }

            long retainedBytes = 0;
            foreach (var file in files)
            {
                if (!file.Exists)
                {
                    continue;
                }
                retainedBytes += file.Length;
                if (retainedBytes > retentionMaxBytes)
                {
                    file.Delete();
                }
            }
        }

        public static string? ComputeCacheChecksum(string? cacheDirectory, string url)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return null;
            }
            var fileName = Path.GetFileName(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }
            var path = Path.Combine(cacheDirectory, fileName);
            if (!File.Exists(path))
            {
                return null;
            }
            using var stream = File.OpenRead(path);
            var hash = System.Security.Cryptography.SHA256.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static bool TryValidateArchive(
            string? cacheDirectory,
            string url,
            long minimumBytes,
            long maximumBytes,
            out string? checksum,
            out long sizeBytes)
        {
            checksum = null;
            sizeBytes = 0;

            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return false;
            }

            var fileName = Path.GetFileName(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return false;
            }

            var path = string.IsNullOrWhiteSpace(cacheDirectory)
                ? Path.Combine(AppContext.BaseDirectory, fileName)
                : Path.Combine(cacheDirectory, fileName);
            if (!File.Exists(path))
            {
                return false;
            }

            sizeBytes = new FileInfo(path).Length;
            if (sizeBytes < minimumBytes || sizeBytes > maximumBytes)
            {
                return false;
            }

            using var stream = File.OpenRead(path);
            checksum = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
            return checksum.Length == 64;
        }

        private static async Task<string?> TryCacheOrDownloadAsync(
            string url,
            string? cacheDirectory,
            int refreshIntervalHours,
            bool usePreIngestedArchives,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            if (string.IsNullOrWhiteSpace(cacheDirectory))
            {
                return null;
            }

            Directory.CreateDirectory(cacheDirectory);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return null;
            }
            var fileName = Path.GetFileName(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return null;
            }
            var cachePath = Path.Combine(cacheDirectory, fileName);
            if (usePreIngestedArchives &&
                File.Exists(cachePath))
            {
                var age = DateTimeOffset.UtcNow - new DateTimeOffset(File.GetLastWriteTimeUtc(cachePath), TimeSpan.Zero);
                if (age.TotalHours <= Math.Max(1, refreshIntervalHours))
                {
                    return cachePath;
                }
            }

            try
            {
                var tempDirectory = Path.Combine(cacheDirectory, ".downloads");
                Directory.CreateDirectory(tempDirectory);
                var downloaded = await url.DownloadFileAsync(tempDirectory);
                var finalTemp = cachePath + ".tmp";
                File.Copy(downloaded, finalTemp, overwrite: true);
                File.Move(finalTemp, cachePath, overwrite: true);
                try
                {
                    Directory.Delete(tempDirectory, recursive: true);
                }
                catch
                {
                }
                ApplyCacheRetention(cacheDirectory, retentionArchiveCount, retentionMaxBytes);
                return cachePath;
            }
            catch
            {
                if (usePreIngestedArchives && File.Exists(cachePath))
                {
                    return cachePath;
                }
                throw;
            }
        }

        private static void DeleteExistingDownload(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                return;
            }
            var fileName = Path.GetFileName(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return;
            }
            var path = Path.Combine(AppContext.BaseDirectory, fileName);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        private static void ExtractArchiveSafely(string archivePath, string destinationDirectory)
        {
            var destinationRoot = Path.GetFullPath(destinationDirectory);
            var destinationPrefix = destinationRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            using var archive = ZipFile.OpenRead(archivePath);
            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var relativePath = entry.FullName
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);
                var destinationPath = Path.GetFullPath(Path.Combine(destinationRoot, relativePath));
                var comparison = OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                if (!destinationPath.StartsWith(destinationPrefix, comparison))
                {
                    throw new InvalidDataException("Archive contains a path outside the extraction directory.");
                }

                var destinationParent = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(destinationParent))
                {
                    Directory.CreateDirectory(destinationParent);
                }

                using var source = entry.Open();
                using var destination = File.Create(destinationPath);
                source.CopyTo(destination);
            }
        }

        private static bool IsSafeArchiveEntryName(string entryName)
        {
            if (string.IsNullOrWhiteSpace(entryName) ||
                entryName.Contains(':'))
            {
                return false;
            }

            return entryName
                .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
                .All(segment => !string.Equals(segment, "..", StringComparison.Ordinal));
        }

        public static async Task<string> GetTaxRatesURLAsync(
            string baseUrl,
            string? cacheDirectory = null,
            int refreshIntervalHours = 24,
            bool usePreIngestedArchives = true,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            // Figure out the current period and the filename for the source data from the State.
            var period = new Period(DateTime.Now);

            var rateBaseFile = $"Rates_{period.Year.ToString()[2..]}Q{period.PeriodNumber}";
            var dateSegment = $"/{period.Year}-{period.Month:00}/";

            string ratesUrl = $"{baseUrl}{dateSegment}{rateBaseFile}.zip";
            bool ratesUrlInvalid = true;
            int month = period.Month;
            int year = period.Year;
            int attempts = 0;

            // Sometimes the time period portion of th Url won't match with the year and quarter of the file. Like when the Q1 is published the prior november.
            while (ratesUrlInvalid && attempts < 24)
            {
                try
                {
                    var archivePath = await TryCacheOrDownloadAsync(
                        ratesUrl,
                        cacheDirectory,
                        refreshIntervalHours,
                        usePreIngestedArchives,
                        retentionArchiveCount,
                        retentionMaxBytes);
                    if (archivePath is null)
                    {
                        DeleteExistingDownload(ratesUrl);
                        _ = await ratesUrl.DownloadFileAsync(AppContext.BaseDirectory);
                    }
                    ratesUrlInvalid = false;
                }
                catch (FlurlHttpException)
                {
                    attempts++;
                    if (month > 0 && year >= period.Year - 2)
                    {
                        month--;
                        ratesUrl = $"{baseUrl}{year}-{month:00}/{rateBaseFile}.zip";
                    }
                    else
                    {
                        month = 12;
                        year--;
                        ratesUrl = $"{baseUrl}{year}-{month:00}/{rateBaseFile}.zip";
                    }
                }
            }

            if (ratesUrlInvalid)
            {
                throw new InvalidOperationException($"Unable to locate tax-rate data for {rateBaseFile}.");
            }

            return ratesUrl;
        }

        public static async Task<string> GetZipsURLAsync(
            string baseUrl,
            string? cacheDirectory = null,
            int refreshIntervalHours = 24,
            bool usePreIngestedArchives = true,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            // Figure out the current period and the filename for the source data from the State.
            var period = new Period(DateTime.Now);
            var zipBaseFile = $"Zip4Q{period.PeriodNumber}{period.Year.ToString()[2..]}C";
            var dateSegment = $"/{period.Year}-{period.Month:00}/";
            string zipUrl = $"{baseUrl}{dateSegment}{zipBaseFile}.zip";
            bool zipUrlInvalid = true;
            int month = period.Month;
            int year = period.Year;
            int attempts = 0;

            // Sometimes the time period portion of th Url won't match with the year and quarter of the file. Like when the Q1 is published the prior november.
            while (zipUrlInvalid && attempts < 24)
            {
                try
                {
                    var archivePath = await TryCacheOrDownloadAsync(
                        zipUrl,
                        cacheDirectory,
                        refreshIntervalHours,
                        usePreIngestedArchives,
                        retentionArchiveCount,
                        retentionMaxBytes);
                    if (archivePath is null)
                    {
                        DeleteExistingDownload(zipUrl);
                        _ = await zipUrl.DownloadFileAsync(AppContext.BaseDirectory);
                    }
                    zipUrlInvalid = false;
                }
                catch
                {
                    attempts++;
                    if (month > 0 && year >= period.Year - 2)
                    {
                        month--;
                        zipUrl = $"{baseUrl}{year}-{month:00}/{zipBaseFile}.zip";
                    }
                    else
                    {
                        month = 12;
                        year--;
                        zipUrl = $"{baseUrl}{year}-{month:00}/{zipBaseFile}.zip";
                    }
                }
            }

            if (zipUrlInvalid)
            {
                throw new InvalidOperationException($"Unable to locate ZIP data for {zipBaseFile}.");
            }

            return zipUrl;
        }

        public static async Task<string> GetAddressesURLAsync(
            string baseUrl,
            string? cacheDirectory = null,
            int refreshIntervalHours = 24,
            bool usePreIngestedArchives = true,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            // Figure out the current period and the filename for the source data from the State.
            var period = new Period(DateTime.Now);
            var stateFile = $"State_{period.Year.ToString()[2..]}Q{period.PeriodNumber}";
            var dateSegment = $"/{period.Year}-{period.Month:00}/";
            string addressUrl = $"{baseUrl}{dateSegment}{stateFile}.zip";
            bool addressUrlInvalid = true;
            int month = period.Month;
            int year = period.Year;
            int attempts = 0;

            // Sometimes the time period portion of th Url won't match with the year and quarter of the file. Like when the Q1 is published the prior november.
            while (addressUrlInvalid && attempts < 24)
            {
                try
                {
                    var archivePath = await TryCacheOrDownloadAsync(
                        addressUrl,
                        cacheDirectory,
                        refreshIntervalHours,
                        usePreIngestedArchives,
                        retentionArchiveCount,
                        retentionMaxBytes);
                    if (archivePath is null)
                    {
                        DeleteExistingDownload(addressUrl);
                        _ = await addressUrl.DownloadFileAsync(AppContext.BaseDirectory);
                    }
                    addressUrlInvalid = false;
                }
                catch
                {
                    attempts++;
                    if (month > 0 && year >= period.Year - 2)
                    {
                        month--;
                        addressUrl = $"{baseUrl}{year}-{month:00}/{stateFile}.zip";
                    }
                    else
                    {
                        month = 12;
                        year--;
                        addressUrl = $"{baseUrl}{year}-{month:00}/{stateFile}.zip";
                    }
                }
            }

            if (addressUrlInvalid)
            {
                throw new InvalidOperationException($"Unable to locate address data for {stateFile}.");
            }

            return addressUrl;
        }

        public static async Task<FrozenSet<AddressRange>> TryIngestAddressesAsync(
            string url,
            string? cacheDirectory = null,
            int refreshIntervalHours = 24,
            bool usePreIngestedArchives = true,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            // Were using a set here because the lookups occur on multiple keys, not just a single property that we can use to build a dictionary.
            List<AddressRange> addresses = [];

            try
            {
                var extractionDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
                    ? AppContext.BaseDirectory
                    : cacheDirectory;
                Directory.CreateDirectory(extractionDirectory);
                var pathtoFile = await TryCacheOrDownloadAsync(
                    url,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes)
                    ?? await url.DownloadFileAsync(extractionDirectory);
                if (!File.Exists(pathtoFile) || new FileInfo(pathtoFile).Length == 0)
                {
                    throw new InvalidDataException("Address archive download is missing or empty.");
                }
                var pathToCSV = Path.Combine(extractionDirectory, Path.GetFileNameWithoutExtension(pathtoFile).TrimEnd(['_', '0']) + ".txt");

                var fileTypes = new string[] { ".txt", ".csv" };
                // If a file with the same name already exists it will break the downloading process, so we need to make sure they are deleted.
                foreach (var type in fileTypes)
                {
                    var filePath = Path.Combine(extractionDirectory, Path.GetFileNameWithoutExtension(pathtoFile) + type);
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                    }
                }

                if (!File.Exists(pathToCSV))
                {
                    ExtractArchiveSafely(pathtoFile, extractionDirectory);
                }
                if (!File.Exists(pathToCSV) || new FileInfo(pathToCSV).Length == 0)
                {
                    throw new InvalidDataException("Address archive is missing its required CSV/TXT file.");
                }

                using var reader = Sep.New(',').Reader(o => o with { CreateToString = SepToString.PoolPerCol() }).FromFile(pathToCSV);

                addresses = [.. reader.ParallelEnumerate((SepReader.Row row, out AddressRange range) =>
                {
                    range = new AddressRange(row["ADDR_LOW"].Parse<int>(), row["ADDR_HIGH"].Parse<int>(), row["ODD_EVEN"].Parse<char>(),
                        row["STREET"].ToString(), row["ZIP"].ToString(), row["PLUS4"].ToString(), row["PERIOD"].ToString(),
                        row["CODE"].Parse<int>(), row["RTA"].Parse<char>(), row["PTBA_NAME"].ToString(), row["CEZ_NAME"].ToString());
                    return true;
                })];

                foreach (var address in addresses)
                {
                    if (address.AddressRangeLowerBound is null ||
                        address.AddressRangeUpperBound is null ||
                        address.AddressRangeLowerBound > address.AddressRangeUpperBound ||
                        address.OddOrEven is not ('E' or 'O') ||
                        string.IsNullOrWhiteSpace(address.Street) ||
                        address.ZipCode.Length != 5 ||
                        !address.ZipCode.All(char.IsDigit) ||
                        string.IsNullOrWhiteSpace(address.Period) ||
                        address.LocationCode <= 0)
                    {
                        throw new InvalidDataException("Address range row contains a blank or invalid required value.");
                    }
                }

            }
            catch (Exception ex)
            {
                addresses = [];
                Log.Fatal("[Ingest] Failed to load Addresses into the database.");
                Log.Fatal(ex.Message);
                Log.Fatal(ex.StackTrace ?? "No stacktrace found.");
            }

            return addresses.ToFrozenSet();
        }

        public static async Task<FrozenDictionary<int, TaxRate>> TryIngestTaxRatesAsync(
            string url,
            string? cacheDirectory = null,
            int refreshIntervalHours = 24,
            bool usePreIngestedArchives = true,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            Dictionary<int, TaxRate> rates = [];

            try
            {
                var extractionDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
                    ? AppContext.BaseDirectory
                    : cacheDirectory;
                Directory.CreateDirectory(extractionDirectory);
                var pathtoFile = await TryCacheOrDownloadAsync(
                    url,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes)
                    ?? await url.DownloadFileAsync(extractionDirectory);
                if (!File.Exists(pathtoFile) || new FileInfo(pathtoFile).Length == 0)
                {
                    throw new InvalidDataException("Tax-rate archive download is missing or empty.");
                }
                var pathToCSV = Path.Combine(extractionDirectory, Path.GetFileNameWithoutExtension(pathtoFile) + ".csv");

                var fileTypes = new string[] { ".txt", ".csv" };
                // If a file with the same name already exists it will break the downloading process, so we need to make sure they are deleted.
                foreach (var type in fileTypes)
                {
                    var filePath = Path.Combine(extractionDirectory, Path.GetFileNameWithoutExtension(pathtoFile) + type);
                    if (File.Exists(filePath))
                    {
                        File.Delete(filePath);
                    }
                }

                if (!File.Exists(pathToCSV))
                {
                    ExtractArchiveSafely(pathtoFile, extractionDirectory);
                }
                if (!File.Exists(pathToCSV) || new FileInfo(pathToCSV).Length == 0)
                {
                    throw new InvalidDataException("Tax-rate archive is missing its required CSV file.");
                }

                using var reader = Sep.New(',').Reader(o => o with { CreateToString = SepToString.PoolPerCol() }).FromFile(pathToCSV);

                var parsedRates = reader.ParallelEnumerate((SepReader.Row row, out (int key, TaxRate rate) kv) =>
                {
                    var effDate = DateTime.ParseExact(row["Effective Date"].Span, "yyyyMMdd", CultureInfo.InvariantCulture);
                    var expDate = DateTime.ParseExact(row["Expiration Date"].Span, "yyyyMMdd", CultureInfo.InvariantCulture);
                    var rate = new TaxRate(row["Name"].ToString(), row["Code"].Parse<int>(), row["State"].Parse<double>(),
                        row["Local"].Parse<double>(), row["RTA"].Parse<double>(), row["Rate"].Parse<double>(), effDate, expDate);
                    kv = (rate.LocationCode, rate);
                    return true;
                }).ToArray();

                var now = DateTime.Now.Date;
                var activeRatesByCode = new Dictionary<int, List<TaxRate>>();
                foreach (var kv in parsedRates)
                {
                    if (string.IsNullOrWhiteSpace(kv.rate.Name) ||
                        kv.rate.LocationCode <= 0 ||
                        kv.rate.EffectiveDate > kv.rate.ExpirationDate ||
                        kv.rate.State < 0 ||
                        kv.rate.Local < 0 ||
                        kv.rate.RTA < 0 ||
                        kv.rate.Rate < 0)
                    {
                        throw new InvalidDataException("Tax rate row contains a blank or invalid required value.");
                    }
                    if (!activeRatesByCode.TryGetValue(kv.rate.LocationCode, out var rows))
                    {
                        rows = [];
                        activeRatesByCode[kv.rate.LocationCode] = rows;
                    }
                    rows.Add(kv.rate);
                }

                foreach (var (locationCode, rows) in activeRatesByCode)
                {
                    var activeRows = rows
                        .Where(row => row.IsEffectiveAt(now))
                        .ToArray();

                    if (activeRows.Length == 1)
                    {
                        rates[locationCode] = activeRows[0];
                    }
                    else if (activeRows.Length > 1)
                    {
                        throw new InvalidDataException(
                            $"Multiple active tax-rate rows for location code {locationCode}.");
                    }
                }
            }
            catch (Exception ex)
            {
                rates = [];
                Log.Fatal("[Ingest] Failed to load Tax Rates into memory.");
                Log.Fatal(ex.Message);
                Log.Fatal(ex.StackTrace ?? "No stacktrace found.");
            }

            return rates.ToFrozenDictionary();
        }

        public static async Task<FrozenSet<ShortZip>> TryIngestShortZipCodesAsync(
            string url,
            string? cacheDirectory = null,
            int refreshIntervalHours = 24,
            bool usePreIngestedArchives = true,
            int retentionArchiveCount = 6,
            long retentionMaxBytes = 2L * 1024 * 1024 * 1024)
        {
            // Were using a set here because the lookups occur on multiple keys, not just a single property that we can use to build a dictionary.
            List<ShortZip> zips = [];

            try
            {
                var extractionDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
                    ? AppContext.BaseDirectory
                    : cacheDirectory;
                Directory.CreateDirectory(extractionDirectory);
                var pathtoFile = await TryCacheOrDownloadAsync(
                    url,
                    cacheDirectory,
                    refreshIntervalHours,
                    usePreIngestedArchives,
                    retentionArchiveCount,
                    retentionMaxBytes)
                    ?? await url.DownloadFileAsync(extractionDirectory);
                if (!File.Exists(pathtoFile) || new FileInfo(pathtoFile).Length == 0)
                {
                    throw new InvalidDataException("Short-ZIP archive download is missing or empty.");
                }

                var pathToCSV = Path.Combine(extractionDirectory, "short_zip_codes.csv");
                if (File.Exists(pathToCSV))
                {
                    File.Delete(pathToCSV);
                }

                using (var archive = ZipFile.OpenRead(pathtoFile))
                {
                    var entry = archive.Entries.FirstOrDefault();
                    if (entry is null ||
                        entry.FullName.EndsWith('/') ||
                        entry.Length == 0 ||
                        !IsSafeArchiveEntryName(entry.FullName))
                    {
                        throw new InvalidDataException("Short-ZIP archive does not contain a usable file.");
                    }

                    using var source = entry.Open();
                    using var destination = File.Create(pathToCSV);
                    source.CopyTo(destination);
                }

                if (!File.Exists(pathToCSV) || new FileInfo(pathToCSV).Length == 0)
                {
                    throw new InvalidDataException("Short-ZIP archive is missing its required CSV file.");
                }

                using var reader = Sep.New(',').Reader(o => o with { HasHeader = false, CreateToString = SepToString.PoolPerCol() }).FromFile(pathToCSV);

                zips = [.. reader.ParallelEnumerate((SepReader.Row row, out ShortZip local) =>
                {
                    local = new ShortZip(row[0].ToString(), row[3].Parse<int>());
                    return true;
                })];

                var zipMappings = new Dictionary<string, int>();
                foreach (var zip in zips)
                {
                    if (zip.Zip.Length != 5 ||
                        !zip.Zip.All(char.IsDigit) ||
                        zip.LocationCode <= 0)
                    {
                        throw new InvalidDataException($"Blank or malformed short ZIP: {zip.Zip}");
                    }
                    if (zipMappings.TryGetValue(zip.Zip, out var existingLocationCode))
                    {
                        if (existingLocationCode == zip.LocationCode)
                        {
                            continue;
                        }
                        zipMappings[zip.Zip] = Math.Min(existingLocationCode, zip.LocationCode);
                    }
                    else
                    {
                        zipMappings.Add(zip.Zip, zip.LocationCode);
                    }
                }
                zips = zipMappings
                    .Select(mapping => new ShortZip(mapping.Key, mapping.Value))
                    .ToList();
            }
            catch (Exception ex)
            {
                zips = [];
                Log.Fatal("[Ingest] Failed to load Short Zip Codes into memory.");
                Log.Fatal(ex.Message);
                Log.Fatal(ex.StackTrace ?? "No stacktrace found.");
            }

            return zips.ToFrozenSet();
        }
    }
}
