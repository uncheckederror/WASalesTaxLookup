using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace SalesTax.Observability;

public sealed class SalesTaxMetrics : IDisposable
{
    public const string MeterName = "WASalesTaxLookup";

    private readonly Meter _meter;
    private readonly Counter<long> _lookups;
    private readonly Counter<long> _lookupFailures;
    private readonly Counter<long> _ingestionRuns;
    private readonly Counter<long> _ingestionFailures;
    private readonly Histogram<double> _lookupDuration;
    private long _lookupCount;
    private long _lookupFailureCount;
    private long _ingestionRunCount;
    private long _ingestionFailureCount;
    private long _cacheHitCount;
    private long _cacheMissCount;

    public SalesTaxMetrics()
    {
        _meter = new Meter(MeterName, "1.0");
        _lookups = _meter.CreateCounter<long>("salestax.lookups");
        _lookupFailures = _meter.CreateCounter<long>("salestax.lookup.failures");
        _ingestionRuns = _meter.CreateCounter<long>("salestax.ingestion.runs");
        _ingestionFailures = _meter.CreateCounter<long>("salestax.ingestion.failures");
        _lookupDuration = _meter.CreateHistogram<double>("salestax.lookup.duration_ms", "ms");
    }

    public Activity? StartLookup(string correlationId)
    {
        var activity = SalesTaxActivitySource.Source.StartActivity("SalesTax.Lookup");
        activity?.SetTag("correlation_id", correlationId);
        return activity;
    }

    public void LookupCompleted(string result, double durationMilliseconds)
    {
        Interlocked.Increment(ref _lookupCount);
        _lookups.Add(1, new KeyValuePair<string, object?>("result", result));
        _lookupDuration.Record(durationMilliseconds, new KeyValuePair<string, object?>("result", result));
    }

    public void LookupFailed(string reason)
    {
        Interlocked.Increment(ref _lookupFailureCount);
        _lookupFailures.Add(1, new KeyValuePair<string, object?>("reason", reason));
    }

    public void IngestionCompleted(bool success)
    {
        Interlocked.Increment(ref _ingestionRunCount);
        _ingestionRuns.Add(1, new KeyValuePair<string, object?>("success", success));
        if (!success)
        {
            Interlocked.Increment(ref _ingestionFailureCount);
            _ingestionFailures.Add(1);
        }
    }

    public void CacheHit(string cache)
    {
        Interlocked.Increment(ref _cacheHitCount);
    }

    public void CacheMiss(string cache)
    {
        Interlocked.Increment(ref _cacheMissCount);
    }

    public string ToPrometheusText()
    {
        return
            "# HELP salestax_lookup_total Number of completed tax lookups.\n" +
            "# TYPE salestax_lookup_total counter\n" +
            $"salestax_lookup_total {Interlocked.Read(ref _lookupCount)}\n" +
            "# HELP salestax_lookup_failure_total Number of tax lookup failures.\n" +
            "# TYPE salestax_lookup_failure_total counter\n" +
            $"salestax_lookup_failure_total {Interlocked.Read(ref _lookupFailureCount)}\n" +
            "# HELP salestax_ingestion_run_total Number of snapshot ingestion runs.\n" +
            "# TYPE salestax_ingestion_run_total counter\n" +
            $"salestax_ingestion_run_total {Interlocked.Read(ref _ingestionRunCount)}\n" +
            "# HELP salestax_ingestion_failure_total Number of failed snapshot ingestion runs.\n" +
            "# TYPE salestax_ingestion_failure_total counter\n" +
            $"salestax_ingestion_failure_total {Interlocked.Read(ref _ingestionFailureCount)}\n" +
            "# HELP salestax_cache_hit_total Number of lookup cache hits.\n" +
            "# TYPE salestax_cache_hit_total counter\n" +
            $"salestax_cache_hit_total {Interlocked.Read(ref _cacheHitCount)}\n" +
            "# HELP salestax_cache_miss_total Number of lookup cache misses.\n" +
            "# TYPE salestax_cache_miss_total counter\n" +
            $"salestax_cache_miss_total {Interlocked.Read(ref _cacheMissCount)}\n";
    }

    public void Dispose()
    {
        _meter.Dispose();
    }
}

public static class SalesTaxActivitySource
{
    public static readonly ActivitySource Source = new("WASalesTaxLookup");
}
