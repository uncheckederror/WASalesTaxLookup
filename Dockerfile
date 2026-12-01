# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore WASalesTax.sln \
 && dotnet publish SalesTax/SalesTax.csproj -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
RUN apt-get update \
 && apt-get install -y --no-install-recommends curl \
 && rm -rf /var/lib/apt/lists/* \
 && addgroup --system salestax \
 && adduser --system --ingroup salestax --home /app salestax \
 && mkdir -p /app/cache \
 && chown -R salestax:salestax /app
ENV ASPNETCORE_URLS=http://0.0.0.0:5000 \
    ASPNETCORE_ENVIRONMENT=Production \
    Ingest__CacheDirectory=/app/cache \
    Ingest__RefreshIntervalHours=24 \
    Ingest__UsePreIngestedArchives=true
EXPOSE 5000
USER salestax
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=5 \
    CMD curl -fsS http://127.0.0.1:5000/health/ready >/dev/null || exit 1
ENTRYPOINT ["dotnet", "SalesTax.dll"]
