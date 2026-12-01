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
        Assert.Contains("User=salestax", unit);
        Assert.Contains("ProtectSystem=full", unit);
        Assert.Contains("ProtectHome=true", unit);
        Assert.Contains("PrivateTmp=true", unit);
        Assert.Contains("NoNewPrivileges=true", unit);
        Assert.Contains("ReadWritePaths=/var/cache/salestax /var/www/SalesTax", unit);
    }

    [Fact]
    public void ProxyConfigurationsIncludeTlsHeadersAndTimeouts()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        var nginx = File.ReadAllText(Path.Combine(root!, "deploy", "nginx", "salestax.conf"));
        Assert.Contains("listen 443 ssl", nginx);
        Assert.Contains("X-Forwarded-Proto", nginx);
        Assert.Contains("proxy_read_timeout 60s", nginx);
        Assert.Contains("X-Content-Type-Options", nginx);
        Assert.Contains("limit_req_zone", nginx);

        var caddy = File.ReadAllText(Path.Combine(root!, "deploy", "caddy", "Caddyfile"));
        Assert.Contains("reverse_proxy 127.0.0.1:5000", caddy);
        Assert.Contains("X-Forwarded-Proto", caddy);
        Assert.Contains("response_header_timeout 60s", caddy);
        Assert.Contains("X-Content-Type-Options", caddy);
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
