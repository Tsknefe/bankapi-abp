# syntax=docker/dockerfile:1
#
# BankApiAbp — API ve DbMigrator imajları (tek Dockerfile, iki hedef).
# Normalde doğrudan kullanılmaz: kök dizinde `docker compose up -d --build` yeterli.
#
# İndirme miktarını azaltmak için:
#  - İstemci kütüphaneleri küçük bir Node imajında, ABP CLI olmadan kurulur (scripts/install-libs.mjs).
#  - Önce yalnızca .csproj dosyaları kopyalanıp restore edilir; kod değişince paketler tekrar inmez.
#  - NuGet ve npm önbellekleri BuildKit cache mount ile derlemeler arasında korunur.
#  - Çalışma imajı "chiseled" (kabuksuz, paket yöneticisiz, root olmayan) .NET imajıdır.

# ---------- istemci kütüphaneleri (giriş sayfası) ----------
FROM node:22-alpine AS libs
WORKDIR /web
COPY src/BankApiAbp.HttpApi.Host/package.json src/BankApiAbp.HttpApi.Host/package-lock.json src/BankApiAbp.HttpApi.Host/abp.resourcemapping.js ./
COPY scripts/install-libs.mjs /scripts/install-libs.mjs
RUN --mount=type=cache,id=bankapiabp-npm,target=/root/.npm \
    npm ci --no-audit --no-fund \
    && node /scripts/install-libs.mjs

# ---------- derleme ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1
WORKDIR /src

COPY common.props NuGet.Config ./
COPY src/BankApiAbp.Domain.Shared/BankApiAbp.Domain.Shared.csproj src/BankApiAbp.Domain.Shared/
COPY src/BankApiAbp.Domain/BankApiAbp.Domain.csproj src/BankApiAbp.Domain/
COPY src/BankApiAbp.Application.Contracts/BankApiAbp.Application.Contracts.csproj src/BankApiAbp.Application.Contracts/
COPY src/BankApiAbp.Application/BankApiAbp.Application.csproj src/BankApiAbp.Application/
COPY src/BankApiAbp.EntityFrameworkCore/BankApiAbp.EntityFrameworkCore.csproj src/BankApiAbp.EntityFrameworkCore/
COPY src/BankApiAbp.HttpApi/BankApiAbp.HttpApi.csproj src/BankApiAbp.HttpApi/
COPY src/BankApiAbp.HttpApi.Host/BankApiAbp.HttpApi.Host.csproj src/BankApiAbp.HttpApi.Host/
COPY src/BankApiAbp.DbMigrator/BankApiAbp.DbMigrator.csproj src/BankApiAbp.DbMigrator/

RUN --mount=type=cache,id=bankapiabp-nuget,target=/root/.nuget/packages \
    dotnet restore src/BankApiAbp.HttpApi.Host/BankApiAbp.HttpApi.Host.csproj \
    && dotnet restore src/BankApiAbp.DbMigrator/BankApiAbp.DbMigrator.csproj

COPY src/ src/
COPY --from=libs /web/wwwroot/libs src/BankApiAbp.HttpApi.Host/wwwroot/libs

RUN --mount=type=cache,id=bankapiabp-nuget,target=/root/.nuget/packages \
    dotnet publish src/BankApiAbp.HttpApi.Host/BankApiAbp.HttpApi.Host.csproj \
        -c Release -o /out/api --no-restore /p:UseAppHost=false \
    && dotnet publish src/BankApiAbp.DbMigrator/BankApiAbp.DbMigrator.csproj \
        -c Release -o /out/migrator --no-restore /p:UseAppHost=false

# ---------- çalışma imajları ----------
# "-extra": ICU ve saat dilimi verisi içerir (Türkçe kültür ve tarih biçimleri için gerekli).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS migrator
WORKDIR /app
# 1654 = imajdaki "app" kullanıcısı (APP_UID). Uygulama Logs/ klasörüne yazabilsin diye.
COPY --from=build --chown=1654:1654 /out/migrator ./
ENTRYPOINT ["dotnet", "BankApiAbp.DbMigrator.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS api
WORKDIR /app
COPY --from=build --chown=1654:1654 /out/api ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "BankApiAbp.HttpApi.Host.dll"]
