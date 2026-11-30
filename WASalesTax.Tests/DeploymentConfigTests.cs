using System;
using System.IO;
using Xunit;

namespace WASalesTax.Tests;

public class DeploymentConfigTests
{
    [Fact]
    public void RepositoryContainsSelfHostingArtifacts()
    {
        var root = FindRepositoryRoot();

        Assert.NotNull(root);
        Assert.True(File.Exists(Path.Combine(root!, "Dockerfile")));
        Assert.True(File.Exists(Path.Combine(root!, "docker-compose.yml")));
        Assert.True(File.Exists(Path.Combine(root!, ".env.example")));
        Assert.True(File.Exists(Path.Combine(root!, "docs", "SELF_HOSTING.md")));
        Assert.True(File.Exists(Path.Combine(root!, "deploy", "nginx", "salestax.conf")));
        Assert.True(File.Exists(Path.Combine(root!, "deploy", "caddy", "Caddyfile")));
        Assert.True(File.Exists(Path.Combine(root!, "scripts", "smoke-check.ps1")));
        Assert.True(File.Exists(Path.Combine(root!, "scripts", "smoke-check.sh")));
        Assert.True(File.Exists(Path.Combine(root!, ".github", "workflows", "release.yml")));
    }

    [Fact]
    public void SystemdUnitUsesRepositoryDllAndLoopback()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        var unit = File.ReadAllText(Path.Combine(root!, "salestax.service"));

        Assert.Contains("WorkingDirectory=/var/www/SalesTax", unit);
        Assert.Contains("ExecStart=/usr/bin/dotnet /var/www/SalesTax/SalesTax.dll", unit);
        Assert.Contains("ASPNETCORE_URLS=http://127.0.0.1:5000", unit);
        Assert.Contains("EnvironmentFile=-/etc/salestax/salestax.env", unit);
    }

    [Fact]
    public void ComposePublishesOnlyLoopbackPort()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        var compose = File.ReadAllText(Path.Combine(root!, "docker-compose.yml"));

        Assert.Contains("127.0.0.1:${SALESTAX_PORT:-5000}:5000", compose);
        Assert.DoesNotContain("- \"${SALESTAX_PORT:-5000}:5000\"", compose);
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "WASalesTax.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        return null;
    }
}
