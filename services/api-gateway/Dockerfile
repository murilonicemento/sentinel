FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY --from=repo-root Directory.Packages.props /
COPY --from=repo-root Directory.Build.props /
# Shared technical libraries (ADR-0017), at the path the ProjectReferences resolve to from /src.
COPY --from=repo-root libs /libs
COPY ["ApiGateway.Api/ApiGateway.Api.csproj", "ApiGateway.Api/"]
RUN dotnet restore "ApiGateway.Api/ApiGateway.Api.csproj"
COPY . .
WORKDIR "/src/ApiGateway.Api"
RUN dotnet build "./ApiGateway.Api.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./ApiGateway.Api.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "ApiGateway.Api.dll"]
