param(
    [switch]$NoLive
)

$ErrorActionPreference = "Stop"

dotnet restore .\WASalesTax.sln
dotnet build .\WASalesTax.sln -c Release --no-restore
dotnet test .\WASalesTax.Tests\WASalesTax.Tests.csproj -c Release --no-build --filter "Category!=Live"

if (-not $NoLive) {
    dotnet test .\WASalesTax.Tests\WASalesTax.Tests.csproj -c Release --no-build --filter "Category=Live"
}
