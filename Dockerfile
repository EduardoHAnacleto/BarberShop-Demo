# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081


# The SDK stage always runs on the build machine's own architecture
# (BUILDPLATFORM) and cross-compiles for the requested one (TARGETARCH), so a
# linux/arm64 image — e.g. for AWS Graviton (t4g) — builds at native speed on
# an amd64 machine or CI runner, without emulating dotnet under QEMU.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
ARG TARGETARCH
WORKDIR /src

COPY ["BarberShop.API/BarberShop.API.csproj",                     "BarberShop.API/"]
COPY ["BarberShop.Application/BarberShop.Application.csproj",     "BarberShop.Application/"]
COPY ["BarberShop.Domain/BarberShop.Domain.csproj",               "BarberShop.Domain/"]
COPY ["BarberShop.Infrastructure/BarberShop.Infrastructure.csproj","BarberShop.Infrastructure/"]

RUN dotnet restore "BarberShop.API/BarberShop.API.csproj" -a $TARGETARCH
COPY . .
WORKDIR "/src/BarberShop.API"
RUN dotnet publish "./BarberShop.API.csproj" -c $BUILD_CONFIGURATION -a $TARGETARCH --no-restore \
    -o /app/publish /p:UseAppHost=false


FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "BarberShop.API.dll"]
