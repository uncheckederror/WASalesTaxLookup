using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;

using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

using SalesTax.Models;

namespace SalesTax.Mcp;

[McpServerToolType]
public sealed class SalesTaxMcpTools
{
    private readonly TaxDataSnapshotStore _snapshotStore;
    private readonly AppSettings _settings;
    private readonly SalesTax.Lookup.LookupCacheService _lookupCache;
    private readonly SalesTax.Observability.SalesTaxMetrics _metrics;
    private readonly IHttpClientFactory? _httpClientFactory;

    public SalesTaxMcpTools(TaxDataSnapshotStore snapshotStore, AppSettings settings)
        : this(
            snapshotStore,
            settings,
            new SalesTax.Lookup.LookupCacheService(
                new Microsoft.Extensions.Caching.Memory.MemoryCache(
                    new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions { SizeLimit = 100 }),
                settings),
            new SalesTax.Observability.SalesTaxMetrics())
    {
    }

    public SalesTaxMcpTools(
        TaxDataSnapshotStore snapshotStore,
        AppSettings settings,
        SalesTax.Lookup.LookupCacheService lookupCache,
        SalesTax.Observability.SalesTaxMetrics metrics,
        IHttpClientFactory? httpClientFactory = null)
    {
        _snapshotStore = snapshotStore;
        _settings = settings;
        _lookupCache = lookupCache;
        _metrics = metrics;
        _httpClientFactory = httpClientFactory;
    }

    [McpServerTool(Name = "lookup_tax_rate", Title = "Look up a Washington sales tax rate", UseStructuredContent = true, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Returns the public Washington State sales tax rate for a street address. No authentication or API key is required.")]
    public async Task<CallToolResult> LookupTaxRate(
        [Description("Street address including house number and street name. Example: 6500 Linderson Way."),
         Required,
         MaxLength(200)]
        string addr,
        [Description("City name. Optional when a 5-digit ZIP code is provided. Example: Olympia."),
         MaxLength(100)]
        string city = "",
        [Description("5-digit ZIP code. Optional when city is provided. Example: 98501."),
         RegularExpression(@"^\d{5}$")]
        string zip = "",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(addr))
        {
            return Error("invalid_input", "Street address is required.");
        }

        if (addr.Length > 200 || city.Length > 100)
        {
            return Error("invalid_input", "Address or city exceeds the maximum supported length.");
        }

        if (!string.IsNullOrWhiteSpace(zip) && zip.Length != 5)
        {
            return Error("invalid_input", "ZIP must contain exactly 5 digits.");
        }

        if (!string.IsNullOrWhiteSpace(zip) && !zip.All(char.IsDigit))
        {
            return Error("invalid_input", "ZIP must contain exactly 5 digits.");
        }

        if (!_snapshotStore.IsReady)
        {
            return Error("not_ready", "Required tax datasets are not ready. Retry after /health/ready reports ready.");
        }

        var result = await Endpoints.GISLookupAsync(
            _snapshotStore.Current.TaxRates,
            _settings,
            addr,
            city,
            zip,
            cancellationToken,
            _lookupCache,
            _snapshotStore.Current,
            _metrics,
            _httpClientFactory);

        var actualResult = result.Result;
        var status = actualResult is IStatusCodeHttpResult statusResult
            ? statusResult.StatusCode
            : StatusCodes.Status200OK;
        if (status is >= StatusCodes.Status400BadRequest)
        {
            var problem = actualResult is IValueHttpResult valueResult ? valueResult.Value : null;
            return Error(status == StatusCodes.Status400BadRequest ? "lookup_failed" : "upstream_failure",
                problem is ProblemDetails details ? details.Detail ?? details.Title ?? "Lookup failed." : "Lookup failed.");
        }

        if (actualResult is IValueHttpResult taxValueResult && taxValueResult.Value is TaxRate taxRate)
        {
            return Success(new
            {
                address = addr,
                city,
                zip,
                taxRate,
                example = new
                {
                    address = "6500 Linderson Way",
                    city = "Olympia",
                    zip = "98501"
                }
            });
        }

        return Error("lookup_failed", "The lookup did not return a tax rate.");
    }

    [McpServerTool(Name = "lookup_legacy_address_rates", Title = "Look up legacy DOR address rates", UseStructuredContent = true, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Calls the deprecated Washington State DOR compatibility endpoint format. Use lookup_tax_rate for new integrations.")]
    public async Task<CallToolResult> LookupLegacyAddressRates(
        [Description("Response format. Must be xml or text."),
         Required]
        string output = "text",
        [Description("Street address without unit or apartment number."),
         MaxLength(200)]
        string addr = "",
        [Description("City name."),
         MaxLength(100)]
        string city = "",
        [Description("5-digit, 9-digit, or 10-character ZIP, including an optional hyphen."),
         MaxLength(10)]
        string zip = "",
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_settings.EnableLegacy is false)
        {
            return Error("legacy_disabled", "The legacy AddressRates.aspx compatibility endpoint is disabled.");
        }

        if (output is not ("xml" or "text"))
        {
            return Error("invalid_input", "Output must be either 'xml' or 'text'.");
        }

        if (addr.Length > 200 || city.Length > 100 || zip.Length > 10)
        {
            return Error("invalid_input", "Address, city, or ZIP exceeds the maximum supported length.");
        }

        if (!_snapshotStore.IsReady)
        {
            return Error("not_ready", "Required tax datasets are not ready. Retry after /health/ready reports ready.");
        }

        await using var stream = new MemoryStream();
        var context = new DefaultHttpContext();
        context.Request.QueryString = QueryString.Empty;
        context.Response.Body = stream;
        context.RequestAborted = cancellationToken;

        var snapshot = _snapshotStore.Current;
        await Endpoints.LegacyLookupAsync(
            context,
            snapshot.TaxRates,
            snapshot.ZipCodes,
            snapshot.AddressRanges,
            output,
            addr,
            city,
            zip,
            cancellationToken);

        stream.Position = 0;
        using var reader = new StreamReader(stream);
        var body = await reader.ReadToEndAsync();

        return Success(new
        {
            endpoint = "/AddressRates.aspx",
            deprecated = true,
            replacement = "/GetTaxRate",
            output,
            statusCode = context.Response.StatusCode,
            contentType = context.Response.ContentType,
            body
        });
    }

    [McpServerTool(Name = "get_health_status", Title = "Get API health and readiness", UseStructuredContent = true, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Reports liveness and snapshot readiness. Public/no-auth; no rate limit is currently enforced.")]
    public CallToolResult GetHealthStatus()
    {
        var snapshot = _snapshotStore.Current;
        var metadata = snapshot.Metadata;
        return Success(new
        {
            status = _snapshotStore.IsReady ? "ready" : "not_ready",
            live = "/health/live",
            ready = "/health/ready",
            statusUrl = "/health/status",
            ingestedQuarter = metadata?.IngestedQuarter,
            effectivePeriod = metadata?.EffectivePeriod,
            lastSuccessfulIngestUtc = metadata?.LastSuccessfulIngestUtc
        });
    }

    [McpServerTool(Name = "get_snapshot_metadata", Title = "Get tax snapshot metadata", UseStructuredContent = true, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Returns source URLs, freshness, archive checksums, and cache retention metadata for the active tax snapshot.")]
    public CallToolResult GetSnapshotMetadata()
    {
        var snapshot = _snapshotStore.Current;
        var metadata = snapshot.Metadata;

        return Success(new
        {
            status = _snapshotStore.IsReady ? "ready" : "not_ready",
            ingestedQuarter = metadata?.IngestedQuarter,
            effectivePeriod = metadata?.EffectivePeriod,
            taxRatesSourceUrl = metadata?.TaxRatesSourceUrl,
            zipCodesSourceUrl = metadata?.ZipCodesSourceUrl,
            addressRangesSourceUrl = metadata?.AddressRangesSourceUrl,
            lastSuccessfulIngestUtc = metadata?.LastSuccessfulIngestUtc,
            archiveChecksums = metadata?.ArchiveChecksums,
            retainedCacheBytes = metadata?.RetainedCacheBytes,
            authentication = new
            {
                required = false,
                type = "none"
            },
            rateLimit = new
            {
                enforced = false
            }
        });
    }

    private static CallToolResult Success(object value)
    {
        JsonObject json;
        if (value is TaxRate taxRate)
        {
            json = JsonSerializer.SerializeToNode(
                taxRate,
                SalesTaxJsonContext.Default.TaxRate) as JsonObject
                ?? new JsonObject();
        }
        else
        {
            json = JsonSerializer.SerializeToNode(value, value.GetType()) as JsonObject
                ?? new JsonObject();
        }
        using var jsonDocument = JsonDocument.Parse(json.ToJsonString());
        var structuredContent = jsonDocument.RootElement.Clone();

        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock { Text = json.ToJsonString() }
            ],
            StructuredContent = structuredContent,
            IsError = false
        };
    }

    private static CallToolResult Error(string code, string message)
    {
        var json = new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        using var jsonDocument = JsonDocument.Parse(json.ToJsonString());
        var structuredContent = jsonDocument.RootElement.Clone();

        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock { Text = json.ToJsonString() }
            ],
            StructuredContent = structuredContent,
            IsError = true
        };
    }
}
