# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet restore WASalesTax.sln \
 && dotnet publish SalesTax/SalesTax.csproj -c Release -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
RUN mkdir -p /app/cache
ENV ASPNETCORE_URLS=http://0.0.0.0:5000 \
    ASPNETCORE_ENVIRONMENT=Production \
    Ingest__CacheDirectory=/app/cache \
    Ingest__RefreshIntervalHours=24 \
    Ingest__UsePreIngestedArchives=true
EXPOSE 5000
ENTRYPOINT ["dotnet", "SalesTax.dll"]
