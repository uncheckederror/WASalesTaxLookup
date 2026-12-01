using Flurl.Http;

using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.HttpOverrides;

using SalesTax.Ingest;
using SalesTax.Lookup;
using SalesTax.Mcp;
using SalesTax.Models;
using SalesTax.Parsing;

using Scalar.AspNetCore;

using Serilog;
using Serilog.Events;

using ModelContextProtocol.Server;
using Microsoft.Extensions.DependencyInjection;

using System.Collections.Frozen;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.OpenApi;
var builder = WebApplication.CreateBuilder(args);

var fallbackUrl = StartupDefaults.ResolveFallbackUrl(builder.Configuration);
if (fallbackUrl is not null)
{
    builder.WebHost.UseUrls(fallbackUrl);
}

AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
{
    Log.Fatal("Unhandled process exception.");
    Log.Fatal(eventArgs.ExceptionObject?.ToString() ?? "No exception details.");
};

// Setup logging.
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
    .Enrich.FromLogContext()
    // Enabled only for running locally or debugging.
    //.WriteTo.Console()
    .WriteTo.File("log.txt",
    rollingInterval: RollingInterval.Day,
    rollOnFileSizeLimit: true,
    retainedFileCountLimit: 2,
    retainedFileTimeLimit: TimeSpan.FromDays(3))
    .CreateLogger();

Log.Information("The WA Sales Tax Rate Lookup API is starting up.");

// Get the configuration keys
var config = builder.Configuration;
var typedConfig = new AppSettings();
config.Bind(typedConfig);
typedConfig.LookupCache.GeocodingTtlSeconds =
    Math.Clamp(typedConfig.LookupCache.GeocodingTtlSeconds, 30, 3600);
typedConfig.LookupCache.LocodeTtlSeconds =
    Math.Clamp(typedConfig.LookupCache.LocodeTtlSeconds, 30, 3600);
typedConfig.LookupCache.FinalLookupTtlSeconds =
    Math.Clamp(typedConfig.LookupCache.FinalLookupTtlSeconds, 30, 3600);
typedConfig.LookupCache.MaxEntries =
    Math.Clamp(typedConfig.LookupCache.MaxEntries, 100, 100000);
if (!builder.Environment.IsEnvironment("Testing") &&
    !StartupDefaults.ValidateConfiguration(builder.Configuration, typedConfig, out var configurationError))
{
    throw new InvalidOperationException($"Invalid application configuration: {configurationError}");
}
builder.Services.AddSingleton(typedConfig);
if (typedConfig.ForwardedHeaders.Enabled)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders =
            ForwardedHeaders.XForwardedFor |
            ForwardedHeaders.XForwardedProto |
            ForwardedHeaders.XForwardedHost;
        options.KnownProxies.Clear();
        foreach (var proxy in typedConfig.ForwardedHeaders.KnownProxies)
        {
            if (System.Net.IPAddress.TryParse(proxy, out var address))
            {
                options.KnownProxies.Add(address);
            }
        }
    });
}

builder.Services.AddProblemDetails();
builder.Services.AddMemoryCache(options =>
{
    options.SizeLimit = Math.Clamp(
        typedConfig.LookupCache.MaxEntries,
        100,
        100000);
});

List<string> urls = [];
var snapshotStore = new TaxDataSnapshotStore();
builder.Services.AddSingleton(snapshotStore);
builder.Services.AddSingleton<SalesTax.Lookup.LookupCacheService>();
var snapshotIngestor = new TaxDataSnapshotIngestor();
builder.Services.AddSingleton(snapshotIngestor);
var metrics = new SalesTax.Observability.SalesTaxMetrics();
builder.Services.AddSingleton(metrics);

builder.Services.AddHttpClient("SalesTax.Upstream")
    .ConfigureHttpClient(client =>
    {
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(
            Math.Max(5, typedConfig.Ingest.UpstreamTimeoutSeconds * 2));
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(
            Math.Max(1, typedConfig.Ingest.UpstreamTimeoutSeconds));
        options.Retry.MaxRetryAttempts = Math.Max(0, typedConfig.Ingest.UpstreamRetryAttempts - 1);
        options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(
            Math.Max(5, typedConfig.Ingest.UpstreamCircuitBreakSeconds));
    });

if (builder.Environment.IsEnvironment("Testing"))
{
    var testRate = new TaxRate("Test", 42, 0.065, 0.019, 0, 0.084, new DateTime(2024, 1, 1), new DateTime(2100, 12, 31));
    var testSnapshot = new TaxDataSnapshot(
        new Dictionary<int, TaxRate> { { 42, testRate } }.ToFrozenDictionary(),
        new[] { new ShortZip("98501", 42) }.ToFrozenSet(),
        new[]
        {
            new AddressRange(1, 9999, 'E', "MAIN", "98501", "", "Q1", 42, 'N', "", "")
        }.ToFrozenSet(),
        typedConfig.EnableLegacy,
        new TaxSnapshotMetadata(
            Period.CurrentPeriod().PeriodLit,
            Period.CurrentPeriod().PeriodLit,
            null,
            null,
            null,
            DateTimeOffset.UtcNow,
            new Dictionary<string, string>
            {
                ["test"] = new string('0', 64)
            },
            0));
    snapshotStore.TryActivate(testSnapshot);

    builder.Services.AddSingleton(testSnapshot.TaxRates);
    builder.Services.AddSingleton(testSnapshot.ZipCodes);
    builder.Services.AddSingleton(testSnapshot.AddressRanges);
}
else
{
    var candidate = await snapshotIngestor.LoadAsync(
        typedConfig,
        typedConfig.Ingest.StartupRetryAttempts,
        typedConfig.Ingest.RetryIntervalMinutes);
    if (candidate is not null)
    {
        var activated = snapshotStore.TryActivate(candidate);
        metrics.IngestionCompleted(activated);
        builder.Services.AddSingleton(candidate.TaxRates);
        builder.Services.AddSingleton(candidate.ZipCodes);
        builder.Services.AddSingleton(candidate.AddressRanges);
        Log.Information("Ingest(s) completed.");
    }
    else
    {
        metrics.IngestionCompleted(false);
        Log.Fatal("Required startup datasets could not be ingested; service is not ready.");
        builder.Services.AddSingleton(snapshotStore.Current.TaxRates);
        builder.Services.AddSingleton(snapshotStore.Current.ZipCodes);
        builder.Services.AddSingleton(snapshotStore.Current.AddressRanges);
    }

    builder.Services.AddHostedService<QuarterlySnapshotReloadService>();
}

// Add services to the container.
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer((document, context, cancellationToken) =>
    {
        document.Info = new()
        {
            Title = "WA Sales Tax Lookup API",
            Version = "v1",
            Description = $"Find the correct sales tax rate to apply to transactions in Washington State based on an address. Authentication: none; all endpoints are public. Rate limits: none are currently enforced by this application. Freshness: use /health/status or /health/ready for snapshot data freshness. Representative example: /GetTaxRate?addr=6500 Linderson Way&city=Olympia&zip=98501 Learn more about the WA Sales Tax Rate Lookup URL Interface provided by the Washington State Department of Revenue here: https://dor.wa.gov/wa-sales-tax-rate-lookup-url-interface Review the source code for this project on GitHub: https://github.com/uncheckederror/WASalesTaxLookup",
            License = new()
            {
                Url = new("https://github.com/uncheckederror/WASalesTaxLookup/blob/master/LICENSE"),
                Name = "GNU Affero General Public License v3.0"
            },
            Contact = new() { Name = "Thomas Ryan", Url = new("https://thomasryan.dev/") },
            TermsOfService = new("https://github.com/uncheckederror/WASalesTaxLookup"),
        };

        document.Info.Extensions ??= new Dictionary<string, IOpenApiExtension>();
        document.Info.Extensions["x-authentication"] = new JsonNodeExtension(JsonSerializer.SerializeToNode(new
        {
            required = false,
            type = "none",
            description = "Public API; no API key, token, or user authentication is required."
        })!);
        document.Info.Extensions["x-rate-limit"] = new JsonNodeExtension(JsonSerializer.SerializeToNode(new
        {
            enforced = false,
            description = "No application-level rate limit is currently enforced.",
            retryAfter = (string?)null
        })!);
        document.Info.Extensions["x-data-freshness"] = new JsonNodeExtension(JsonSerializer.SerializeToNode(new
        {
            live = "/health/live",
            ready = "/health/ready",
            status = "/health/status"
        })!);

        if (document.Paths.TryGetValue("/GetTaxRate", out var getTaxRatePath))
        {
            if (getTaxRatePath?.Operations is not null
                && getTaxRatePath.Operations.TryGetValue(System.Net.Http.HttpMethod.Get, out var getTaxRateOperation)
                && getTaxRateOperation is not null)
            {
                foreach (var parameter in getTaxRateOperation.Parameters ?? [])
                {
                    if (parameter is OpenApiParameter concreteParameter)
                    {
                        concreteParameter.Example = parameter.Name switch
                        {
                            "addr" => JsonValue.Create("6500 Linderson Way"),
                            "city" => JsonValue.Create("Olympia"),
                            "zip" => JsonValue.Create("98501"),
                            _ => concreteParameter.Example
                        };
                    }
                }
            }
        }

        if (document.Paths.TryGetValue("/AddressRates.aspx", out var legacyAspxPath)
            && legacyAspxPath is not null)
        {
            if (legacyAspxPath.Operations is not null
                && legacyAspxPath.Operations.TryGetValue(System.Net.Http.HttpMethod.Get, out var legacyAspxOperation)
                && legacyAspxOperation is not null)
            {
                legacyAspxOperation.Deprecated = true;
            }
        }
        if (document.Paths.TryGetValue("/AddressRates", out var legacyAddressPath)
            && legacyAddressPath is not null)
        {
            if (legacyAddressPath.Operations is not null
                && legacyAddressPath.Operations.TryGetValue(System.Net.Http.HttpMethod.Get, out var legacyAddressOperation)
                && legacyAddressOperation is not null)
            {
                legacyAddressOperation.Deprecated = true;
            }
        }
        if (document.Paths.TryGetValue("/PreciseRate", out var preciseRatePath)
            && preciseRatePath is not null)
        {
            if (preciseRatePath.Operations is not null
                && preciseRatePath.Operations.TryGetValue(System.Net.Http.HttpMethod.Get, out var preciseRateOperation)
                && preciseRateOperation is not null)
            {
                preciseRateOperation.Deprecated = true;
            }
        }

        // https://github.com/scalar/scalar/discussions/4468
        document.Servers = [];
        return Task.CompletedTask;
    });
});

builder.Services.AddHttpContextAccessor();

builder.Services.AddMcpServer(options =>
{
    options.ServerInfo = new()
    {
        Name = "wa-sales-tax-mcp",
        Version = "1.0.0",
        Title = "WA Sales Tax Lookup MCP"
    };
    options.ServerInstructions =
        "Public, read-only MCP tools for Washington State sales tax address lookup. " +
        "No authentication or API key is required. No application-level rate limit is currently enforced. " +
        "Check get_health_status or /health/ready before lookup tools. " +
        "Use lookup_tax_rate for new integrations; lookup_legacy_address_rates is deprecated compatibility.";
})
.WithHttpTransport()
.WithTools<SalesTaxMcpTools>();

// Cache the OpenAPI document per https://learn.microsoft.com/en-us/aspnet/core/fundamentals/openapi/aspnetcore-openapi?view=aspnetcore-9.0&tabs=visual-studio
var app = builder.Build();

if (typedConfig.ForwardedHeaders.Enabled)
{
    app.UseForwardedHeaders();
}
if (!builder.Environment.IsEnvironment("Development") &&
    !builder.Environment.IsEnvironment("Testing"))
{
    app.UseHsts();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMiddleware<SalesTax.Observability.CorrelationIdMiddleware>();

// https://github.com/andrewlock/NetEscapades.AspNetCore.SecurityHeaders
app.UseSecurityHeaders();

app.MapOpenApi();
app.MapScalarApiReference(options =>
{
    options.WithTitle("WA Sales Tax Rate Lookup API");
    options.WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient);
    options.WithOperationTitleSource(OperationTitleSource.Summary);
    options.WithJsonDocumentDownload();
    options.WithClassicLayout();
});
app.MapMcp("/mcp");

app.MapGet("/metrics", ([FromServices] SalesTax.Observability.SalesTaxMetrics metrics) =>
    Results.Text(metrics.ToPrometheusText(), "text/plain; version=0.0.4"))
    .WithName("Metrics")
    .WithTags("Health")
    .ExcludeFromDescription();

app.MapGet("/llms.txt", () =>
{
    var llmsPath = Path.Combine(AppContext.BaseDirectory, "llms.txt");
    if (!File.Exists(llmsPath))
    {
        llmsPath = Path.Combine(builder.Environment.ContentRootPath, "..", "llms.txt");
    }
    if (!File.Exists(llmsPath))
    {
        llmsPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "llms.txt"));
    }
    return File.Exists(llmsPath)
        ? Results.Text(File.ReadAllText(llmsPath), "text/plain; charset=utf-8")
        : Results.NotFound();
})
    .WithName("AgentInstructions")
    .WithTags("Documentation")
    .WithSummary("Agent-oriented service and lookup instructions")
    .ExcludeFromDescription();

app.MapGet("/.well-known/api-catalog",
    ([FromServices] TaxDataSnapshotStore snapshotStore) =>
    {
        var snapshot = snapshotStore.Current;
        var metadata = snapshot.Metadata;
        return Results.Ok(new
        {
            schemaVersion = "1.0",
            name = "WA Sales Tax Lookup API",
            description = "Public machine-readable catalog for Washington State sales tax address lookup.",
            openapi = new
            {
                url = "/openapi/v1.json",
                specification = "OpenAPI",
                version = "3.1"
            },
            service = new
            {
                baseUrl = "/",
                agentInstructions = "/llms.txt",
                supportedFormats = new[]
                {
                    "application/json",
                    "text/xml",
                    "text/html"
                },
                updateCadence = "quarterly",
                refreshPolicy = "Startup and bounded periodic snapshot refresh; preserve the last valid snapshot on reload failure.",
                authentication = "none",
                rateLimiting = "not-enforced"
            },
            mcp = new
            {
                url = "/mcp",
                transport = "streamable-http",
                authentication = "none",
                rateLimit = "none",
                tools = new[]
                {
                    "lookup_tax_rate",
                    "lookup_legacy_address_rates",
                    "get_health_status",
                    "get_snapshot_metadata"
                }
            },
            documentation = new
            {
                url = "/scalar/v1"
            },
            authentication = new
            {
                required = false,
                type = "none",
                description = "Public API; no API key, token, or user authentication is required."
            },
            rateLimit = new
            {
                enforced = false,
                description = "No application-level rate limit is currently enforced.",
                retryAfter = (string?)null
            },
            dataFreshness = new
            {
                status = snapshotStore.IsReady ? "ready" : "not_ready",
                ingestedQuarter = metadata?.IngestedQuarter,
                effectivePeriod = metadata?.EffectivePeriod,
                lastSuccessfulIngestUtc = metadata?.LastSuccessfulIngestUtc,
                taxRatesSourceUrl = metadata?.TaxRatesSourceUrl,
                zipCodesSourceUrl = metadata?.ZipCodesSourceUrl,
                addressRangesSourceUrl = metadata?.AddressRangesSourceUrl,
                archiveChecksums = metadata?.ArchiveChecksums,
                retainedCacheBytes = metadata?.RetainedCacheBytes
            },
            health = new
            {
                live = "/health/live",
                ready = "/health/ready",
                status = "/health/status"
            },
            observability = new
            {
                metrics = "/metrics",
                correlationHeader = "X-Correlation-ID",
                structuredLogs = true
            },
            effectiveDates = new
            {
                semantics = "date-only",
                timezone = "UTC",
                quarterlyBoundaries = "inclusive"
            },
            upstreamResilience = new
            {
                timeoutSeconds = typedConfig.Ingest.UpstreamTimeoutSeconds,
                retryAttempts = typedConfig.Ingest.UpstreamRetryAttempts,
                circuitBreakSeconds = typedConfig.Ingest.UpstreamCircuitBreakSeconds
            },
            lookupCache = new
            {
                geocodingTtlSeconds = typedConfig.LookupCache.GeocodingTtlSeconds,
                locodeTtlSeconds = typedConfig.LookupCache.LocodeTtlSeconds,
                finalLookupTtlSeconds = typedConfig.LookupCache.FinalLookupTtlSeconds,
                maxEntries = typedConfig.LookupCache.MaxEntries,
                finalKeyIsolation = "normalized address/ZIP/effective date/snapshot quarter/reload identity",
                excludes = new[]
                {
                    "malformed",
                    "not_ready",
                    "upstream_failure",
                    "not_found"
                }
            },
            legacyEndpoints = new object[]
            {
                new
                {
                    path = "/AddressRates.aspx",
                    method = "GET",
                    status = typedConfig.EnableLegacy ? "enabled" : "disabled",
                    deprecated = true,
                    replacement = "/GetTaxRate"
                },
                new
                {
                    path = "/AddressRates",
                    method = "GET",
                    status = "enabled",
                    deprecated = true,
                    replacement = "/GetTaxRate"
                },
                new
                {
                    path = "/PreciseRate",
                    method = "GET",
                    status = "enabled",
                    deprecated = true,
                    replacement = "/GetTaxRate"
                }
            },
            examples = new object[]
            {
                new
                {
                    operation = "GetTaxRate",
                    method = "GET",
                    url = "/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501",
                    description = "Representative address lookup for a Washington State address."
                },
                new
                {
                    operation = "LegacyAddressRates",
                    method = "GET",
                    url = "/AddressRates.aspx?output=xml&addr=6500%20Linderson%20Way&city=Olympia&zip=98501",
                    description = "Deprecated compatibility example; use GetTaxRate for new integrations."
                }
            }
        });
    })
    .WithName("ApiCatalog")
    .WithTags("Documentation")
    .WithSummary("Discover API metadata and machine-readable service information")
    .Produces(StatusCodes.Status200OK);

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }))
    .WithName("Liveness")
    .WithTags("Health")
    .ExcludeFromDescription();

app.MapGet("/health/ready", ([FromServices] TaxDataSnapshotStore SnapshotStore) =>
{
    return SnapshotStore.IsReady
        ? Results.Ok(new
        {
            status = "ready",
            ingestedQuarter = SnapshotStore.Current.Metadata?.IngestedQuarter,
            effectivePeriod = SnapshotStore.Current.Metadata?.EffectivePeriod,
            taxRatesSourceUrl = SnapshotStore.Current.Metadata?.TaxRatesSourceUrl,
            zipCodesSourceUrl = SnapshotStore.Current.Metadata?.ZipCodesSourceUrl,
            addressRangesSourceUrl = SnapshotStore.Current.Metadata?.AddressRangesSourceUrl,
            lastSuccessfulIngestUtc = SnapshotStore.Current.Metadata?.LastSuccessfulIngestUtc,
            archiveChecksums = SnapshotStore.Current.Metadata?.ArchiveChecksums,
            retainedCacheBytes = SnapshotStore.Current.Metadata?.RetainedCacheBytes
        })
        : Results.Json(new
        {
            status = "not_ready",
            ingestedQuarter = (string?)null,
            effectivePeriod = (string?)null,
            lastSuccessfulIngestUtc = (DateTimeOffset?)null
        }, statusCode: StatusCodes.Status503ServiceUnavailable);
})
    .WithName("Readiness")
    .WithTags("Health")
    .ExcludeFromDescription();

app.MapGet("/health/status", ([FromServices] TaxDataSnapshotStore SnapshotStore) =>
{
    var snapshot = SnapshotStore.Current;
    var metadata = snapshot.Metadata;
    return Results.Ok(new
    {
        status = SnapshotStore.IsReady ? "ready" : "not_ready",
        ingestedQuarter = metadata?.IngestedQuarter,
        effectivePeriod = metadata?.EffectivePeriod,
        taxRatesSourceUrl = metadata?.TaxRatesSourceUrl,
        zipCodesSourceUrl = metadata?.ZipCodesSourceUrl,
        addressRangesSourceUrl = metadata?.AddressRangesSourceUrl,
        lastSuccessfulIngestUtc = metadata?.LastSuccessfulIngestUtc,
        archiveChecksums = metadata?.ArchiveChecksums,
        retainedCacheBytes = metadata?.RetainedCacheBytes
    });
})
    .WithName("Status")
    .WithTags("Health")
    .ExcludeFromDescription();

app.MapGet("/GetTaxRate",
    async ([FromServices] TaxDataSnapshotStore SnapshotStore,
           [FromServices] AppSettings AppSettings,
           [FromServices] SalesTax.Observability.SalesTaxMetrics metrics,
           [FromServices] LookupCacheService LookupCache,
           HttpContext httpContext,
           string addr = "",
           string city = "",
           string zip = "") =>
    {
        var started = Stopwatch.StartNew();
        var correlationId = httpContext.Response.Headers["X-Correlation-ID"].ToString();
        using var activity = metrics.StartLookup(correlationId);
        if (!SnapshotStore.IsReady)
        {
            started.Stop();
            metrics.LookupFailed("not_ready");
            Log.Warning("[Lookup] CorrelationId={CorrelationId} Outcome={Outcome} DurationMs={DurationMs}",
                correlationId, "not_ready", started.Elapsed.TotalMilliseconds);
            return Results.Json(
                new ProblemDetails
                {
                    Status = 503,
                    Title = "Service not ready",
                    Type = "Readiness failure",
                    Detail = "Required tax datasets have not been ingested successfully."
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var snapshot = SnapshotStore.Current;
        var result = await Endpoints.GISLookupAsync(
            snapshot.TaxRates,
            AppSettings,
            addr,
            city,
            zip,
             httpContext.RequestAborted,
             LookupCache,
             snapshot,
             metrics);
        started.Stop();
        var actualResult = result.Result;
        var status = actualResult is IStatusCodeHttpResult statusResult
            ? statusResult.StatusCode
            : StatusCodes.Status200OK;
        var outcome = status switch
        {
            >= 500 => "upstream_failure",
            >= 400 => "lookup_failed",
            _ => "success"
        };
        if (status >= StatusCodes.Status400BadRequest)
        {
            metrics.LookupFailed(outcome);
        }
        metrics.LookupCompleted(outcome, started.Elapsed.TotalMilliseconds);
        Log.Information(
            "[Lookup] CorrelationId={CorrelationId} Outcome={Outcome} StatusCode={StatusCode} DurationMs={DurationMs}",
            correlationId,
            outcome,
            status,
            started.Elapsed.TotalMilliseconds);
        return result;
    })
    .WithName("GetTaxRate")
    .WithTags("Tax Rate Lookup")
    .WithSummary("Find a sales tax rate for a Washington State address")
    .WithDescription(
        "Retrieves the current sales tax rate for a specific address in Washington State. " +
        "The address is geocoded using the ESRI geocoding service, and the coordinates are matched " +
        "against Washington State's Location Code (LOCODE) boundaries to determine the applicable tax rate.\n\n" +
        "**Required Parameters:**\n" +
        "- `addr`: The street address (e.g., '6500 Linderson Way' or '201 S Jackson St'). " +
        "Do not include unit, office, or apartment numbers.\n\n" +
        "**Optional Parameters (at least one required):**\n" +
        "- `city`: The city name (e.g., 'Seattle', 'Tumwater')\n" +
        "- `zip`: The 5-digit ZIP code (e.g., '98104', '98501')\n\n" +
        "**Success Response:**\n" +
        "- Status 200: Returns a TaxRate object with state, local, RTA, and combined rates\n\n" +
        "**Error Responses:**\n" +
        "- Status 400: Invalid parameters or address could not be geocoded\n" +
        "- Status 500: Geocoding/LOCODE/upstream failure or no valid LOCODE/tax-rate match\n" +
        "- Status 503: Required tax snapshot is not ready\n\n" +
        "**Exact 400 Response:**\n" +
        "```json\n{\"status\":400,\"title\":\"Invalid streetAddress\",\"type\":\"Validation failure\",\"detail\":\"The streetAddress parameter is required...\"}\n```\n\n" +
        "**Exact 503 Response:**\n" +
        "```json\n{\"status\":503,\"title\":\"Service not ready\",\"type\":\"Readiness failure\",\"detail\":\"Required tax datasets have not been ingested successfully.\"}\n```\n\n" +
        "**Example:** `/GetTaxRate?addr=6500%20Linderson%20Way&city=Olympia&zip=98501`")
    .Produces<TaxRate>(StatusCodes.Status200OK)
    .Produces<ProblemDetails>(StatusCodes.Status400BadRequest)
    .Produces<ProblemDetails>(StatusCodes.Status500InternalServerError)
    .Produces<ProblemDetails>(StatusCodes.Status503ServiceUnavailable);

if (typedConfig.EnableLegacy)
{
    // Must keep for legacy compatiblity with the State DOR's API.
    app.MapGet("/AddressRates.aspx",
        async (HttpContext context,
               [FromServices] TaxDataSnapshotStore SnapshotStore,
               [FromServices] AppSettings AppSettings,
               [Description("The format of the response, either \"xml\" or \"text\".")] string output = "",
               [Description("The street address.")] string addr = "",
               [Description("The city.")] string city = "",
               [Description("The ZIP code.")] string zip = "") =>
        {
            if (!SnapshotStore.IsReady)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsync("Service not ready");
                return;
            }

            var snapshot = SnapshotStore.Current;
            await Endpoints.LegacyLookupAsync(context, snapshot.TaxRates, snapshot.ZipCodes, snapshot.AddressRanges, output, addr, city, zip);
        })
    .WithName("LegacyAddressRates")
    .WithTags("Legacy")
    .WithSummary("Find a sales tax rate using the Washington State DOR API format")
    .WithDescription(
        "**DEPRECATED**: This endpoint exists solely for backward compatibility with the original " +
        "Washington State Department of Revenue API. New clients should use the `/GetTaxRate` endpoint instead.\n\n" +
        "Returns tax rate information in the same format as the State's original API, supporting both " +
        "XML and HTML responses based on the 'output' parameter.\n\n" +
        "**Parameters:**\n" +
        "- `output` (optional): Response format - 'xml' for XML format, otherwise HTML format (default: HTML)\n" +
        "- `addr`: The street address without unit/office/apt numbers\n" +
        "- `city`: The city name\n" +
        "- `zip`: The 5-digit or 9-digit ZIP code (with or without hyphen)\n\n" +
        "**Response Codes:**\n" +
        "- Code 1: Exact match found (9-digit ZIP)\n" +
        "- Code 2: Address match found\n" +
        "- Code 3: Partial match (ZIP only, no address)\n" +
        "- Code 4: Invalid ZIP code\n" +
        "- Code 5: Only 5-digit ZIP provided\n\n" +
        "**Example:** `/AddressRates.aspx?addr=6500%20Linderson%20Way&city=Olympia&zip=98501&output=xml`");
}

// Exists only to preserve compatibility, not intened for new clients.
app.MapGet("/AddressRates",
    async ([FromServices] TaxDataSnapshotStore SnapshotStore,
           [FromServices] AppSettings AppSettings,
           [FromServices] LookupCacheService LookupCache,
           [FromServices] SalesTax.Observability.SalesTaxMetrics metrics,
           string addr = "",
           string city = "",
           string zip = "") =>
    {
        if (!SnapshotStore.IsReady)
        {
            return Results.Json(
                new ProblemDetails
                {
                    Status = 503,
                    Title = "Service not ready",
                    Type = "Readiness failure",
                    Detail = "Required tax datasets have not been ingested successfully."
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var snapshot = SnapshotStore.Current;
        return await Endpoints.GISLookupAsync(
            snapshot.TaxRates,
            AppSettings,
            addr,
            city,
            zip,
            default,
            LookupCache,
            snapshot,
            metrics);
    })
    .WithName("LegacyAddressRates2")
    .WithTags("Legacy")
    .ExcludeFromDescription();

// Exists only to preserve compatibility, not intened for new clients.
app.MapGet("/PreciseRate",
    async ([FromServices] TaxDataSnapshotStore SnapshotStore,
           [FromServices] AppSettings AppSettings,
           [FromServices] LookupCacheService LookupCache,
           [FromServices] SalesTax.Observability.SalesTaxMetrics metrics,
    int houseNumber, string streetName, string shortZipCode, string zipPlus4
    ) =>
    {
        if (!SnapshotStore.IsReady)
        {
            return Results.Json(
                new ProblemDetails
                {
                    Status = 503,
                    Title = "Service not ready",
                    Type = "Readiness failure",
                    Detail = "Required tax datasets have not been ingested successfully."
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var snapshot = SnapshotStore.Current;
        var normalizedZip = shortZipCode.Trim();
        if (!string.IsNullOrWhiteSpace(zipPlus4))
        {
            var plus4 = zipPlus4.Trim().Replace("-", string.Empty, StringComparison.Ordinal);
            if (!plus4.All(char.IsDigit) || plus4.Length != 4)
            {
                return Results.Json(
                    new ProblemDetails
                    {
                        Status = 400,
                        Title = "Invalid zipPlus4",
                        Type = "Validation failure",
                        Detail = "zipPlus4 must contain exactly 4 digits."
                    },
                    statusCode: StatusCodes.Status400BadRequest);
            }

            var zipCode = new ShortZip(normalizedZip, 0);
            var preciseRange = snapshot.AddressRanges.FirstOrDefault(range =>
                range.ZipCode == normalizedZip
                && range.ZipCodePlus4 == plus4
                && range.AddressRangeLowerBound is not null
                && range.AddressRangeUpperBound is not null
                && houseNumber >= range.AddressRangeLowerBound
                && houseNumber <= range.AddressRangeUpperBound);
            if (preciseRange is not null
                && snapshot.TaxRates.TryGetValue(preciseRange.LocationCode, out var preciseRate)
                && preciseRate.IsEffectiveAt(DateTime.UtcNow))
            {
                return TypedResults.Ok(preciseRate);
            }
        }

        var zip = string.IsNullOrWhiteSpace(zipPlus4)
            ? normalizedZip
            : $"{normalizedZip}{zipPlus4.Trim().Replace("-", string.Empty, StringComparison.Ordinal)}";
        return await Endpoints.GISLookupAsync(
            snapshot.TaxRates,
            AppSettings,
            $"{houseNumber} {streetName}",
            string.Empty,
            zip,
            default,
            LookupCache,
            snapshot,
            metrics);
    })
    .WithName("LegacyPreciseRate")
    .WithTags("Legacy")
    .ExcludeFromDescription();

// This sets the root of the app to the interactive docs, suppressed from the docs as it's purely for convenience.
app.MapGet("/", () => TypedResults.LocalRedirect("/scalar/v1"))
    .WithName("ApiDocumentation")
    .WithTags("Documentation")
    .ExcludeFromDescription()
    .WithSummary("API Documentation")
    .WithDescription("Redirects to the interactive Scalar API documentation at /scalar/v1 for convenient browsing from the root path.");

try
{
    app.Run();
}
catch (Exception ex)
{
    if (StartupDefaults.IsAddressInUse(ex))
    {
        Log.Fatal("The application host could not bind the configured HTTP port because it is already in use.");
        Log.Fatal(ex.ToString());
        throw;
    }
    Log.Fatal("The application host stopped with an exception.");
    Log.Fatal(ex.ToString());
    throw;
}

public static class StartupDefaults
{
    public static string? ResolveFallbackUrl(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var configuredUrl =
            configuration["urls"] ??
            configuration["ASPNETCORE_URLS"];
        return string.IsNullOrWhiteSpace(configuredUrl)
            ? "http://0.0.0.0:5000"
            : null;
    }

    public static bool ValidateConfiguration(
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        AppSettings settings,
        out string error)
    {
        error = string.Empty;

        if (settings.Ingest.RefreshIntervalHours < 1 ||
            settings.Ingest.RefreshIntervalHours > 168)
        {
            error = "Ingest.RefreshIntervalHours must be between 1 and 168.";
            return false;
        }
        if (settings.Ingest.StartupRetryAttempts < 1 ||
            settings.Ingest.StartupRetryAttempts > 10)
        {
            error = "Ingest.StartupRetryAttempts must be between 1 and 10.";
            return false;
        }
        if (settings.Ingest.RecoveryRetryAttempts < 1 ||
            settings.Ingest.RecoveryRetryAttempts > 10)
        {
            error = "Ingest.RecoveryRetryAttempts must be between 1 and 10.";
            return false;
        }
        if (settings.Ingest.RetryIntervalMinutes < 1 ||
            settings.Ingest.RetryIntervalMinutes > 60)
        {
            error = "Ingest.RetryIntervalMinutes must be between 1 and 60.";
            return false;
        }
        if (settings.Ingest.RetentionArchiveCount < 1 ||
            settings.Ingest.RetentionArchiveCount > 100)
        {
            error = "Ingest.RetentionArchiveCount must be between 1 and 100.";
            return false;
        }
        if (settings.Ingest.RetentionMaxBytes < 1024 * 1024 ||
            settings.Ingest.RetentionMaxBytes > 100L * 1024 * 1024 * 1024)
        {
            error = "Ingest.RetentionMaxBytes must be between 1 MB and 100 GB.";
            return false;
        }

        var urlsValue = configuration["urls"];
        var aspNetCoreUrls = configuration["ASPNETCORE_URLS"];
        if (!string.IsNullOrWhiteSpace(urlsValue) &&
            !string.IsNullOrWhiteSpace(aspNetCoreUrls) &&
            !string.Equals(urlsValue, aspNetCoreUrls, StringComparison.OrdinalIgnoreCase))
        {
            error = "Conflicting urls and ASPNETCORE_URLS settings.";
            return false;
        }

        foreach (var url in new[]
        {
            settings.ConnectionStrings.BaseDataUrl,
            settings.ConnectionStrings.GeocodingServiceBaseURL,
            settings.ConnectionStrings.LOCODELookupBaseURL
        })
        {
            if (!string.IsNullOrWhiteSpace(url) &&
                (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            {
                error = $"Unsafe or invalid service URL: {url}";
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.Ingest.CacheDirectory))
        {
            try
            {
                Directory.CreateDirectory(settings.Ingest.CacheDirectory);
                var probePath = Path.Combine(
                    settings.Ingest.CacheDirectory,
                    ".write-test-" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probePath, "write-test");
                File.Delete(probePath);
            }
            catch (Exception ex)
            {
                error = $"Ingest cache directory is unavailable or not writable: {ex.Message}";
                return false;
            }
        }

        return true;
    }

    public static bool IsAddressInUse(Exception exception)
    {
        if (exception is Microsoft.AspNetCore.Connections.AddressInUseException)
        {
            return true;
        }
        if (exception is System.Net.Sockets.SocketException socketException)
        {
            return socketException.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse;
        }
        if (exception.InnerException is not null)
        {
            return IsAddressInUse(exception.InnerException);
        }
        return exception.Message.Contains(
            "address already in use",
            StringComparison.OrdinalIgnoreCase);
    }
}

// Required to support the integration tests in the test project.
public partial class Program { }

public static class Endpoints
{
    public static async Task LegacyLookupAsync
    (
        HttpContext context,
        [FromServices] FrozenDictionary<int, TaxRate> TaxRates,
        [FromServices] FrozenSet<ShortZip> ZipCodes,
        [FromServices] FrozenSet<AddressRange> AddressRanges,
        [Description("The format of the response, either \"xml\" or \"text\".")] string output = "",
        [Description("The street address of the customer/point of sale. (ex. \"6500 Linderson way\") Please do not include unit, office, or apt numbers. Just the simple physical address.")] string addr = "",
        [Description("The city of that the customer/point of resides in. (ex. \"Olympia\")")] string city = "",
        [Description("The 5 digit Zip Code. (ex. \"98501\") Plus4 Zip Codes are optional. (ex. \"98501-6561\" or \"985016561\" )")] string zip = ""
    )
    {
        bool useXml = output is "xml";
        bool useText = output is "text";
        if (output is "" && context.Request.Query.Count == 0)
        {
            useText = true;
        }
        bool hasSupportedOutput = useXml || useText;
        string xmlStart = hasSupportedOutput
            ? "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
            : "<?xml version=\"1.0\" encoding=\"utf-8\"?>";
        if (useXml)
        {
            context.Response.ContentType = "text/xml; charset=utf-8";
        }
        else
        {
            context.Response.ContentType = "text/html; charset=utf-8";
        }

        zip = zip.Trim();

        if (!hasSupportedOutput)
        {
            context.Response.StatusCode = 200;
            if (useXml)
            {
                await context.Response.WriteAsync(xmlStart + "<response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"missing parameter.  output, address and zipcode must be present.\" />");
            }
            else
            {
                await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=missing parameter.  output, address and zipcode must be present.");
            }
            return;
        }

        // Fail fast on invalid zip codes.
        if (!string.IsNullOrWhiteSpace(zip) && (zip.Length == 5 || zip.Length == 9 || zip.Length == 10))
        {
            ShortZip matchingZip = new ShortZip("", 0);
            string matchingZipKey;

            // Find a representitive zip code entry as a starting place.
            switch (zip.Length)
            {
                case 5:
                    matchingZipKey = zip;
                    break;
                case 9:
                    matchingZipKey = zip[..5];
                    break;
                case 10:
                    zip = zip.Replace("-", string.Empty);
                    matchingZipKey = zip[..5];
                    break;
                default:
                    matchingZipKey = "";
                    break;
            }
            foreach (var candidate in ZipCodes)
            {
                if (candidate.Zip == matchingZipKey)
                {
                    matchingZip = candidate;
                    break;
                }
            }

            // If no zip code if found return an invalid response.
            if (string.IsNullOrWhiteSpace(matchingZip.Zip))
            {
                context.Response.StatusCode = 200;

                if (useXml)
                {
                    await context.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"Zipcode is invalid format.\" />");
                }
                else
                {
                    await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=Zipcode is invalid format.");
                }
            }
            else if (string.IsNullOrWhiteSpace(addr) && zip.Length == 5)
            {
                // 5 digit ZIP only, no address provided.
                if (!TaxRates.TryGetValue(matchingZip.LocationCode, out var rate) ||
                    !rate.IsEffectiveAt(DateTime.Now))
                {
                    context.Response.StatusCode = 200;
                    if (useXml)
                    {
                        await context.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"Missing tax rate.\" />");
                    }
                    else
                    {
                        await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=Missing tax rate.");
                    }
                    return;
                }

                context.Response.StatusCode = 200;

                if (useXml)
                {
                    var relatedAddressRange = AddressRanges.Where(x => x.ZipCode == matchingZip.Zip).FirstOrDefault();
                    await context.Response.WriteAsync(xmlStart + $"<response loccode=\"{rate.LocationCode}\" localrate=\"{rate.Local.ToString().TrimStart('0')}\" rate=\"{rate.Rate.ToString().TrimStart('0')}\" code=\"5\" xmlns=\"\"><addressline code=\"{rate.LocationCode}\" state=\"WA\" zip=\"{matchingZip.Zip}\" period=\"{Period.CurrentPeriod().PeriodLit}\" rta=\"{relatedAddressRange?.RTA}\" ptba=\"\" cez=\"\" />{rate.ToXML()}</response>");
                }
                else
                {
                    await context.Response.WriteAsync($"LocationCode={rate.LocationCode} Rate={rate.Rate.ToString().TrimStart('0')} ResultCode=5");
                }
            }
            else
            {
                List<AddressRange> relatedAddressRanges;

                if (zip.Length == 9)
                {
                    var plus4 = zip[5..];
                    relatedAddressRanges = AddressRanges.Where(x => x.ZipCode == matchingZip.Zip && x.ZipCodePlus4 == plus4).ToList();

                    // Skip address parsing if there's only one matching address range for the 9 digit ZIP.
                    if (relatedAddressRanges.Count == 1)
                    {
                        var match = relatedAddressRanges.FirstOrDefault();
                        if (match is null)
                        {
                            context.Response.StatusCode = 404;
                            await context.Response.WriteAsync("LocationCode=-1 Rate=-1 ResultCode=3 debughint=Address not found");
                            return;
                        }

                        if (!TaxRates.TryGetValue(match.LocationCode, out var rate) ||
                            !rate.IsEffectiveAt(DateTime.Now))
                        {
                            context.Response.StatusCode = 200;
                            if (useXml)
                            {
                                await context.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"Missing tax rate.\" />");
                            }
                            else
                            {
                                await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=Missing tax rate.");
                            }
                            return;
                        }
                        context.Response.StatusCode = 200;

                        if (useXml)
                        {
                            var parsedAddress = new AddressLineTokenizer(addr);
                            var parsedHouse = int.TryParse(parsedAddress.House?.Lexum, out var houseNumber) ? houseNumber : 0;
                            await context.Response.WriteAsync(xmlStart + $"<response loccode=\"{rate.LocationCode}\" localrate=\"{rate.Local.ToString().TrimStart('0')}\" rate=\"{rate.Rate.ToString().TrimStart('0')}\" code=\"2\" xmlns=\"\">{match.ToXML(parsedHouse)}{rate.ToXML()}</response>");
                        }
                        else
                        {
                            await context.Response.WriteAsync($"LocationCode={rate.LocationCode} Rate={rate.Rate.ToString().TrimStart('0')} ResultCode=2");
                        }
                        return;
                    }
                }
                else
                {
                    relatedAddressRanges = AddressRanges.Where(x => x.ZipCode == matchingZip.Zip).ToList();
                }

                // Fail fast if no address ranges for this zip can be found.
                if (relatedAddressRanges is null || relatedAddressRanges.Count == 0)
                {
                    context.Response.StatusCode = 200;

                    if (useXml)
                    {
                        await context.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"Zipcode is invalid format.\" />");
                    }
                    else
                    {
                        await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=Zipcode is invalid format.");
                    }
                }
                else
                {
                    // Parse the street address and find a similar address range.
                    var parsedStreetAddress = new AddressLineTokenizer(addr);

                    if (parsedStreetAddress.Street is not null &&
                        !string.IsNullOrWhiteSpace(parsedStreetAddress.Street.Lexum))
                    {
                        AddressRange? match = null;
                        double score = -3;
                        double mscore;

                        // Score the potential matches and select the highest rated.
                        foreach (var canidate in relatedAddressRanges)
                        {
                            if ((mscore = parsedStreetAddress.Match(canidate)) > score)
                            {
                                match = canidate;
                                score = mscore;
                            }
                        }

                        // If the score is to low or no match is found fail out.
                        if (match is null || match.LocationCode is 0 || score < -0.1)
                        {
                            context.Response.StatusCode = 404;

                            if (useXml)
                            {
                                await context.Response.WriteAsync(xmlStart + "<response loccode=\"\" localrate=\"\" rate=\"\" code=\"3\" debughint=\"Address not found\"><addressline/><rate/></response>");
                            }
                            else
                            {
                                await context.Response.WriteAsync("LocationCode=-1 Rate=-1 ResultCode=3 debughint=Invalid ZIP");
                            }
                        }
                        else
                        {
                            // Return the tax rate for the matching address range.
                            if (!TaxRates.TryGetValue(match.LocationCode, out var rate) ||
                                !rate.IsEffectiveAt(DateTime.Now))
                            {
                                context.Response.StatusCode = 200;
                                if (useXml)
                                {
                                    await context.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"Missing tax rate.\" />");
                                }
                                else
                                {
                                    await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=Missing tax rate.");
                                }
                                return;
                            }
                            context.Response.StatusCode = 200;

                            var houseLexum = parsedStreetAddress.House?.Lexum;
                            int houseNumber = 0;
                            var check = !string.IsNullOrWhiteSpace(houseLexum) &&
                                        int.TryParse(houseLexum, out houseNumber);

                            if (useXml)
                            {
                                string addressRangeXML = check ? match.ToXML(houseNumber) : match.ToXML();
                                await context.Response.WriteAsync(xmlStart + $"<response loccode=\"{rate.LocationCode}\" localrate=\"{rate.Local.ToString().TrimStart('0')}\" rate=\"{rate.Rate.ToString().TrimStart('0')}\" code=\"2\" xmlns=\"\">{addressRangeXML}{rate.ToXML()}</response>");
                            }
                            else
                            {
                                await context.Response.WriteAsync($"LocationCode={rate.LocationCode} Rate={rate.Rate.ToString().TrimStart('0')} ResultCode=2");
                            }
                        }
                    }
                }
            }
        }
        else
        {
            context.Response.StatusCode = 200;
            if (useXml)
            {
                await context.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\" ?><response loccode=\"-1\" localrate=\"-1\" rate=\"-1\" code=\"9\" debughint=\"Zipcode is invalid format.\" />");
            }
            else
            {
                await context.Response.WriteAsync("LocCode=-1 LocalRate=-1 Rate=-1 Code=9 debughint=Zipcode is invalid format.");
            }
        }
    }
    public static async Task<Results<Ok<TaxRate>, BadRequest<ProblemDetails>, InternalServerError<ProblemDetails>>> GISLookupAsync
    (
        [FromServices] FrozenDictionary<int, TaxRate> TaxRates,
        [FromServices] AppSettings AppSettings,
        [Description("The house number and street name. For example '6500 Linderson Way' or '201 S Jackson St'. Please do not include unit, office, or apt numbers. Just the simple physical address.")] string addr = "",
        [Description("The city that the address exists within. For example 'Seattle' or 'Tumwater'. Optional only if a zip code has been provided.")] string city = "",
        [Description("The 5 digit zip code that the street address exists within. For example '98104' or '98501'. Optional only if a city has been provided.")] string zip = "",
        CancellationToken cancellationToken = default,
        LookupCacheService? lookupCache = null,
        TaxDataSnapshot? snapshot = null,
        SalesTax.Observability.SalesTaxMetrics? metrics = null
    )
    {
        if (string.IsNullOrWhiteSpace(addr))
        {
            return TypedResults.BadRequest(new ProblemDetails() { Status = 400, Title = "Invalid streetAddress", Type = "Validation failure", Detail = "The streetAddress parameter is required and may not be blank, null, or whitespace." });
        }

        if (lookupCache is not null && snapshot is not null)
        {
            var effectiveDate = DateOnly.FromDateTime(DateTime.UtcNow);
            var cached = lookupCache.GetFinal(addr, city, zip, effectiveDate, snapshot);
            if (cached is not null)
            {
                metrics?.CacheHit("final");
                return TypedResults.Ok(cached.Value);
            }
            metrics?.CacheMiss("final");
        }

        // The ZIP code and city are optional in this geocoder, but you have to supply one or the other. So we're not going to validate either.
        // First, try geocoding with the original address
        AddressGeocodeResponse validAddresses;
        try
        {
            if (lookupCache is not null
                && lookupCache.TryGet(
                    lookupCache.GetGeocodingKey(addr, city, zip),
                    out AddressGeocodeResponse cachedGeocode))
            {
                validAddresses = cachedGeocode;
                metrics?.CacheHit("geocoding");
            }
            else
            {
                metrics?.CacheMiss("geocoding");
                validAddresses = await SalesTax.Observability.UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                    AppSettings.ConnectionStrings.GeocodingServiceBaseURL,
                    new Dictionary<string, string?>
                    {
                        ["Address"] = addr,
                        ["City"] = city,
                        ["Postal"] = zip,
                        ["matchOutOfRange"] = "true",
                        ["f"] = "json"
                    },
                    cancellationToken);
                if (validAddresses.candidates.Length > 0)
                {
                    lookupCache?.Set(
                        lookupCache.GetGeocodingKey(addr, city, zip),
                        validAddresses,
                        lookupCache.GeocodingTtl);
                }
            }
        }
        catch (FlurlHttpException)
        {
            return TypedResults.InternalServerError(new ProblemDetails()
            {
                Status = 500,
                Title = "Geocoding service failure",
                Type = "Lookup failure",
                Detail = "The geocoding service failed to process the address."
            });
        }

        // If the original address doesn't return any results, try with abbreviated form as fallback
        if (validAddresses.candidates.Length is 0)
        {
            var abbreviatedAddr = AbbreviateStreetAddress(addr);

            // Only retry if abbreviation actually changed the address
            if (abbreviatedAddr != addr)
            {
                try
                {
                    if (lookupCache is not null
                        && lookupCache.TryGet(
                            lookupCache.GetGeocodingKey(abbreviatedAddr, city, zip),
                            out AddressGeocodeResponse cachedFallback))
                    {
                        validAddresses = cachedFallback;
                        metrics?.CacheHit("geocoding");
                    }
                    else
                    {
                        metrics?.CacheMiss("geocoding");
                        validAddresses = await SalesTax.Observability.UpstreamResilience.PostFormJsonAsync<AddressGeocodeResponse>(
                            AppSettings.ConnectionStrings.GeocodingServiceBaseURL,
                            new Dictionary<string, string?>
                            {
                                ["Address"] = abbreviatedAddr,
                                ["City"] = city,
                                ["Postal"] = zip,
                                ["matchOutOfRange"] = "true",
                                ["f"] = "json"
                            },
                            cancellationToken);
                        if (validAddresses.candidates.Length > 0)
                        {
                            lookupCache?.Set(
                                lookupCache.GetGeocodingKey(abbreviatedAddr, city, zip),
                                validAddresses,
                                lookupCache.GeocodingTtl);
                        }
                    }
                }
                catch (FlurlHttpException)
                {
                    return TypedResults.InternalServerError(new ProblemDetails()
                    {
                        Status = 500,
                        Title = "Geocoding service failure",
                        Type = "Lookup failure",
                        Detail = "The geocoding service failed to process the address."
                    });
                }
            }
        }

        // If we still get back an empty array of features from the geocoding API, return error
        if (validAddresses.candidates.Length is 0)
        {
            return TypedResults.BadRequest(new ProblemDetails() { Status = 400, Title = "Failed to find address", Type = "Lookup failure", Detail = $"Failed to geocoded the address provided. Please try another address, or reformat the current address." });
        }

        var topAddress = validAddresses.candidates.FirstOrDefault().location;

        LOCODEQueryResponse locodes;
        try
        {
            if (lookupCache is not null
                && lookupCache.TryGet(
                    lookupCache.GetLocodeKey(topAddress.x, topAddress.y, validAddresses.spatialReference.wkid),
                    out LOCODEQueryResponse cachedLocode))
            {
                locodes = cachedLocode;
                metrics?.CacheHit("locode");
            }
            else
            {
                metrics?.CacheMiss("locode");
                locodes = await SalesTax.Observability.UpstreamResilience.PostFormJsonAsync<LOCODEQueryResponse>(
                    AppSettings.ConnectionStrings.LOCODELookupBaseURL,
                    new Dictionary<string, string?>
                    {
                        ["esriTimeRelationOverlay"] = "esriTimeRelationOverlaps",
                        ["geometry"] = $"{topAddress.x}, {topAddress.y}",
                        ["geometryType"] = "esriGeometryPoint",
                        ["inSR"] = validAddresses.spatialReference.wkid.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["spatialRel"] = "esriSpatialRelIntersects",
                        ["outFields"] = "LOCCODE",
                        ["f"] = "json"
                    },
                    cancellationToken);
                if (locodes.features is not null && locodes.features.Length > 0)
                {
                    lookupCache?.Set(
                        lookupCache.GetLocodeKey(topAddress.x, topAddress.y, validAddresses.spatialReference.wkid),
                        locodes,
                        lookupCache.LocodeTtl);
                }
            }
        }
        catch (FlurlHttpException)
        {
            return TypedResults.InternalServerError(new ProblemDetails()
            {
                Status = 500,
                Title = "LOCODE service failure",
                Type = "Lookup failure",
                Detail = "The LOCODE service failed to process the coordinates."
            });
        }
        if (locodes.features is null || locodes.features.Length == 0)
        {
            return TypedResults.InternalServerError(new ProblemDetails() { Status = 500, Title = "LOCODE lookup failed", Type = "Lookup failure", Detail = "The LOCODE service returned no features for the geocoded coordinates." });
        }

        string locode = locodes.features[0].attributes.LOCCODE;

        if (string.IsNullOrWhiteSpace(locode))
        {
            return TypedResults.InternalServerError(new ProblemDetails() { Status = 500, Title = "LOCODE lookup failed", Type = "Lookup failure", Detail = "The LOCODE service returned an empty LOCODE." });
        }

        bool validInt = int.TryParse(locode, out int LOCODE);

        if (!validInt)
        {
            return TypedResults.InternalServerError(new ProblemDetails() { Status = 500, Title = "Failed match address", Type = "Lookup failure", Detail = "Failed to find a valid LOCODE for the coordinates geocoded for the address provided. Please try another address, or reformat the current address." });
        }

        bool matchRate = TaxRates.TryGetValue(LOCODE, out var taxRate) &&
                         taxRate.IsEffectiveAt(DateTime.Now);

        if (!matchRate)
        {
            return TypedResults.InternalServerError(new ProblemDetails() { Status = 500, Title = "Failed to match tax rate", Type = "Lookup failure", Detail = "Failed found a valid LOCODE for the provided address, but no matching Tax Rate was found for this LOCODE. Did the Tax Rates ingest correctly?" });
        }

        if (lookupCache is not null && snapshot is not null)
        {
            lookupCache.SetFinal(
                addr,
                city,
                zip,
                DateOnly.FromDateTime(DateTime.UtcNow),
                snapshot,
                taxRate);
        }
        return TypedResults.Ok(taxRate);
    }

    /// <summary>
    /// Abbreviates common street address words to standardized abbreviations.
    /// This improves geocoding accuracy by normalizing address formats.
    /// </summary>
    static string AbbreviateStreetAddress(string address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return address;

        var abbreviations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Common name prefixes/suffixes
            { "\\bDoctor\\b", "Dr" },
            // Street types
            { "\\bStreet\\b", "St" },
            { "\\bAvenue\\b", "Ave" },
            { "\\bRoad\\b", "Rd" },
            { "\\bDrive\\b", "Dr" },
            { "\\bCourt\\b", "Ct" },
            { "\\bLane\\b", "Ln" },
            { "\\bBoulevard\\b", "Blvd" },
            { "\\bWay\\b", "Way" },
            { "\\bCircle\\b", "Cir" },
            { "\\bParkway\\b", "Pkwy" },
            { "\\bPlace\\b", "Pl" },
            { "\\bPlaza\\b", "Plz" },
            { "\\bTerrace\\b", "Ter" },
            { "\\bTrail\\b", "Trl" },
            { "\\bPark\\b", "Park" },
            { "\\bCrossing\\b", "Xing" },
            { "\\bCove\\b", "Cv" },
            { "\\bCreek\\b", "Crk" },
            { "\\bHighway\\b", "Hwy" },
            { "\\bJunction\\b", "Jct" },
            { "\\bLoop\\b", "Loop" },
            { "\\bMall\\b", "Mall" },
            { "\\bManor\\b", "Mnr" },
            { "\\bMeadow\\b", "Mdw" },
            { "\\bMill\\b", "Mill" },
            { "\\bMount\\b", "Mt" },
            { "\\bMountain\\b", "Mtn" },
            { "\\bPath\\b", "Path" },
            { "\\bPike\\b", "Pike" },
            { "\\bRidge\\b", "Rdg" },
            { "\\bRow\\b", "Row" },
            { "\\bRun\\b", "Run" },
            // Directions
            { "\\bNorth\\b", "N" },
            { "\\bSouth\\b", "S" },
            { "\\bEast\\b", "E" },
            { "\\bWest\\b", "W" },
            { "\\bNortheast\\b", "NE" },
            { "\\bNorthwest\\b", "NW" },
            { "\\bSoutheast\\b", "SE" },
            { "\\bSouthwest\\b", "SW" }
        };

        var result = address;
        foreach (var (pattern, abbreviation) in abbreviations)
        {
            result = System.Text.RegularExpressions.Regex.Replace(result, pattern, abbreviation);
        }

        return result;
    }
}
