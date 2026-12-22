ARG APP_VERSION=0.1.0-dev

# ── Stage 1: Build frontend ───────────────────────────────────────────────────
FROM node:26-alpine AS frontend-build
ARG APP_VERSION
WORKDIR /app/frontend
COPY src/frontend/package*.json ./
RUN npm ci
COPY src/frontend/ ./
RUN VITE_APP_VERSION="$APP_VERSION" npm run build

# ── Stage 2: Build backend ────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS backend-build
WORKDIR /app
COPY src/backend/ ./
RUN dotnet publish FL.LigArchivar.Api/FL.LigArchivar.Api.csproj \
    -c Release -o /app/publish

# ── Stage 3: Camera RAW converter ─────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS raw-converter-build
WORKDIR /build
RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates curl g++ libjpeg-dev libjxl-dev libraw-dev make patch unzip zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*
COPY tools/adobe-dng/ ./
RUN sh build.sh

# ── Stage 4: Runtime ─────────────────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:11.0
ARG APP_VERSION
LABEL org.opencontainers.image.version="$APP_VERSION"
WORKDIR /app

# Install curl for health checks, gosu for user switching and ffprobe for video overviews.
RUN apt-get update && apt-get install -y --no-install-recommends curl gosu ffmpeg libjpeg-turbo8 libjxl0.11 libraw23t64 \
    && rm -rf /var/lib/apt/lists/*
COPY --from=raw-converter-build /build/ligarchivar-dng /usr/local/bin/
COPY --from=raw-converter-build /build/dng_sdk_1_7_1/LICENSE.txt /usr/local/share/doc/ligarchivar-dng/LICENSE.txt
RUN install -d -m 0700 /audit

COPY --from=backend-build /app/publish ./
# Copy frontend build output into wwwroot so ASP.NET serves it as static files
COPY --from=frontend-build /app/frontend/dist ./wwwroot

ENV ASPNETCORE_ENVIRONMENT=Production
ENV AUDIT_DIRECTORY=/audit

# Entrypoint script: honour PUID/PGID environment variables so that the
# process runs as the same user/group that owns the mounted archive files.
COPY entrypoint.sh /entrypoint.sh
RUN chmod +x /entrypoint.sh

EXPOSE 8080

HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD curl -f http://localhost:8080/health || exit 1

ENTRYPOINT ["/entrypoint.sh"]
