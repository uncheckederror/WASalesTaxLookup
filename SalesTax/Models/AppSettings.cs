namespace SalesTax.Models
{
    // Do to the way configuration binding works we can't make these classes readonly or into records.
    public class AppSettings
    {
        public Connectionstrings ConnectionStrings { get; set; } = new();
        public bool EnableLegacy { get; set; } = false;
        public IngestSettings Ingest { get; set; } = new();
        public ForwardedHeadersSettings ForwardedHeaders { get; set; } = new();
        public LookupCacheSettings LookupCache { get; set; } = new();
    }

    public class Connectionstrings
    {
        public string WashingtonStateContext { get; set; } = string.Empty;
        public string BaseDataUrl { get; set; } = string.Empty;
        public string GeocodingServiceBaseURL { get; set; } = string.Empty;
        public string LOCODELookupBaseURL { get; set; } = string.Empty;
    }

    public class IngestSettings
    {
        public string CacheDirectory { get; set; } = string.Empty;
        public int RefreshIntervalHours { get; set; } = 24;
        public bool UsePreIngestedArchives { get; set; } = true;
        public int StartupRetryAttempts { get; set; } = 3;
        public int RecoveryRetryAttempts { get; set; } = 3;
        public int RetryIntervalMinutes { get; set; } = 5;
        public int RetentionArchiveCount { get; set; } = 6;
        public long RetentionMaxBytes { get; set; } = 2L * 1024 * 1024 * 1024;
        public int UpstreamRetryAttempts { get; set; } = 3;
        public int UpstreamTimeoutSeconds { get; set; } = 10;
        public int UpstreamCircuitBreakSeconds { get; set; } = 30;
        public long ArchiveMinimumBytes { get; set; } = 100;
        public long ArchiveMaximumBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    }

    public class ForwardedHeadersSettings
    {
        public bool Enabled { get; set; } = false;
        public string[] KnownProxies { get; set; } = [];
    }

    public class LookupCacheSettings
    {
        public int GeocodingTtlSeconds { get; set; } = 300;
        public int LocodeTtlSeconds { get; set; } = 300;
        public int FinalLookupTtlSeconds { get; set; } = 900;
        public int MaxEntries { get; set; } = 10000;
    }

    public sealed class AppSettingsConfigureOptions : Microsoft.Extensions.Options.IPostConfigureOptions<AppSettings>
    {
        public void PostConfigure(string? name, AppSettings options)
        {
            options.LookupCache.GeocodingTtlSeconds =
                Math.Clamp(options.LookupCache.GeocodingTtlSeconds, 30, 3600);
            options.LookupCache.LocodeTtlSeconds =
                Math.Clamp(options.LookupCache.LocodeTtlSeconds, 30, 3600);
            options.LookupCache.FinalLookupTtlSeconds =
                Math.Clamp(options.LookupCache.FinalLookupTtlSeconds, 30, 3600);
            options.LookupCache.MaxEntries =
                Math.Clamp(options.LookupCache.MaxEntries, 100, 100000);
        }
    }

    public sealed class AppSettingsValidator(
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        Microsoft.Extensions.Hosting.IHostEnvironment environment)
        : Microsoft.Extensions.Options.IValidateOptions<AppSettings>
    {
        public Microsoft.Extensions.Options.ValidateOptionsResult Validate(
            string? name,
            AppSettings options)
        {
            if (environment.IsEnvironment("Testing"))
            {
                return Microsoft.Extensions.Options.ValidateOptionsResult.Success;
            }

            if (!global::StartupDefaults.ValidateConfiguration(
                configuration,
                options,
                out var configurationError))
            {
                return Microsoft.Extensions.Options.ValidateOptionsResult.Fail(
                    $"Invalid application configuration: {configurationError}");
            }

            return Microsoft.Extensions.Options.ValidateOptionsResult.Success;
        }
    }
}
