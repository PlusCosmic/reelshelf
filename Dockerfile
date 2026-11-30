# syntax=docker/dockerfile:1

# Stage 1: Build Frontend
FROM oven/bun:1.3.13 AS frontend-build
WORKDIR /build

# Copy only workspace manifests first so frontend source edits don't invalidate bun install.
COPY package.json bun.lock bunfig.toml ./
COPY frontend/package.json ./frontend/
RUN --mount=type=cache,id=bun,target=/root/.bun/install/cache \
    bun install --frozen-lockfile

COPY frontend/ ./frontend/
RUN bun run --cwd frontend build

# Stage 2: Build .NET
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS dotnet-build
WORKDIR /src

# Restore before copying source; packages stay in this layer (not a cache mount) so GHA remote
# layer caches remain self-contained for `dotnet publish --no-restore` on fresh runners.
COPY ["api/Reelshelf.csproj", "api/"]
RUN dotnet restore "api/Reelshelf.csproj"

COPY ["api/", "api/"]

ARG BUILD_CONFIGURATION=Release
WORKDIR "/src/api"
RUN dotnet publish "Reelshelf.csproj" -c "$BUILD_CONFIGURATION" -o /app/publish --no-restore /p:UseAppHost=false

# Stage 3: Final Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
USER root
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/*
USER $APP_UID
WORKDIR /app

COPY --link --from=dotnet-build /app/publish .
COPY --link --from=frontend-build /build/frontend/dist ./wwwroot

EXPOSE 8080
ENTRYPOINT ["dotnet", "Reelshelf.dll"]
