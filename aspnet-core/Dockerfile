# BankApiAbp — API ve DbMigrator imajları (tek Dockerfile, iki hedef)
#   docker build --target api      -t bankapiabp-api      aspnet-core
#   docker build --target migrator -t bankapiabp-migrator aspnet-core
# Normalde bunlara gerek yok: kök dizinde `docker compose up --build` yeterli.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1
RUN apt-get update \
    && apt-get install -y --no-install-recommends nodejs npm \
    && rm -rf /var/lib/apt/lists/*
# wwwroot/libs (giriş sayfası tema dosyaları) için ABP CLI.
# 8.3.4 sürümü net8 hedefler; roll-forward ile .NET 10 runtime üzerinde çalışır.
RUN dotnet tool install --tool-path /tools Volo.Abp.Cli --version 8.3.4
ENV PATH="/tools:${PATH}"

WORKDIR /src
COPY common.props NuGet.Config ./
COPY src/ src/

RUN dotnet restore src/BankApiAbp.HttpApi.Host/BankApiAbp.HttpApi.Host.csproj \
    && dotnet restore src/BankApiAbp.DbMigrator/BankApiAbp.DbMigrator.csproj

WORKDIR /src/src/BankApiAbp.HttpApi.Host
RUN DOTNET_ROLL_FORWARD=Major abp install-libs

RUN dotnet publish /src/src/BankApiAbp.HttpApi.Host/BankApiAbp.HttpApi.Host.csproj \
        -c Release -o /out/api --no-restore /p:UseAppHost=false \
    && dotnet publish /src/src/BankApiAbp.DbMigrator/BankApiAbp.DbMigrator.csproj \
        -c Release -o /out/migrator --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS migrator
WORKDIR /app
COPY --from=build --chown=$APP_UID /out/migrator ./
USER $APP_UID
ENTRYPOINT ["dotnet", "BankApiAbp.DbMigrator.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=build --chown=$APP_UID /out/api ./
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "BankApiAbp.HttpApi.Host.dll"]
