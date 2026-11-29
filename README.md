# MuscleCuties Engineering

iOS fitness, nutrition and cycle-tracking application built with .NET MAUI and an ASP.NET Core API. This is the development repository; it includes application code, infrastructure, deployment tooling and tests.

**Snapshot:** `d3b17d56bc6d6f5330f501b39818b6087517740a`, branch `fix/backend-preflight-diagnosis`, selected on 2026-11-28. This is a feature-branch revision, not a claim about GitHub main. Uncommitted changes in the source checkout are excluded.

## Architecture and specification

- `src/MuscleCuties.Core` contains domain models and deterministic rules; `UseCases` orchestrates workflows through ports.
- `Contracts` carries shared API DTOs. `Infrastructure.PostgreSql` implements persistence; `Infrastructure` contains mobile-side services; `UI` is the iOS MAUI client.
- `services/MuscleCuties.Server` hosts the API; the maintenance projects run database operations separately. `infra/cloudformation` describes AWS resources, and `services/postgresql` contains database operator materials.
- Planning requires workout inputs and withholds unsafe strength sessions with reasons. Plan replacement is explicit; cycle estimates alone do not change training dose. HealthKit access is read-only and limited to selected metrics.
- `tests/` includes domain, mobile contract, server, integration and deployment suites. Some integration tests require PostgreSQL.

## Development

The repository targets .NET 10; `global.json` declares the SDK baseline. iOS builds require macOS, Xcode and the MAUI workload. Restore and build with `dotnet restore MuscleCuties.sln` and `dotnet build MuscleCuties.sln -c Release`; run relevant test projects with `dotnet test <project> -c Release`. Supply local configuration separately. Signing material and credentials are not included in this snapshot.

## Known issues and unfinished work

Status as recorded on 2026-11-28; these are not claims that every issue was reproduced for this snapshot:

- The observability stack's default database identifier still points to the retained source database, so its alarms and event subscription may monitor the wrong instance after the private-subnet cutover.
- The deployed API was recorded as connecting with the database master login rather than a least-privilege application login; migrating that login remains an owner decision.
- Independent architecture and security review verdicts were unavailable for the database-isolation change. A live CI run of the updated deployment workflows and the maintenance monitor/probe ordering also remained unverified.
- The source checkout contains four uncommitted changes excluded from this snapshot, including a workflow clarification and deployment tests. Review those separately before incorporating them.

These notes describe the recorded state, not a release or test-pass certification.
