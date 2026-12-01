#!/usr/bin/env sh
set -eu

NO_LIVE="${1:-false}"

dotnet restore WASalesTax.sln
dotnet build WASalesTax.sln -c Release --no-restore
dotnet test WASalesTax.Tests/WASalesTax.Tests.csproj -c Release --no-build --filter "Category!=Live"

if [ "$NO_LIVE" != "true" ]; then
    dotnet test WASalesTax.Tests/WASalesTax.Tests.csproj -c Release --no-build --filter "Category=Live"
fi
