# HCS Case Evaluation Portal

Workers' compensation Independent Medical Examination (IME) scheduling
platform, maintained by Gesco.

[![CI](https://github.com/gesco-healthcare-support/hcs-patient-portal/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/gesco-healthcare-support/hcs-patient-portal/actions/workflows/ci.yml)
[![Security Scan](https://github.com/gesco-healthcare-support/hcs-patient-portal/actions/workflows/security.yml/badge.svg)](https://github.com/gesco-healthcare-support/hcs-patient-portal/actions/workflows/security.yml)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Angular](https://img.shields.io/badge/Angular-20-DD0031?logo=angular&logoColor=white)](https://angular.dev/)
[![ABP](https://img.shields.io/badge/ABP%20Commercial-10.0.2-3e6bf3)](https://abp.io/)
[![License](https://img.shields.io/badge/license-Proprietary-red)](LICENSE)
[![Quality Gate](https://sonarcloud.io/api/project_badges/measure?project=gesco-healthcare-support_hcs-patient-portal&metric=alert_status)](https://sonarcloud.io/dashboard?id=gesco-healthcare-support_hcs-patient-portal)
[![Coverage](https://sonarcloud.io/api/project_badges/measure?project=gesco-healthcare-support_hcs-patient-portal&metric=coverage)](https://sonarcloud.io/component_measures?id=gesco-healthcare-support_hcs-patient-portal&metric=coverage)

> The coverage badge reads `main`, because SonarCloud analyses only `main` in
> this project. It is therefore the shipped figure, not the figure for any open
> pull request. Two separate gates enforce coverage on a PR: SonarCloud's
> new-code quality gate, and the `Coverage: Floors` check in `ci.yml`, which
> measures each stack independently and fails on a missing report rather than
> passing without one.

Healthcare support staff use this portal to book patients with IME doctors at
specific locations and time slots, then track each appointment through its
lifecycle from request to a completed or cancelled outcome. The status enum
declares 15 states, but three of them (`CheckedIn`, `CheckedOut`, `Billed`) are
unreachable: the transitions exist and nothing triggers them, so the portal does
not currently do check-in or billing. See
[docs/business-domain/APPOINTMENT-LIFECYCLE.md](docs/business-domain/APPOINTMENT-LIFECYCLE.md).
The system is a
multi-tenant platform where each doctor practice operates as an isolated
tenant, while shared reference data (locations, appointment types, languages,
states, WCAB offices) is managed centrally by the host organisation.

---

## Highlights

Each line below is a property of the code, with the file that establishes it.

- **One office, one database.** Multi-tenancy is physical, not a filtered column:
  each office gets its own SQL Server database, chosen from the request host.
- **The tenant resolver works by removal.** `TenantResolvers.Clear()` drops the
  framework's query-string, route, header and cookie resolvers before registering
  exactly two, so `?__tenant=` cannot select an office
  (`src/HealthcareSupport.CaseEvaluation.AuthServer/CaseEvaluationAuthServerModule.cs:572`).
- **One declaration site for the appointment lifecycle.** A `Stateless` state
  machine built in `AppointmentManager.BuildMachine` is the only place transitions
  are declared (`src/HealthcareSupport.CaseEvaluation.Domain/Appointments/AppointmentManager.cs:585`).
- **Self-hosted OAuth 2.0 / OIDC.** OpenIddict issues tokens; the Angular client
  uses Authorisation Code with PKCE.
- **Outbound integration on a transactional outbox.** `IntegrationOutboxItem` is
  written in the same transaction as the state change, with idempotency keys,
  lease-based claiming, capped retries with backoff, and a terminal dead-letter
  whose retry re-sends from current data rather than replaying a stale row.
- **PDF packets render out of process.** A WeasyPrint sidecar
  (`docker/packet-renderer/`) renders evaluation packets, so a rendering failure
  cannot take the API down with it.
- **Compile-time object mapping.** Riok.Mapperly source-generates the DTO mappers
  (`git grep -l Mapperly -- src/` returns 23 files; the count depends on the scope you ask
  for, which is why the command is here); there is no runtime reflection-based mapper.
- **Reference data is centrally owned.** Locations, appointment types, languages,
  states and WCAB offices are managed by the host organisation, not per office.

---

## Table of Contents

- [Highlights](#highlights)
- [Project Status](#project-status)
- [Tech Stack](#tech-stack)
- [Architecture](#architecture)
- [Domain Overview](#domain-overview)
- [Repository Structure](#repository-structure)
- [Quick Start](#quick-start)
- [Configuration](#configuration)
- [Service Ports](#service-ports)
- [Development Workflow](#development-workflow)
- [Testing](#testing)
- [CI / CD](#ci--cd)
- [Docker and Deployment](#docker-and-deployment)
- [Security and HIPAA](#security-and-hipaa)
- [Documentation Map](#documentation-map)
- [Troubleshooting](#troubleshooting)
- [Known Issues and Roadmap](#known-issues-and-roadmap)
- [Contributing](#contributing)
- [License](#license)
- [Maintainer](#maintainer)

---

## Project Status

**As of 2026-09-30.** This repository is in **active feature development**. The
foundation (documentation, CI/CD, hooks, Docker), database-per-office
multi-tenancy, and in-house hosting are all in place. The stack is **deployed and
running in an internal environment** (see
[Docker and Deployment](#docker-and-deployment)); the remaining gate is staff
go-live.

> [!NOTE]
> The deployed environment tracks a release, not `main`. Anything this file
> describes as built is a property of the repository at the commit you are
> reading; whether it is running depends on which commit was last released.
> Read the deployed version off the environment rather than inferring it here.

| Aspect                  | Status                                                                                                                                     |
| ----------------------- | ------------------------------------------------------------------------------------------------------------------------------------------ |
| Stage                   | Deployed to an internal LAN environment; staff go-live not yet done                                                                        |
| Deployed environments   | One internal VM running `docker-compose.prod.yml` from `development`. Corporate network only, never publicly reachable                     |
| Production data         | **No real patient data.** Every record on that server is synthetic and created for testing                                                 |
| Tracked issues          | See [GitHub Issues](https://github.com/gesco-healthcare-support/hcs-patient-portal/issues); no count is kept here                          |
| Automated test coverage | Counted from the tree, not stated here -- see below                                                                                        |
| HIPAA readiness         | Safeguards in place, gaps documented -- see [docs/security/HIPAA-COMPLIANCE.md](docs/security/HIPAA-COMPLIANCE.md)                         |
| Maintainer              | Gesco                                                                                                                                      |
| Repository visibility   | **PUBLIC** -- see the warning below                                                                                                        |

**This repository is public.** Anyone can read it. The *licence* is proprietary
(see [LICENSE](LICENSE)), but that restricts reuse, not visibility: nothing here
is private. Never commit PHI, secrets, credentials or internal addresses, and
report vulnerabilities through the repository's **Security tab -> Report a
vulnerability**, which is enabled for private reporting, rather than opening an
issue. See [SECURITY.md](SECURITY.md).

No test or issue counts are written in this file. Two different backend test
figures once appeared in it and both were stale, which is why they are gone.
Count them instead:

```bash
git ls-files -- 'test/*.cs' | xargs grep -ohE '^\s*\[(Fact|Theory)' | wc -l
git ls-files -- 'angular/src/*.spec.ts' | wc -l
```

For the current runtime and data profile read
[docs/devops/RUNTIME-AND-DATA-PROFILE.md](docs/devops/RUNTIME-AND-DATA-PROFILE.md).
For the latest narrative status read
[docs/status-reports/2026-08-26-engineering-status.md](docs/status-reports/2026-08-26-engineering-status.md).

---

## Tech Stack

| Layer                  | Technology                                          | Version                           | Notes                                               |
| ---------------------- | --------------------------------------------------- | --------------------------------- | --------------------------------------------------- |
| Backend framework      | ASP.NET Core + [ABP Framework](https://abp.io/)     | .NET 10.0 / ABP Commercial 10.0.2 | Licence required -- see [Quick Start](#quick-start) |
| Language               | C#                                                  | `latest` LangVersion              |                                                     |
| Frontend framework     | [Angular](https://angular.dev/)                     | 20                                | Standalone components, esbuild application builder  |
| UI theme               | LeptonX (Side Menu)                                 | 5.0.2                             | Volo theme for ABP                                  |
| Database               | SQL Server                                          | LocalDB (dev) / 2022 (Docker)     | Code-first EF Core migrations                       |
| Auth                   | [OpenIddict](https://documentation.openiddict.com/) | --                                | OAuth 2.0 / OIDC                                    |
| Mapping                | [Riok.Mapperly](https://github.com/riok/mapperly)   | --                                | Compile-time source generation (not AutoMapper)     |
| Cache + key ring       | Redis                                               | 7.4.9 (Docker)                    | **Required by both hosts.** Holds the shared DataProtection key ring; see the note below |
| Logging                | Serilog                                             | 9.x                               |                                                     |
| Test framework         | xUnit + [Shouldly](https://docs.shouldly.org/)      | --                                |                                                     |
| Test DB                | SQLite in-memory, plus real SQL Server              | --                                | SQLite for most EF Core tests; two classes need a SQL Server container |
| Package manager (Node) | Yarn                                                | 4.16.0                            | Berry, not Yarn 1; `yarn.lock` committed            |
| TypeScript             | TypeScript                                          | 5.8.3                             | Resolved in `angular/yarn.lock`; the manifest range is `~5.8.0` |
| Node (build only)      | Node.js                                             | 20 in Docker, 22 in CI            | Nothing pins it: no `.nvmrc`, no `engines` field. See the note below |
| CI / CD                | GitHub Actions                                      | see `.github/workflows/`          | See [CI / CD](#ci--cd)                              |
| Containerisation       | Docker Compose                                      | --                                | 10 services local, 11 deployed                      |

> [!IMPORTANT]
> **Redis is required by both hosts, and `"IsEnabled": false` does not make it
> optional.** `CaseEvaluationAuthServerModule.cs:424` and
> `CaseEvaluationHttpApiHostModule.cs:1401` each decide whether to persist
> DataProtection keys to Redis by reading `Redis:Configuration`, not
> `Redis:IsEnabled`. `appsettings.json` ships `Configuration` as `127.0.0.1`
> with `IsEnabled` set to `false`, and the `appsettings.Local.json.example`
> files add no Redis key, so the branch is taken and
> `ConnectionMultiplexer.Connect` runs during startup in both processes. An
> unreachable Redis therefore stops either host starting.
>
> The key ring has to be shared because the AuthServer and the API host run as
> separate containers with separate filesystems. Without a shared ring each
> process keeps its own ephemeral keys, and an ABP Identity token minted by the
> API host (email confirmation, for instance) fails to decrypt on the
> AuthServer, which returns 403 `Volo.Abp.Identity:InvalidToken`.

> [!NOTE]
> The SPA is built on **Node 22** everywhere: inside `angular/Dockerfile` and in
> GitHub Actions (`ci.yml` sets `NODE_VERSION: "22"`; `commitlint.yml`,
> `security.yml` and `release.yml` use 22). Node 20 reached end of life on
> 2026-04-30, and `tar` 8 needs Node 22 (see 6.5 in
> `docs/production-hardening/06-dependencies.md`). Nothing declares a version for
> local development. The prod image serves the built `dist` from nginx, so Node is
> a build-time dependency only.

---

## Architecture

```mermaid
flowchart TB
    subgraph Browser["Browser"]
        Angular["Angular SPA<br/>Port 4200"]
    end

    subgraph Backend["Backend Services"]
        API["HttpApi.Host<br/>REST API<br/>Port 44327"]
        Auth["AuthServer<br/>OpenIddict OAuth2<br/>Port 44368"]
    end

    subgraph Data["Data Layer"]
        SQL[("SQL Server<br/>LocalDB / 2022")]
        Redis[("Redis<br/>cache + DataProtection keys")]
    end

    subgraph Tools["CLI Tools"]
        Migrator["DbMigrator<br/>Migrations + Seeding"]
    end

    Angular -->|"HTTP/JSON + Bearer Token"| API
    Angular -->|"OAuth2 Authorisation Code + PKCE"| Auth
    API -->|"Validate JWT"| Auth
    API --> SQL
    API --> Redis
    Auth --> Redis
    Auth --> SQL
    Migrator -->|"Migrations + Seeding"| SQL
```

Four runtime processes:

- **AuthServer** (`:44368`) -- OpenIddict OAuth 2.0 / OIDC, issues tokens and
  hosts login pages.
- **HttpApi.Host** (`:44327`) -- REST API, hosts Swagger, validates JWTs
  against the AuthServer.
- **Angular SPA** (`:4200`) -- calls both services; LeptonX shell for internal
  users, simplified layout for external users (Patient, Applicant Attorney).
- **DbMigrator** -- console app that applies EF Core migrations and runs data
  seed contributors.

Deep dives:
[docs/architecture/OVERVIEW.md](docs/architecture/OVERVIEW.md) (system design),
[docs/architecture/SYSTEM-ARCHITECTURE-BASELINE.md](docs/architecture/SYSTEM-ARCHITECTURE-BASELINE.md)
(architecture baseline),
[docs/architecture/ABP-FRAMEWORK.md](docs/architecture/ABP-FRAMEWORK.md) (ABP
module system),
[docs/architecture/MULTI-TENANCY.md](docs/architecture/MULTI-TENANCY.md)
(doctor-per-tenant model).

---

## Domain Overview

Workers' compensation claimants in California are often referred to an
Independent Medical Examination (IME) -- a Qualified Medical Evaluator (QME)
assigned by the state Division of Workers' Compensation, or an Agreed Medical
Evaluator (AME) chosen by both parties. The IME report drives claim
decisions at the Workers' Compensation Appeals Board (WCAB). This portal
tracks those appointments end-to-end.

- **Seven named roles plus the ABP superuser.** Internal, seeded as ABP roles:
  **IT Admin** (host), **Staff Supervisor** and **Intake Staff** (tenant), plus
  the `admin` superuser, which sees every nav item. External, from
  `ExternalRoleConsts`: **Patient**, **Applicant Attorney**, **Defense
  Attorney**, **Claim Examiner** -- these never reach the internal shell. The
  distinction between Staff Supervisor and Intake Staff is load-bearing, so do
  not collapse them into "Admin". See
  [docs/business-domain/USER-ROLES-AND-ACTORS.md](docs/business-domain/USER-ROLES-AND-ACTORS.md).
- **Appointment lifecycle**: a single `Stateless` state machine built in
  `AppointmentManager.BuildMachine` is the only place transitions are declared.
  `Pending` goes to `Approved`, `Rejected` or `InfoRequested`; `Approved` goes to
  `CancellationRequested`, `RescheduleRequested`, `NoShow` or `NotSeen`.
  `NoShow` and `NotSeen` are inbound-only from the Case Tracker. Three states are
  dead, as noted above.
- Most Domain feature folders carry a `CLAUDE.md`, though not all of them do.

Plain-language introduction:
[docs/business-domain/DOMAIN-OVERVIEW.md](docs/business-domain/DOMAIN-OVERVIEW.md).
Terminology: [docs/GLOSSARY.md](docs/GLOSSARY.md).

---

## Repository Structure

```text
hcs-case-evaluation-portal/
├── src/                                       10 .NET projects (DDD layers)
│   ├── HealthcareSupport.CaseEvaluation.Domain.Shared
│   ├── HealthcareSupport.CaseEvaluation.Domain
│   ├── HealthcareSupport.CaseEvaluation.Application.Contracts
│   ├── HealthcareSupport.CaseEvaluation.Application
│   ├── HealthcareSupport.CaseEvaluation.EntityFrameworkCore
│   ├── HealthcareSupport.CaseEvaluation.HttpApi
│   ├── HealthcareSupport.CaseEvaluation.HttpApi.Client
│   ├── HealthcareSupport.CaseEvaluation.HttpApi.Host  (:44327)
│   ├── HealthcareSupport.CaseEvaluation.AuthServer    (:44368)
│   └── HealthcareSupport.CaseEvaluation.DbMigrator
├── test/                                      5 test projects (xUnit)
├── angular/                                   Angular 20 SPA (:4200)
├── docs/                                      documentation; start at docs/index.md
├── etc/                                       Docker infra, Helm (local k8s)
├── scripts/                                   Setup helpers (NuGet.Config, etc.)
├── .github/                                   Workflows, CODEOWNERS, templates
├── docker-compose.yml                         9-service local stack
├── HealthcareSupport.CaseEvaluation.slnx      Solution file (.slnx format)
├── CONTRIBUTING.md                            Contribution workflow
├── SECURITY.md                                Security policy, HIPAA scope
├── CODE_OF_CONDUCT.md                         Contributor Covenant + HIPAA
├── CHANGELOG.md                               Keep a Changelog
└── LICENSE                                    Proprietary
```

File-level map: [docs/repo-map/map.md](docs/repo-map/map.md).

---

## Quick Start

Two paths. Pick one; both require an ABP Commercial licence and an ABP NuGet
API key. If you do not have these, stop and contact Gesco before continuing.

### Path A: Docker Compose (fastest)

Prerequisites: Docker Desktop, your ABP Commercial licence code, your ABP
NuGet API key.

```bash
git clone https://github.com/gesco-healthcare-support/hcs-patient-portal.git
cd hcs-patient-portal

# 1. Copy the env template and fill in secrets
cp .env.example .env
# Edit .env: ABP_NUGET_API_KEY, ABP_LICENSE_CODE, MSSQL_SA_PASSWORD,
#            STRING_ENCRYPTION_PASSPHRASE

# 2. Create docker/appsettings.secrets.json from its example
cp docker/appsettings.secrets.json.example docker/appsettings.secrets.json
# Edit docker/appsettings.secrets.json as needed

# 3. Build and start the stack
docker compose up -d

# 4. Verify (all three should return 200)
curl -sk -o /dev/null -w "%{http_code}\n" http://localhost:44368/.well-known/openid-configuration
curl -sk -o /dev/null -w "%{http_code}\n" http://localhost:44327/swagger/index.html
curl -s  -o /dev/null -w "%{http_code}\n" http://localhost:4200/
```

Reset the database (destroys all data):

```bash
docker compose down -v && docker compose up -d
```

Full runbook (troubleshooting, rebuild individual services, seeding details):
[docs/runbooks/DOCKER-DEV.md](docs/runbooks/DOCKER-DEV.md).

### Path B: Local (native)

Prerequisites: .NET 10 SDK, Node 22.x with Yarn, SQL Server (LocalDB or
containerised), Gitleaks on `PATH`, and the ABP Commercial artefacts above.

> **Windows path constraint.** SQL Server's native `SNI.dll` fails to load
> when the project path exceeds ~200 characters (260-char DLL limit). On
> Windows, map this repo to a short drive letter before running `dotnet`:
> `subst P: "C:\path\to\your\long\path\hcs-case-evaluation-portal"` and work
> from `P:\`. Not an issue on macOS or Linux.

```bash
git clone https://github.com/gesco-healthcare-support/hcs-patient-portal.git
cd hcs-patient-portal

# 1. Install NuGet feed credentials (sets up NuGet.Config from template)
./scripts/setup-nuget.sh                # macOS / Linux / WSL / Git Bash
# (on Windows PowerShell: see docs/onboarding/GETTING-STARTED.md)

# 2. Restore and install client libraries
dotnet restore HealthcareSupport.CaseEvaluation.slnx
cd angular && yarn install && cd ..

# 3. Create local secrets overrides from examples, then fill them in
cp src/HealthcareSupport.CaseEvaluation.AuthServer/appsettings.Local.json.example \
   src/HealthcareSupport.CaseEvaluation.AuthServer/appsettings.Local.json
cp src/HealthcareSupport.CaseEvaluation.HttpApi.Host/appsettings.Local.json.example \
   src/HealthcareSupport.CaseEvaluation.HttpApi.Host/appsettings.Local.json

# 4. Start SQL Server (LocalDB or Docker) before the next step

# 5. Apply migrations and seed reference data
dotnet run --project src/HealthcareSupport.CaseEvaluation.DbMigrator

# 6. Start services in order (three terminals)
# Terminal 1 -- AuthServer
dotnet run --project src/HealthcareSupport.CaseEvaluation.AuthServer

# Terminal 2 -- API Host
dotnet run --project src/HealthcareSupport.CaseEvaluation.HttpApi.Host

# Terminal 3 -- Angular (never use `ng serve` -- see warning below)
cd angular
npx ng build --configuration development
npx serve -s dist/CaseEvaluation/browser -p 4200
```

> **Never run `ng serve` or `yarn start`.** Angular 20's Vite pre-bundler
> splits `@abp/ng.core` across chunks, creating duplicate `InjectionToken`
> instances. Angular's DI uses reference identity, so `CORE_OPTIONS` injection
> fails at runtime with `NullInjectorError`. Always use `ng build` plus a
> static server. Context:
> [docs/decisions/005-no-ng-serve-vite-workaround.md](docs/decisions/005-no-ng-serve-vite-workaround.md).

Full walkthrough with every prerequisite and environment nuance:
[docs/onboarding/GETTING-STARTED.md](docs/onboarding/GETTING-STARTED.md).
Troubleshooting the top-five local failures:
[docs/runbooks/LOCAL-DEV.md](docs/runbooks/LOCAL-DEV.md).

---

## Configuration

Runtime configuration comes from environment variables in deployment and from
`appsettings.*.json` locally, with the gitignored `appsettings.secrets.json` and
`appsettings.Local.json` holding what must not be committed. (.NET User Secrets is not wired
up: no project file declares a `UserSecretsId`, and no startup path calls
`AddUserSecrets`.) The deployed set is
declared in [env.prod.example](env.prod.example), which carries 42 keys
(`grep -cE '^[A-Z_]+=' env.prod.example`).

**Names and purposes only below. This file never carries values, and neither
does the example: it ships with placeholders.**

> [!WARNING]
> On the server every Compose command needs `--env-file`. There is no `.env`
> there, so Compose auto-loads nothing, every variable resolves to an empty
> string, and it warns and carries on -- recreating containers with no database
> password and no TLS paths. Use `scripts/hosting/dc.sh`, which injects the flag
> and refuses to run without the file.

<details>
<summary>All 42 deployment keys, grouped by what they configure</summary>

| Group | Keys | Purpose |
| --- | --- | --- |
| Hosting and TLS | `BASE_DOMAIN`, `APP_NAME`, `HTTP_PORT`, `HTTPS_PORT`, `TLS_CERT_PATH`, `TLS_KEY_PATH`, `TRUSTED_PROXY_SET_REAL_IP_FROM`, `TRUSTED_PROXY_REAL_IP_RECURSIVE` | Base domain the office subdomains hang off, published ports, and the proxy's TLS material and real-IP trust |
| Auth and crypto | `OPENIDDICT_PFX_PATH`, `AUTHSERVER_CERT_PASSPHRASE`, `STRING_ENCRYPTION_PASSPHRASE` | The OpenIddict signing certificate and its passphrase, plus ABP's string-encryption passphrase |
| Database | `MSSQL_SA_PASSWORD`, `MSSQL_MEMORY_LIMIT_MB`, `DBMIGRATOR_ENVIRONMENT` | SQL Server credentials and memory ceiling; which environment the migrator runs as |
| Object storage | `MINIO_ROOT_USER`, `MINIO_ROOT_PASSWORD`, `MINIO_BUCKET_NAME`, `MINIO_CASE_TRACKER_BUCKET_NAME` | S3-compatible storage credentials, the portal's own document bucket, and the separate bucket the Case Tracker reads from |
| ABP licensing | `ABP_LICENSE_CODE`, `ABP_NUGET_API_KEY` | ABP Commercial licence and the private package-feed key. Both are required to restore and run |
| Email | `SMTP_HOST`, `SMTP_PORT`, `SMTP_ENABLE_SSL`, `SMTP_USERNAME`, `SMTP_PASSWORD`, `SMTP_FROM_ADDRESS`, `SMTP_FROM_NAME` | Outbound notification transport and sender identity |
| Case Tracker integration | `CASE_TRACKER_BASE_URL`, `CASE_TRACKER_INTAKE_TOKEN`, `CASE_TRACKER_INTEGRATION_TOKEN`, `CASE_TRACKER_FEED_TOKEN`, `CASE_TRACKER_TIMEOUT_SECONDS`, `CASE_TRACKER_FEED_ALERT_RECIPIENTS` | Downstream endpoint, the three separate tokens the integration uses, its timeout, and the recipients of both the feed alerts and the weekly missing-intake report |
| Administrator passwords | `ADMIN_PASSWORD_DIRECTORY`, `ADMIN_PASSWORD_VAULT_URI` | Where generated administrator passwords are written: a folder on the host, one file per database. **`ADMIN_PASSWORD_VAULT_URI` must stay empty.** The Key Vault store is not in this build and setting the URI stops start-up |
| Backup | `BACKUP_DIR`, `BACKUP_RETENTION_DAYS`, `BACKUP_ALERT_RECIPIENTS` | Dump destination, retention window, and failure alert recipients |
| Container memory | `SQL_MEM_LIMIT`, `API_MEM_LIMIT`, `AUTHSERVER_MEM_LIMIT`, `PACKET_RENDERER_MEM_LIMIT` | Per-container memory ceilings |

</details>

Secret handling, rotation and storage:
[docs/security/SECRETS-MANAGEMENT.md](docs/security/SECRETS-MANAGEMENT.md).

---

## Service Ports

| Service                | URL                       | Notes                                                         |
| ---------------------- | ------------------------- | ------------------------------------------------------------- |
| AuthServer             | <https://localhost:44368> | Local HTTPS; container exposes HTTP on the same external port |
| HttpApi.Host (Swagger) | <https://localhost:44327> | Local HTTPS; container exposes HTTP                           |
| Angular SPA            | <http://localhost:4200>   | nginx in Docker, `npx serve` locally                          |
| SQL Server (Docker)    | `localhost:1434 -> 1433`  | Remapped to avoid collisions with host LocalDB / SQL Server   |
| Redis (Docker)         | `localhost:6379`          | Required: both the AuthServer and the API host connect at startup |

Services must start in order: **AuthServer -> HttpApi.Host -> Angular**. The
API validates tokens against AuthServer; Angular calls both.

---

## Development Workflow

### Branch Model

```text
feature/* --> main --> development --> staging --> production
```

Features branch from `main` and are merged back to `main` via a manual PR
after review. Promotion then cascades automatically: `auto-pr-dev.yml` opens
the `main -> development` PR, and `deploy-dev.yml` opens the
`development -> staging` PR after its validate job passes. The
`staging -> production` PR is always opened manually and requires two
approvals. Promotion PRs between long-lived branches merge with a **merge
commit**, never a squash or a rebase, and "Update branch" is never pressed on
them. `cascade-guard.yml` fails a squashed cascade into `development` and any
merge of `development` into `main`; see
[docs/devops/CI-TESTS-AND-CHECKS.md](docs/devops/CI-TESTS-AND-CHECKS.md).

### Branch Protection

All four branches enforce "up to date with base" and a near-identical required
check set. `main` is a strict superset: it requires one check the downstream
branches do not, `Tools: Packet Golden Output`. So a change that can merge to
`main` can merge anywhere, and the reverse is not guaranteed.

Read these counts from the API rather than trusting the table, because branch
protection is edited outside the repository and nothing here can notice:
`gh api repos/OWNER/REPO/branches/main/protection/required_status_checks`.

| Branch        | Required checks                      | Approvals |
| ------------- | ------------------------------------ | --------- |
| `main`        | 18, incl. Packet Golden Output       | **0**     |
| `development` | 17, all minus Packet Golden Output   | 1         |
| `staging`     | 17, all minus Packet Golden Output   | 1         |
| `production`  | 17, all minus Packet Golden Output   | **2**     |

Counts read from the API on 2026-09-30. `main` taking **zero** approvals is not a
typo: the gate on `main` is the 18 checks, and the approval requirement rises as a
change moves downstream. This table previously said `main` needed one, which is
exactly the drift the paragraph above warns about.

The checks are listed individually, with what each covers, in
[CONTRIBUTING.md](CONTRIBUTING.md#branch-protection) -- deliberately in one place
only, because this table and that one were duplicates and drifted apart.

### Commits

[Conventional Commits](https://www.conventionalcommits.org/), enforced by
commitlint on the `commit-msg` hook. Allowed types: `feat`, `fix`, `docs`,
`style`, `refactor`, `test`, `chore`, `ci`, `perf`, `build`, `revert`.

### Pre-commit and Pre-push Hooks

Husky hooks install automatically when you run `yarn install` inside
`angular/`:

| Event        | What runs                                                                                                                    |
| ------------ | ---------------------------------------------------------------------------------------------------------------------------- |
| `git commit` | Gitleaks staged scan, lint-staged (Prettier + ESLint), `dotnet format --verify-no-changes` on staged `.cs` files, commitlint |
| `git push`   | Full-repo Gitleaks scan, `dotnet build` in Debug                                                                             |

Gitleaks is installed separately (not via npm); see
[docs/onboarding/GETTING-STARTED.md](docs/onboarding/GETTING-STARTED.md) for
per-OS instructions and WSL / GUI git client handling. Missing local Gitleaks
does not block commits; CI scans server-side regardless.

The full contribution flow (PR template, HIPAA checklist, WSL caveats) lives
in [CONTRIBUTING.md](CONTRIBUTING.md).

---

## Testing

```bash
# Backend -- xUnit + Shouldly, all .NET projects
dotnet test HealthcareSupport.CaseEvaluation.slnx

# Run a single test method
dotnet test --filter "FullyQualifiedName~MethodName"

# Frontend -- Karma + Jasmine (skips cleanly if no *.spec.ts files exist)
cd angular && yarn test

# Frontend lint
cd angular && yarn lint
```

Coverage spans appointments, multi-tenancy, notifications, patients and the
supporting domains. No test count is written here: two different figures used to
appear in this file and both were stale. Count them from the tree instead, with
the commands in the [Project Status](#project-status) table -- see
[docs/devops/TESTING-STRATEGY.md](docs/devops/TESTING-STRATEGY.md) for test
patterns and the `CaseEvaluationTestBase<TModule>` chain.

Most EF Core tests use SQLite in-memory (`AbpEntityFrameworkCoreSqliteModule`)
and require `[Collection(CaseEvaluationTestConsts.CollectionDefinitionName)]`.

Two classes are the exception and need a **real SQL Server container**, started
per class from the image `docker-compose.yml` pins: `CaseTrackerFeedSqlServerTests`
and `SqlAppLockTests` (see `SqlServerFeedFixture`). They exist because the SQLite
rig cannot reproduce the behaviour under test, so do not assume the whole backend
suite runs without Docker.

---

## CI / CD

The workflows in `.github/workflows/` cover PR validation, quality and security
scanning, and branch promotion. `ls .github/workflows/` is the authoritative
list; one is easy to miss from the diagram below, `cascade-guard.yml`.

```mermaid
flowchart LR
    subgraph PR["On PR"]
        CI["ci.yml<br/>backend build/format/test<br/>frontend build/format/lint/test<br/>docs structure"]
        QUAL["ci.yml sonarcloud job + codeql-pr.yml<br/>coverage + code scan"]
        DEP["dependency-review.yml<br/>+ trufflehog-pr.yml"]
        META["commitlint + pr-title<br/>lint-meta + labeler + pr-size"]
        DOC["doc-check.yml<br/>(placeholder)"]
    end

    subgraph Cron["Weekly cron"]
        SEC["security.yml<br/>CodeQL + TruffleHog<br/>+ .NET + npm audit"]
        SCORE["scorecard.yml<br/>OpenSSF Scorecard"]
        DB["Dependabot<br/>NuGet + npm + Actions"]
    end

    subgraph Promotion["On branch push"]
        DEV["deploy-dev.yml<br/>(development)"]
        STG["promote-staging.yml<br/>(staging)"]
        REL["release.yml<br/>(production)"]
        APR["auto-pr-dev.yml<br/>(main -> development)"]
    end
```

- **PR validation** (`ci.yml`) -- backend build/format/test (including a sharded
  test job), frontend build/format/lint/test, docs structure, a Python test job,
  the packet golden-output check, coverage floors, and the SonarCloud job. Jobs
  run in parallel with a shared concurrency group that cancels superseded runs.
  The job list in the file is authoritative; it has grown well past the eight
  this section used to claim.
- **Security** (`security.yml`) -- weekly Monday 06:00 UTC cron + manual
  dispatch. .NET vulnerability audit, npm audit, TruffleHog secret scan,
  CodeQL for C# and JavaScript/TypeScript.
- **Quality and PR gates** -- the `sonarcloud` job in `ci.yml` (coverage + quality gate),
  `codeql-pr.yml` and `trufflehog-pr.yml` (code + secret scan on every PR),
  `commitlint.yml`, `pr-title.yml`, and `lint-meta.yml` (Markdown + YAML), plus
  `scorecard.yml` (OpenSSF Scorecard).
- **Dependabot** scans NuGet, npm, and GitHub Actions ecosystems weekly.
- **Promotion** -- pushes to `development` run `deploy-dev.yml` and open an
  auto-PR to `staging`; pushes to `staging` run `promote-staging.yml`; pushes
  to `production` run `release.yml` (semantic-release).
- **Housekeeping** -- `auto-pr-dev.yml` keeps `main` and `development` in
  sync; `pr-size.yml` and `labeler.yml` annotate every PR.

Sources in [.github/workflows/](.github/workflows/). What each check does:
[docs/devops/CI-TESTS-AND-CHECKS.md](docs/devops/CI-TESTS-AND-CHECKS.md).

---

## Docker and Deployment

The local Compose stack (`docker-compose.yml`) runs ten services:

| Service           | Image / Build                                | Port            | Role                                         |
| ----------------- | -------------------------------------------- | --------------- | -------------------------------------------- |
| `sql-server`      | `mcr.microsoft.com/mssql/server:2022-CU25-GDR2-ubuntu-22.04` | `1434 -> 1433`  | Primary database                     |
| `redis`           | `redis:7.4.9-alpine`                         | `6379`          | Cache and the shared DataProtection key ring |
| `minio`           | MinIO                                        | `9000`          | Object store for uploaded documents          |
| `minio-init`      | MinIO client                                 | --              | Runs once; creates the buckets               |
| `db-migrator`     | local build                                  | --              | Runs once; applies migrations and seeds data |
| `authserver`      | local build                                  | `44368 -> 8080` | OpenIddict OAuth server                      |
| `api`             | local build                                  | `44327 -> 8080` | REST API                                     |
| `packet-renderer` | local build                                  | `3001`          | Renders appointment packets to PDF           |
| `angular`         | local build                                  | `4200 -> 80`    | nginx-served production build                |

Rebuild a single service after code changes:

```bash
docker compose build api && docker compose up -d api
```

The deployed stack (`docker-compose.prod.yml`) is the same nine plus a
`reverse-proxy` that terminates TLS and routes by subdomain. One office is one
database, so the office is decided at the proxy and carried by the host name:

```mermaid
flowchart LR
    Client["Browser"] -->|"HTTPS"| Proxy["reverse-proxy<br/>nginx: TLS + routes by subdomain"]

    Proxy --> Angular["angular<br/>nginx serving built dist"]
    Proxy --> Auth["authserver<br/>OpenIddict"]
    Proxy --> API["api<br/>REST"]
    Proxy --> Minio

    API --> SQL[("sql-server<br/>one database per office")]
    Auth --> SQL
    API --> Minio[("minio<br/>object store")]
    API -->|"render packet"| Packet["packet-renderer<br/>WeasyPrint sidecar"]
    API --> Redis[("redis<br/>cache + DataProtection keys")]
    Auth --> Redis

    subgraph RunOnce["Run once, then exit"]
        Migrator["db-migrator<br/>migrations + seed"]
        MinioInit["minio-init<br/>creates buckets"]
    end

    Migrator --> SQL
    MinioInit --> Minio
```

### Deployed environment

`docker-compose.prod.yml` is the deployed configuration and adds a
`reverse-proxy` (nginx) that terminates TLS and routes by subdomain -- ten
services in total. It is **running on an internal LAN server**, deployed from
the `development` branch. That environment is on the corporate network only and
is never publicly reachable, and it holds no real patient data.

Deployment is **manual over SSH, building on the server**. No GitHub Actions
workflow deploys anything -- `deploy-dev.yml` validates a push to `development`
and opens the promotion PR to `staging`; it does not touch a server.

Two operational rules that are easy to get wrong and fail silently:

- **Every Compose command on the server needs `--env-file secrets/env.prod`.**
  There is no `.env` there, so Compose auto-loads nothing and every secret
  resolves to a blank string -- it warns and carries on, recreating containers
  with no database password, no TLS paths and no base domain. Use
  `scripts/hosting/dc.sh`, which injects the flags and refuses to run without
  the env file.
- **Force-recreate the reverse proxy after any backend rebuild.** nginx resolves
  upstream container names once at worker start and caches the IPs, so routing
  breaks silently once the backends move.

Configuration reference: [env.prod.example](env.prod.example). Operations and
troubleshooting: [docs/runbooks/DOCKER-DEV.md](docs/runbooks/DOCKER-DEV.md).
Backup and restore: [docs/runbooks/hosting-backup-restore.md](docs/runbooks/hosting-backup-restore.md).
Infrastructure-only compose variant: [etc/docker/README.md](etc/docker/README.md).
Local Kubernetes charts: [etc/helm/README.md](etc/helm/README.md).

---

## Security and HIPAA

This application handles Protected Health Information (PHI) subject to HIPAA.
Core safeguards in place:

- **Authentication**: OAuth 2.0 / OIDC via OpenIddict; Authorisation Code +
  PKCE flow for the Angular client.
- **Authorisation**: ABP permission system with role-based access control
  (Admin, Doctor, Patient, Applicant Attorney, Claim Examiner).
- **Multi-tenant isolation**: ABP's automatic tenant filter; `IMultiTenant`
  entities filtered on every query by default.
- **Secret scanning**: Gitleaks on commit and push when it is installed locally
  (the hooks warn and continue without it), TruffleHog in CI.
- **PR template**: every pull request carries a HIPAA checklist.

Threat model:
[docs/security/THREAT-MODEL.md](docs/security/THREAT-MODEL.md). Data flows:
[docs/security/DATA-FLOWS.md](docs/security/DATA-FLOWS.md). HIPAA technical
safeguards inventory:
[docs/security/HIPAA-COMPLIANCE.md](docs/security/HIPAA-COMPLIANCE.md). Secret
management: [docs/security/SECRETS-MANAGEMENT.md](docs/security/SECRETS-MANAGEMENT.md).

Report a suspected vulnerability privately through the repository's **Security tab
-> Report a vulnerability**; see [SECURITY.md](SECURITY.md). Do not file a public
issue for one.

---

## Documentation Map

This README is the landing page. The deep material lives in
[docs/](docs/). Start at [docs/index.md](docs/index.md) for the full map.

### I want to

| Goal                                 | Start here                                                                             |
| ------------------------------------ | -------------------------------------------------------------------------------------- |
| Get the current status               | [docs/status-reports/](docs/status-reports/)                                           |
| Get the app running locally          | [docs/onboarding/GETTING-STARTED.md](docs/onboarding/GETTING-STARTED.md)               |
| Troubleshoot local dev failures      | [docs/runbooks/LOCAL-DEV.md](docs/runbooks/LOCAL-DEV.md)                               |
| Run the app in Docker                | [docs/runbooks/DOCKER-DEV.md](docs/runbooks/DOCKER-DEV.md)                             |
| Understand the architecture          | [docs/architecture/OVERVIEW.md](docs/architecture/OVERVIEW.md)                         |
| Understand the business domain       | [docs/business-domain/DOMAIN-OVERVIEW.md](docs/business-domain/DOMAIN-OVERVIEW.md)     |
| Understand the API surface           | [docs/api/API-ARCHITECTURE.md](docs/api/API-ARCHITECTURE.md)                           |
| Learn the application services       | [docs/backend/APPLICATION-SERVICES.md](docs/backend/APPLICATION-SERVICES.md)           |
| Understand multi-tenancy             | [docs/architecture/MULTI-TENANCY.md](docs/architecture/MULTI-TENANCY.md)               |
| Add a new entity                     | [docs/onboarding/COMMON-TASKS.md](docs/onboarding/COMMON-TASKS.md)                     |
| Find PHI data flows and threat model | [docs/security/THREAT-MODEL.md](docs/security/THREAT-MODEL.md)                         |
| Back up or restore the database      | [docs/runbooks/hosting-backup-restore.md](docs/runbooks/hosting-backup-restore.md)     |
| See accepted architecture decisions  | [docs/decisions/README.md](docs/decisions/README.md)                                   |
| Navigate the codebase                | [docs/repo-map/map.md](docs/repo-map/map.md)                                           |
| See every known bug and gap          | [GitHub Issues](https://github.com/gesco-healthcare-support/hcs-patient-portal/issues) |
| Look up a term                       | [docs/GLOSSARY.md](docs/GLOSSARY.md)                                                   |

### Entry points by role

- **New developer** -- [docs/onboarding/GETTING-STARTED.md](docs/onboarding/GETTING-STARTED.md),
  then [docs/onboarding/COMMON-TASKS.md](docs/onboarding/COMMON-TASKS.md).
- **Security reviewer** -- [docs/security/THREAT-MODEL.md](docs/security/THREAT-MODEL.md),
  [docs/security/HIPAA-COMPLIANCE.md](docs/security/HIPAA-COMPLIANCE.md),
  [docs/production-hardening/](docs/production-hardening/).
- **Product / manager** -- [docs/status-reports/](docs/status-reports/).
- **Feature work** -- the `CLAUDE.md` in the feature's Domain folder.
- **Architecture discussion** -- [docs/architecture/OVERVIEW.md](docs/architecture/OVERVIEW.md)
  and [docs/decisions/README.md](docs/decisions/README.md).
- **Debugging local failures** --
  [docs/runbooks/LOCAL-DEV.md](docs/runbooks/LOCAL-DEV.md).

Sub-project READMEs: [angular/README.md](angular/README.md),
[etc/docker/README.md](etc/docker/README.md),
[etc/helm/README.md](etc/helm/README.md).

---

## Troubleshooting

The failures most likely to cost you an afternoon, each with the reason rather
than just the fix.

| Symptom | Cause and fix |
| --- | --- |
| Angular throws on `CORE_OPTIONS` injection, or the app boots blank | You ran `ng serve` or `yarn start`. Angular 20's Vite pre-bundler splits `@abp/ng.core` across chunks and creates duplicate `InjectionToken` instances; DI matches on reference identity, so injection fails. Build then serve the output instead, as in [Quick Start](#quick-start) Path B |
| SQL Server will not start, or connects to the wrong instance | The Docker SQL Server publishes **1434 -> 1433** on purpose, to avoid colliding with a host LocalDB or SQL Server install. Point local tools at 1434, not 1433 |
| `dotnet restore` fails on an ABP package | The private package feed needs `ABP_NUGET_API_KEY`, and ABP Commercial needs `ABP_LICENSE_CODE`. Run the NuGet.Config setup script in [Quick Start](#quick-start) Path B first |
| Containers come up with no database password or no TLS | A Compose command ran without `--env-file`. See the warning under [Configuration](#configuration) |
| Requests route to the wrong service after a backend rebuild | nginx resolves upstream container names once at worker start and caches the addresses. Force-recreate the reverse proxy after rebuilding a backend |
| `?__tenant=` has no effect when you expect it to select an office | Intended. The resolver chain is cleared and rebuilt with two contributors, so the office comes from the request host only. See [docs/architecture/MULTI-TENANCY.md](docs/architecture/MULTI-TENANCY.md) |
| AuthServer or API host exits at startup with a Redis connection error | Redis is required and is not running. Both hosts connect at startup. See the note under [Tech Stack](#tech-stack): the key-ring branch is guarded on `Redis:Configuration`, which ships populated, so `"IsEnabled": false` does not skip it |
| Email-confirmation or similar ABP token returns 403 `Volo.Abp.Identity:InvalidToken` | The AuthServer and API host are not sharing a DataProtection key ring, so the token was minted with keys the validating process does not have. Point both at the same Redis |
| A frontend result differs between your machine and CI | Check the Node major first: the SPA builds on Node 22 in Docker and in CI, but nothing pins one locally, so a machine on another major is not guaranteed to match. See the note under [Tech Stack](#tech-stack) |

Local development failures in depth:
[docs/runbooks/LOCAL-DEV.md](docs/runbooks/LOCAL-DEV.md). Docker specifics:
[docs/runbooks/DOCKER-DEV.md](docs/runbooks/DOCKER-DEV.md).

---

## Known Issues and Roadmap

Work is tracked in [GitHub Issues](https://github.com/gesco-healthcare-support/hcs-patient-portal/issues),
labelled by `severity/*`, `type/*` and `source/*`. That is the single answer to
"what is open". No count is repeated here, for the reason given under
[Project Status](#project-status): count it with
`gh issue list --state open --limit 500 --json number --jq 'length'`.

The supporting files are still there and still worth reading, but they no longer record
status: `docs/findings/bugs/` holds the reproduction steps and diagnosis for each
finding and links its issue, and `docs/production-hardening/` carries the phased security
and quality programme. Status lives in the issue only, so the two cannot disagree.

Engineering work still open (summary; the issues carry the detail):

- Keep coverage above the floors as the codebase grows. `ci.yml`'s
  `Coverage: Floors` job enforces `FLOOR_BACKEND` 85, `FLOOR_FRONTEND` 90 and
  `FLOOR_PYTHON` 90 on total line coverage, plus `FLOOR_CHANGED` 80 on the lines
  each pull request touches. The absolute floors are backstops against slow
  erosion; the changed-lines floor is the per-PR control. Codecov is not being
  wired up; SonarCloud plus that check cover it.
- Some dependency upgrades are gated on upstream ABP Commercial releases rather
  than on work in this repository.
- Polish of the auto-PR workflow and expansion of the disabled
  `doc-check.yml` placeholder.
- Staff go-live on the internal environment.
- Coverage expansion beyond the first feature areas.

Release history and forward-looking notes: [CHANGELOG.md](CHANGELOG.md).

---

## Contributing

Read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a PR. Highlights:

- Branch from `main`, conventional-commit your work, open a PR back to `main`.
- Fill in the PR template, including the HIPAA checklist.
- Never include real patient data in code, commits, PRs, tests, logs, or docs
  -- see [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).

Report vulnerabilities privately through the Security tab, per
[SECURITY.md](SECURITY.md).

---

## License

Proprietary. Copyright (c) 2026 Gesco. All rights reserved. See
[LICENSE](LICENSE).

Building or running this project also requires a valid **ABP Commercial**
licence from [Volo Soft](https://abp.io/), obtained separately. Open-source
dependencies retain their own licences; see the package metadata under
`angular/node_modules/` and the NuGet restore output.

---

## Maintainer

Maintained by Gesco. Bugs and feature requests: open an issue on this
repository using the templates under
[.github/ISSUE_TEMPLATE/](.github/ISSUE_TEMPLATE/). Security reports:
[SECURITY.md](SECURITY.md).
