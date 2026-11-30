# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["migrations/Reelshelf.Migrations.csproj", "migrations/"]
RUN dotnet restore "migrations/Reelshelf.Migrations.csproj"

COPY ["migrations/", "migrations/"]

ARG BUILD_CONFIGURATION=Release
WORKDIR "/src/migrations"
RUN dotnet publish "Reelshelf.Migrations.csproj" -c "$BUILD_CONFIGURATION" -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app

COPY --link --from=build /app/publish .

ENTRYPOINT ["dotnet", "Reelshelf.Migrations.dll"]
