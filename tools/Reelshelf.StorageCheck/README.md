# Storage Preflight (`Reelshelf.StorageCheck`)

Exercises the API's and transcode worker's production storage, export, quarantine, evidence, and CDN purge classes against real S3/R2 buckets and CloudFront before pointing an instance at a new object store.

## Safety guarantees

- Every written key is scoped under fresh random GUID prefixes printed at start, so it can safely run against populated buckets.
- Always aborts its multipart uploads and deletes its test objects in both buckets (including on failure, Ctrl-C, or `SIGTERM`, up to a 3-minute timeout), then re-lists prefixes to verify cleanup (exit code `3` if anything remains).
- Moves ~50 MiB total, creates at most one CloudFront invalidation for its own test paths, ignores unrelated `R2__*` env vars, never accepts secrets via CLI flags, and never prints secrets or presigned signatures.

## Running

Settings resolve in order: environment -> `--env-file` -> CLI flags (`--help` lists all options).

| Setting                                            | Source                                                                |
| -------------------------------------------------- | --------------------------------------------------------------------- |
| `Storage__Region`, `Storage__Bucket`               | `aws/storage`: `terraform output clips_settings`                      |
| `Storage__MediaBaseUrl`                            | `https://media...` hostname                                           |
| `Storage__AccessKeyId`, `Storage__SecretAccessKey` | `aws/storage/secrets.sh` env file or `infisical run`                  |
| `Moderation__EvidenceBucket` (optional)            | Evidence bucket name                                                  |
| `Moderation__CloudFront__DistributionId` (opt.)    | `terraform output distribution_ids` (enables CDN purge test)          |
| `--site-origin`                                    | Browser upload origin (e.g. `https://reelshelf.app`)                  |
| `--media-connect-host`                             | `*.cloudfront.net` domain while DNS still points elsewhere (optional) |

Run against dev first, then prod:

```sh
export Storage__Region=eu-north-1 Storage__Bucket=<bucket> \
  Storage__MediaBaseUrl=https://<media-host> \
  Moderation__EvidenceBucket=<evidence-bucket> Moderation__CloudFront__DistributionId=<dist-id>
dotnet run --project tools/Reelshelf.StorageCheck -- --env-file <key-env-file> \
  --site-origin https://<site-host> --media-connect-host <distribution-domain>
```

Prefix with `infisical run --env=<env> --` when sourcing keys from Infisical.

## Exit codes

- `0`: all executed checks passed and cleanup verified (`NOTE` never fails a run)
- `1`: one or more checks failed
- `2`: usage/config error
- `3`: cleanup could not be verified — delete the printed prefixes manually with an admin credential
- `130`: interrupted
