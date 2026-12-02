using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using SalesTax.Mcp;
using SalesTax.Models;

using ModelContextProtocol.Server;

using Xunit;

namespace WASalesTax.Tests;

public class McpToolsTests
{
    [Fact]
    public async Task LookupTaxRate_CancellationTokenCanceled_ThrowsOperationCanceled()
    {
        var store = new TaxDataSnapshotStore();
        var tools = new SalesTaxMcpTools(store, new AppSettings());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tools.LookupTaxRate(
                "6500 Linderson Way",
                "Olympia",
                "98501",
                cancellation.Token));
    }

    [Fact]
    public void TaxRate_SourceAndReflectionJson_AreEquivalent()
    {
        var rate = new TaxRate(
            "Olympia",
            42,
            0.065,
            0.019,
            0.0,
            0.084,
            new DateTime(2024, 1, 1),
            new DateTime(2100, 12, 31));

        var reflection = JsonSerializer.SerializeToNode(rate);
        var source = JsonSerializer.SerializeToNode(
            rate,
            SalesTaxJsonContext.Default.TaxRate);

        Assert.True(JsonNode.DeepEquals(reflection, source));
        Assert.Equal("Olympia", source?["Name"]?.GetValue<string>());
        Assert.Equal(42, source?["LocationCode"]?.GetValue<int>());
    }

    [Fact]
    public void ToolDiscovery_AdvertisesNamesDescriptionsAndConstraints()
    {
        var methods = typeof(SalesTaxMcpTools)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Where(method => method.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToArray();

        Assert.Equal(4, methods.Length);
        Assert.Contains(methods, method =>
            method.GetCustomAttribute<McpServerToolAttribute>()?.Name == "lookup_tax_rate"
            && method.GetCustomAttribute<DescriptionAttribute>()?.Description.Contains("No authentication") == true);
        Assert.Contains(methods, method =>
            method.GetCustomAttribute<McpServerToolAttribute>()?.Name == "lookup_legacy_address_rates");
        Assert.Contains(methods, method =>
            method.GetCustomAttribute<McpServerToolAttribute>()?.Name == "get_health_status");
        Assert.Contains(methods, method =>
            method.GetCustomAttribute<McpServerToolAttribute>()?.Name == "get_snapshot_metadata");

        var lookup = methods.Single(method =>
            method.GetCustomAttribute<McpServerToolAttribute>()?.Name == "lookup_tax_rate");
        var lookupParameters = lookup.GetParameters();
        Assert.Contains(lookupParameters, parameter =>
            parameter.Name == "addr"
            && parameter.GetCustomAttribute<RequiredAttribute>() is not null
            && parameter.GetCustomAttribute<MaxLengthAttribute>()?.Length == 200);
        Assert.Contains(lookupParameters, parameter =>
            parameter.Name == "zip"
            && parameter.GetCustomAttribute<RegularExpressionAttribute>()?.Pattern == @"^\d{5}$");

        foreach (var method in methods)
        {
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>();
            Assert.True(attribute?.ReadOnly);
            Assert.False(attribute?.Destructive);
            Assert.True(attribute?.Idempotent);
        }
    }

    [Fact]
    public void GetHealthStatus_ReadinessIsStructuredAndPublic()
    {
        var store = new TaxDataSnapshotStore();
        var tools = new SalesTaxMcpTools(store, new AppSettings());

        var result = tools.GetHealthStatus();

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        Assert.Equal("not_ready", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("/health/live", document.RootElement.GetProperty("live").GetString());
        Assert.Equal("/health/ready", document.RootElement.GetProperty("ready").GetString());
    }

    [Fact]
    public void GetSnapshotMetadata_DescribesPublicNoAuthAndNoRateLimit()
    {
        var store = new TaxDataSnapshotStore();
        var tools = new SalesTaxMcpTools(store, new AppSettings());

        var result = tools.GetSnapshotMetadata();

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        var root = document.RootElement;
        Assert.Equal("not_ready", root.GetProperty("status").GetString());
        Assert.False(root.GetProperty("authentication").GetProperty("required").GetBoolean());
        Assert.Equal("none", root.GetProperty("authentication").GetProperty("type").GetString());
        Assert.False(root.GetProperty("rateLimit").GetProperty("enforced").GetBoolean());
    }

    [Fact]
    public async Task LookupTaxRate_RejectsBlankAddressBeforeUpstreamCall()
    {
        var store = CreateReadyStore();
        var tools = new SalesTaxMcpTools(store, new AppSettings());

        var result = await tools.LookupTaxRate("   ", cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        Assert.Equal("invalid_input", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task LookupTaxRate_RejectsInvalidZipBeforeUpstreamCall()
    {
        var store = CreateReadyStore();
        var tools = new SalesTaxMcpTools(store, new AppSettings());

        var result = await tools.LookupTaxRate("6500 Linderson Way", "Olympia", "985", TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        Assert.Equal("invalid_input", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task LookupLegacyAddressRates_ReturnsSafeDisabledResult()
    {
        var store = CreateReadyStore();
        var settings = new AppSettings { EnableLegacy = false };
        var tools = new SalesTaxMcpTools(store, settings);

        var result = await tools.LookupLegacyAddressRates("text", "6500 Linderson Way", "Olympia", "98501", TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        Assert.Equal("legacy_disabled", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task LookupLegacyAddressRates_ReturnsStructuredCompatibilityResponse()
    {
        var store = CreateReadyStore();
        var settings = new AppSettings { EnableLegacy = true };
        var tools = new SalesTaxMcpTools(store, settings);

        var result = await tools.LookupLegacyAddressRates("text", "6500 Linderson Way", "Olympia", "98501", TestContext.Current.CancellationToken);

        Assert.False(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        var root = document.RootElement;
        Assert.Equal("/AddressRates.aspx", root.GetProperty("endpoint").GetString());
        Assert.True(root.GetProperty("deprecated").GetBoolean());
        Assert.Equal("/GetTaxRate", root.GetProperty("replacement").GetString());
        Assert.True(root.TryGetProperty("body", out _));
    }

    [Fact]
    public async Task LookupTaxRate_ReadinessFailureIsSafeToolError()
    {
        var store = new TaxDataSnapshotStore();
        var tools = new SalesTaxMcpTools(store, new AppSettings());

        var result = await tools.LookupTaxRate("6500 Linderson Way", "Olympia", "98501", TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        using var document = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText());
        Assert.Equal("not_ready", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }

    private static TaxDataSnapshotStore CreateReadyStore()
    {
        var store = new TaxDataSnapshotStore();
        var rate = new TaxRate("Test", 42, 0.065, 0.019, 0, 0.084,
            new DateTime(2024, 1, 1), new DateTime(2100, 12, 31));
        var snapshot = new TaxDataSnapshot(
            new Dictionary<int, TaxRate> { [42] = rate }.ToFrozenDictionary(),
            new[] { new ShortZip("98501", 42) }.ToFrozenSet(),
            new[] { new AddressRange(1, 9999, 'E', "MAIN", "98501", "", "Q1", 42, 'N', "", "") }.ToFrozenSet(),
            true,
            new TaxSnapshotMetadata(
                "Q12026",
                "2026-01-01",
                null,
                null,
                null,
                DateTimeOffset.UtcNow,
                new Dictionary<string, string> { ["test"] = new string('0', 64) },
                1024));

        Assert.True(store.TryActivate(snapshot));
        return store;
    }
}
