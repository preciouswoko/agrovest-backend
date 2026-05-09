# ─── AgroVest Workers — Production Dockerfile ───────────────────────────────

FROM mcr.microsoft.com/dotnet/aspnet:9.0-alpine AS base
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:9.0-alpine AS build
WORKDIR /src

COPY AgroVest.Core/AgroVest.Core.csproj               AgroVest.Core/
COPY AgroVest.Infrastructure/AgroVest.Infrastructure.csproj AgroVest.Infrastructure/
COPY AgroVest.Workers/AgroVest.Workers.csproj          AgroVest.Workers/

RUN dotnet restore AgroVest.Workers/AgroVest.Workers.csproj \
    --runtime linux-musl-x64

COPY AgroVest.Core/        AgroVest.Core/
COPY AgroVest.Infrastructure/ AgroVest.Infrastructure/
COPY AgroVest.Workers/     AgroVest.Workers/

WORKDIR /src/AgroVest.Workers
RUN dotnet publish AgroVest.Workers.csproj \
    -c Release \
    -r linux-musl-x64 \
    --self-contained false \
    -o /app/publish \
    /p:UseAppHost=false \
    /p:DebugType=None \
    /p:DebugSymbols=false

FROM base AS final
WORKDIR /app
COPY --from=build /app/publish .

RUN addgroup -S agrovest && adduser -S agrovest -G agrovest
RUN mkdir -p /app/logs && chown agrovest:agrovest /app/logs
USER agrovest

ENTRYPOINT ["dotnet", "AgroVest.Workers.dll"]
