FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /
COPY --from=repo-root Directory.Packages.props /
COPY --from=repo-root Directory.Build.props /
# Shared technical libraries (ADR-0017), at the path the ProjectReferences resolve to from /src.
COPY --from=repo-root libs /libs
COPY ["src/Ingestion.Api/Ingestion.Api.csproj", "src/Ingestion.Api/"]
COPY ["src/Ingestion.Application/Ingestion.Application.csproj", "src/Ingestion.Application/"]
COPY ["src/Ingestion.Domain/Ingestion.Domain.csproj", "src/Ingestion.Domain/"]
COPY ["src/Ingestion.Infrastructure.Read/Ingestion.Infrastructure.Read.csproj", "src/Ingestion.Infrastructure.Read/"]
COPY ["src/Ingestion.Infrastructure.Write/Ingestion.Infrastructure.Write.csproj", "src/Ingestion.Infrastructure.Write/"]
COPY ["tests/Ingestion.IntegrationTests/Ingestion.IntegrationTests.csproj", "tests/Ingestion.IntegrationTests/"]
COPY ["tests/Ingestion.UnitTests/Ingestion.UnitTests.csproj", "tests/Ingestion.UnitTests/"]
RUN dotnet restore "src/Ingestion.Api/Ingestion.Api.csproj"
COPY . .
WORKDIR "/src/Ingestion.Api"
RUN dotnet build "./Ingestion.Api.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./Ingestion.Api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Ingestion.Api.dll"]
