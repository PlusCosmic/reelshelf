# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Copy project files for restore (leverages Docker layer caching)
COPY ["api/Reelshelf.csproj", "api/"]
RUN dotnet restore "api/Reelshelf.csproj"
# Copy all source code
COPY ["api/", "api/"]
# Build
ARG BUILD_CONFIGURATION=Release
WORKDIR "/src/api"
RUN dotnet build "Reelshelf.csproj" -c "$BUILD_CONFIGURATION" -o /app/build --no-restore

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "Reelshelf.csproj" -c "$BUILD_CONFIGURATION" -o /app/publish --no-restore /p:UseAppHost=false

FROM base AS final
USER root
RUN apt-get update && \
    apt-get install -y --no-install-recommends ffmpeg && \
    apt-get clean && \
    rm -rf /var/lib/apt/lists/*
USER $APP_UID
WORKDIR /app
COPY --link --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Reelshelf.dll"]
