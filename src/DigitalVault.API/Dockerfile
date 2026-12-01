# Build context is the repository root (see docker-compose.yml).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore layer: only manifests, so it is cached until a csproj changes.
COPY global.json Directory.Build.props DigitalVault.sln ./
COPY src/DigitalVault.API/DigitalVault.API.csproj src/DigitalVault.API/
COPY src/DigitalVault.BLL/DigitalVault.BLL.csproj src/DigitalVault.BLL/
COPY src/DigitalVault.DAL/DigitalVault.DAL.csproj src/DigitalVault.DAL/
COPY tests/DigitalVault.Tests/DigitalVault.Tests.csproj tests/DigitalVault.Tests/
RUN dotnet restore src/DigitalVault.API/DigitalVault.API.csproj

COPY src/ src/
RUN dotnet publish src/DigitalVault.API/DigitalVault.API.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "DigitalVault.API.dll"]
