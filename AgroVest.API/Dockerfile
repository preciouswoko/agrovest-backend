# ─── AgroVest API — Production Dockerfile ───────────────────────────────────
# Multi-stage build: SDK for compile, runtime-only for final image

FROM mcr.microsoft.com/dotnet/aspnet:9.0-alpine AS base
WORKDIR /app
EXPOSE 8080
# Install curl for healthcheck
RUN apk add --no-cache curl

FROM mcr.microsoft.com/dotnet/sdk:9.0-alpine AS build
WORKDIR /src

# Copy solution and project files first (layer cache for restore)
COPY AgroVest.Core/AgroVest.Core.csproj               AgroVest.Core/
COPY AgroVest.Infrastructure/AgroVest.Infrastructure.csproj AgroVest.Infrastructure/
COPY AgroVest.API/AgroVest.API.csproj                 AgroVest.API/

RUN dotnet restore AgroVest.API/AgroVest.API.csproj \
    --runtime linux-musl-x64

# Copy all source
COPY AgroVest.Core/        AgroVest.Core/
COPY AgroVest.Infrastructure/ AgroVest.Infrastructure/
COPY AgroVest.API/         AgroVest.API/

WORKDIR /src/AgroVest.API
RUN dotnet publish AgroVest.API.csproj \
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

# Non-root user for security
RUN addgroup -S agrovest && adduser -S agrovest -G agrovest
RUN mkdir -p /app/logs && chown agrovest:agrovest /app/logs
USER agrovest

HEALTHCHECK --interval=30s --timeout=10s --start-period=60s --retries=3 \
  CMD curl -sf http://localhost:8080/health || exit 1

ENTRYPOINT ["dotnet", "AgroVest.API.dll"]
