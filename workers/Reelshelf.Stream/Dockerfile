# syntax=docker/dockerfile:1
# The on-demand H.264 stream service. Build from the repository root:
#   docker build -f workers/Reelshelf.Stream/Dockerfile -t reelshelf-stream .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["workers/Reelshelf.Stream/Reelshelf.Stream.csproj", "workers/Reelshelf.Stream/"]
RUN dotnet restore "workers/Reelshelf.Stream/Reelshelf.Stream.csproj" -r linux-x64

COPY ["workers/Reelshelf.Stream/", "workers/Reelshelf.Stream/"]
# Self-contained on plain Debian, as the transcode worker is, for the same ffmpeg. Everything is formatted with the
# invariant culture, so it needs no ICU.
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "workers/Reelshelf.Stream/Reelshelf.Stream.csproj" -c "$BUILD_CONFIGURATION" -o /app/publish \
    -r linux-x64 --self-contained --no-restore /p:InvariantGlobalization=true

# Debian 13 (trixie): its ffmpeg 7.1 has libx264, its own AAC encoder and the hls muxer. The build fails if either
# encoder is missing rather than shipping a service that fails its first play.
FROM debian:trixie-slim AS final
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg ca-certificates tzdata \
    && rm -rf /var/lib/apt/lists/* \
    && ffmpeg -hide_banner -encoders > /tmp/encoders \
    && ffmpeg -hide_banner -muxers > /tmp/muxers \
    && grep -E '^ V\S* libx264 ' /tmp/encoders \
    && grep -E '^ A\S* aac ' /tmp/encoders \
    && grep -E '^[[:space:]]+E[[:space:]]+hls[[:space:]]' /tmp/muxers \
    && command -v ffprobe \
    && rm /tmp/encoders /tmp/muxers \
    && groupadd --gid 1654 app \
    && useradd --uid 1654 --gid app --no-create-home --shell /usr/sbin/nologin app \
    && mkdir -p /cache \
    && chown app:app /cache

# An unprivileged user with the same uid as the .NET images' app user. The cache lives under /cache, a volume shared
# by the instances a deploy runs side by side, so the root filesystem can stay read-only.
USER app
ENV Stream__CacheDirectory=/cache \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_EnableDiagnostics=0
EXPOSE 8080
WORKDIR /app
COPY --link --from=build /app/publish .

ENTRYPOINT ["./Reelshelf.Stream"]
