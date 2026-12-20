# AGENTS.md

## Repo layout

- `api/`: .NET 10 minimal API (`api/Program.cs`, `api/ReelshelfApiConfiguration.cs`).
- `frontend/`: Bun workspace Vite app — React 19 + TanStack Router (`frontend/src/routes/`), plus `@effect/ui` for the Discord Activity (`frontend/src/components/Activity/`, typechecked separately via `frontend/tsconfig.activity.json`).
- `migrations/`: Standalone .NET 10 Evolve migration runner (`migrations/db/migrations/`); the API never migrates on startup.
- `workers/Reelshelf.Worker/`: Standalone .NET 10 AV1 transcode worker (`tests/Reelshelf.Worker.Test/`).
- `tools/Reelshelf.StorageCheck/`: Operator storage preflight CLI (`tests/Reelshelf.Test/StorageCheck/`).
- `desktop/`: Rust Cargo workspace (`core`, `api`, `app` Windows uploader, `monitor` macOS app).
- Private ADRs and runbooks live in `../reelshelf-docs` (`PlusCosmic/reelshelf-docs`).

## Commands

- Install dependencies: `bun install` (root pins `bun` in `package.json`).
- Frontend full check: `bun run check` (`build -> typecheck -> lint -> test -> format:check`).
- API build & tests: `bun run build:api` and `dotnet test Reelshelf.sln --disable-build-servers -maxcpucount:1`.
- Regenerate API client after API contract changes: `bun run generate:api-client` (verify with `bun run check:api-client-drift`).
- Migrations: `DatabaseConnectionString="..." bun run migrate` (first-time production adoption only: `bun run migrate:adopt-existing`).
- Desktop (Rust): `cd desktop && cargo fmt --check && cargo clippy --all-targets -- -D warnings && cargo test`.
- iOS: `mobile/ios/scripts/check.sh` (generated-file drift, package tests, and the app's tests on a simulator). CI runs the simulator tests only on `main`, so run this before pushing a change under `mobile/ios`.
- Live dev: prefer `~/dev/infrastructure/services/clips-dev.yml` over manually starting the API and frontend.

## Rules automated checks cannot catch

- **Generated files**: never hand-edit `frontend/src/api-client/` or `frontend/src/routeTree.gen.ts`; regenerate them.
- **Zero-downtime deploys**: prod runs old and new API containers side by side during rollout. Migrations must remain backward-compatible with the currently running image, never edit an already-applied migration (Evolve checksums fail), and background workers must claim work atomically.
- **Public repository hygiene**: never commit mentions of the operator's personal circumstances (location, legal/business status, finances). Explain choices by engineering reasons. ADRs and design docs describe what is being built and how it works, with at most a short "Considered" section — no speculative future-ideas lists.
- **Privacy policy & terms**: `frontend/src/copy/privacy.tsx` and `terms.tsx` stay at the category level (kinds of data, purposes, retention); update them and their "last updated" date only when a change alters those promises.
- **PRs and Windlass**: `main` is protected (PRs only, CI green). End every PR body with a fenced `windlass` block declaring `category` (`docs_only`, `test_only`, `bugfix`, `feature`, `flagged_feature`, `refactor`), plus `issue` or `flag` when applicable. Never introduce test skips or lint/type suppressions.

## Domain & copy guides

- Domain vocabulary and naming distinctions: [`CONTEXT.md`](CONTEXT.md).
- UI copy voice and house style: [`frontend/src/copy/README.md`](frontend/src/copy/README.md).
