# Real database tests: findings

## Local SQL Server

- Machine: Apple Silicon (arm64) Mac, Podman 5.x machine (applehv, rootful, Rosetta enabled, about 3.5 GB memory), reached through the Docker socket link. SQL Server images are x64 only, so they run under Rosetta.
- Tooling: Testcontainers.MsSql 4.17.0, Microsoft.Data.SqlClient, .NET 11 SDK; a throwaway console app started the container, opened a connection and ran `SELECT @@VERSION`.

| Image | Outcome | Start-up | Version |
| --- | --- | --- | --- |
| `mcr.microsoft.com/mssql/server:2025-latest` | Failed: the container exited with code 133 within about 2 seconds | not applicable | not applicable |
| `mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04` (pinned tag, re-checked) | Failed in the same way | not applicable | not applicable |
| `mcr.microsoft.com/mssql/server:2022-latest` | Worked | about 14 s (about 25 s including the first image start and dispose) | 16.0.4315.2 (RTM-CU27-GDR), Developer Edition, Ubuntu 22.04 |
| `mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04` (pinned tag) | Worked | about 18 s | 16.0.4295.3 (RTM-CU27), Developer Edition, Ubuntu 22.04 |

The error from SQL Server 2025 under Rosetta:

```
assertion failed [x86_avx_state_ptr->xsave_header.xfeatures == kSupportedXFeatureBits]:
(ThreadContextSignals.cpp:414 rt_sigreturn)
```

The process aborts in Rosetta's AVX state handling (signal return), so SQL Server 2025 does not run on this setup. SQL Server 2022 runs, and SQL Server 2025 needs a native x64 host (for example CI on a Linux x64 runner).

## Pinned image tags

Chosen from the registries' tag lists on 2026-12-06 (newest specific tags, not `latest`):

- SQL Server 2025: `mcr.microsoft.com/mssql/server:2025-CU11-ubuntu-24.04` (Microsoft Container Registry; does not run locally under Rosetta)
- SQL Server 2022 (local fallback): `mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04` (Microsoft Container Registry; verified locally). Newer GDR-only security builds exist (`2022-CU27-GDR2-ubuntu-22.04`) but were not tested.
- PostgreSQL 18: `postgres:18.7` (Docker Hub; `18.7-bookworm` is the same release pinned to Debian 12)
