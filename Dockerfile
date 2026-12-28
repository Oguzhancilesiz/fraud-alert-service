# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first: this layer is rebuilt only when a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/FraudAlert.Domain/*.csproj src/FraudAlert.Domain/packages.lock.json src/FraudAlert.Domain/
COPY src/FraudAlert.Infrastructure/*.csproj src/FraudAlert.Infrastructure/packages.lock.json src/FraudAlert.Infrastructure/
COPY src/FraudAlert.Api/*.csproj src/FraudAlert.Api/packages.lock.json src/FraudAlert.Api/
RUN dotnet restore src/FraudAlert.Api --locked-mode

COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/FraudAlert.Api -c Release -o /app --no-restore -p:UseAppHost=false

# "chiseled": no shell, no package manager, runs as a non-root user. "extra" adds time zones and ICU.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "FraudAlert.Api.dll"]
