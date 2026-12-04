# Reelshelf Migrations

Standalone Evolve migration runner (`db/migrations/V16__*.sql` onward; `V1`–`V15` came from the legacy combined backend). Run explicitly before starting new API versions; the API never migrates on startup.

## Commands

```sh
DatabaseConnectionString="Host=...;Database=...;Username=...;Password=..." dotnet run --project migrations
```

First-time production adoption of a pre-existing database already matching `V16` (records `V16` in `changelog` without running the baseline SQL):

```sh
DatabaseConnectionString="Host=...;Database=...;Username=...;Password=..." dotnet run --project migrations -- --adopt-existing
```
