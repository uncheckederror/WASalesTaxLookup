using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace WASalesTax.Tests;

public class DocumentationTests
{
    [Fact]
    public void Documentation_UsesCurrentNet11Claims()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        var files = new[]
        {
            "README.md",
            "llms.txt",
            "Directory.Build.props",
            "docs/SELF_HOSTING.md",
            "docs/VALIDATION.md",
            "docs/ARCHITECTURE.md",
            "docs/RUNBOOK.md",
            "docs/AGENT_EXAMPLES.md",
            "docs/index.html",
            ".github/copilot-instructions.md"
        };
        var content = string.Join(
            "\n",
            files.Select(file => File.ReadAllText(Path.Combine(root!, file))));

        Assert.DoesNotContain(".NET 9", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(".NET 10", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("net9.0", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("net10.0", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/PreciseRate", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("redeploying", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("project template", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("starter template", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex("/AddressRates(?!\\.aspx)", RegexOptions.IgnoreCase), content);

        var readme = File.ReadAllText(Path.Combine(root!, "README.md"));
        Assert.Contains(".NET 11", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Runtime Async V2", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("runtime-async=on", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MCP", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OpenTelemetry", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/AddressRates.aspx", readme, StringComparison.OrdinalIgnoreCase);

        var validation = File.ReadAllText(Path.Combine(root!, "docs", "VALIDATION.md"));
        Assert.Contains("Category!=Live", validation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Category=Live", validation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("package --vulnerable", validation, StringComparison.OrdinalIgnoreCase);

        var llms = File.ReadAllText(Path.Combine(root!, "llms.txt"));
        Assert.Contains("/health/live", llms, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/health/ready", llms, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/GetTaxRate", llms, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/AddressRates.aspx", llms, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Documentation_LocalMarkdownLinksResolve()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        var markdownFiles = Directory
            .EnumerateFiles(Path.Combine(root!, "docs"), "*.md")
            .Concat(new[] { Path.Combine(root!, "README.md") });

        foreach (var markdownFile in markdownFiles)
        {
            var content = File.ReadAllText(markdownFile);
            foreach (Match match in Regex.Matches(
                         content,
                         @"\[[^\]]+\]\(([^)#]+)(?:#[^)]+)?\)",
                         RegexOptions.IgnoreCase))
            {
                var target = match.Groups[1].Value.Trim();
                if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var resolved = Path.GetFullPath(
                    Path.Combine(Path.GetDirectoryName(markdownFile)!, target));
                Assert.True(
                    File.Exists(resolved) || Directory.Exists(resolved),
                    $"Broken local Markdown link in {Path.GetRelativePath(root!, markdownFile)}: {target}");
            }
        }
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory!.FullName, "WASalesTax.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        return null;
    }
}
