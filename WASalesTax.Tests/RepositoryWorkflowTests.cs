using System;
using System.IO;
using Xunit;

namespace WASalesTax.Tests;

public class RepositoryWorkflowTests
{
    [Fact]
    public void RepositoryWorkflowArtifactsExist()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        Assert.True(File.Exists(Path.Combine(root!, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(root!, "global.json")));
        Assert.True(File.Exists(Path.Combine(root!, "Makefile")));
        Assert.True(File.Exists(Path.Combine(root!, "scripts", "validate.ps1")));
        Assert.True(File.Exists(Path.Combine(root!, "scripts", "validate.sh")));
        Assert.True(File.Exists(Path.Combine(root!, "docs", "VALIDATION.md")));
        Assert.True(File.Exists(Path.Combine(root!, "docs", "FIXTURES.md")));
        Assert.True(File.Exists(Path.Combine(root!, "docs", "EDIT_BOUNDARIES.md")));
        Assert.True(File.Exists(Path.Combine(root!, ".github", "copilot-instructions.md")));
    }

    [Fact]
    public void CanonicalWorkflowRunsOrderedValidation()
    {
        var root = FindRepositoryRoot();
        Assert.NotNull(root);

        var shell = File.ReadAllText(Path.Combine(root!, "scripts", "validate.sh"));
        Assert.Contains("dotnet restore WASalesTax.sln", shell);
        Assert.Contains("dotnet build WASalesTax.sln -c Release --no-restore", shell);
        Assert.Contains("Category!=Live", shell);
        Assert.Contains("Category=Live", shell);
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
