# Build Stage
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Build.props .
COPY Profitics.sln .
COPY src/Profitics.Domain/Profitics.Domain.csproj src/Profitics.Domain/
COPY src/Profitics.Application/Profitics.Application.csproj src/Profitics.Application/
COPY src/Profitics.Infrastructure/Profitics.Infrastructure.csproj src/Profitics.Infrastructure/
COPY src/Profitics.Web/Profitics.Web.csproj src/Profitics.Web/
COPY tests/Profitics.UnitTests/Profitics.UnitTests.csproj tests/Profitics.UnitTests/
COPY tests/Profitics.IntegrationTests/Profitics.IntegrationTests.csproj tests/Profitics.IntegrationTests/

RUN dotnet restore src/Profitics.Web/Profitics.Web.csproj

COPY src/ src/
RUN dotnet publish src/Profitics.Web/Profitics.Web.csproj -c Release -o /app/publish --no-restore

# Runtime Stage
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Development
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Profitics.Web.dll"]
