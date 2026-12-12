# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, from project files only, so the layer is cached until dependencies change.
COPY global.json Directory.Build.props ./
COPY src/Ecosys.Finance.Domain/Ecosys.Finance.Domain.csproj src/Ecosys.Finance.Domain/
COPY src/Ecosys.Finance.Infrastructure/Ecosys.Finance.Infrastructure.csproj src/Ecosys.Finance.Infrastructure/
COPY src/Ecosys.Finance.Api/Ecosys.Finance.Api.csproj src/Ecosys.Finance.Api/
RUN dotnet restore src/Ecosys.Finance.Api/Ecosys.Finance.Api.csproj

COPY src/ src/
RUN dotnet publish src/Ecosys.Finance.Api/Ecosys.Finance.Api.csproj -c Release -o /app --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Ecosys.Finance.Api.dll"]
