# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

Sentinel is a .NET monorepo for a distributed natural-events risk detection and alerting platform (floods, landslides, fires, earthquakes, extreme rain). It uses microservices, one per bounded context, with DDD, Clean Architecture, CQRS where it applies, and Kafka-based event-driven integration. It is multi-tenant. Docs and most comments are in Portuguese.

`docs/constitution.md` holds the project's binding architecture rules. Read it before you create a service or change project references. Each service has a spec in `docs/services/<Service>.md`, and `docs/RFC-Arquitetura.md` is the architecture RFC.

## Commands

The SDK is pinned to .NET 9 (`global.json`: 9.0.115). All projects target `net9.0`.

```bash
# Build / test everything in the root solution
dotnet build Sentinel.sln
dotnet test Sentinel.sln

# Single test project / single test
dotnet test services/geospatial/tests/Geospatial.UnitTests
dotnet test services/geospatial/tests/Geospatial.UnitTests --filter "FullyQualifiedName~GeoPointTests"
dotnet test <proj> --filter "FullyQualifiedName=Namespace.Class.Method"

# Run one service locally
dotnet run --project services/<service>/src/<Service>.Api

# Local infrastructure + services (compose file lives in platform/, copy .env.example to .env first)
docker compose -f platform/docker-compose.yml up -d
docker compose -f platform/docker-compose.yml down

# Build one service image outside compose (Dockerfiles read Directory.Packages.props from the repo root)
docker build --build-context repo-root=. -t <service> services/<service>

# EF Core migrations (example: tenants-billing)
dotnet ef migrations add <Name> \
  --project services/tenants-billing/src/TenantsBilling.Infrastructure \
  --startup-project services/tenants-billing/src/TenantsBilling.Api
```

Tests use xUnit and Moq. Integration tests use `WebApplicationFactory`, and some use Testcontainers (Postgres, Redis, Kafka).

CI (`.github/workflows/ci.yml`) runs on pushes and pull requests to `develop` and `master`: a **build** job (`dotnet restore`, `dotnet build -c Release -warnaserror`, `dotnet format whitespace --verify-no-changes` on the solution) and a **test** job (`dotnet test -c Release` with TRX results and Cobertura coverage uploaded as the `test-results` artifact). Integration tests run their Testcontainers on the runner's Docker, so a new warning, a formatting change or a failing test fails the pipeline.

NuGet versions are managed centrally in `Directory.Packages.props` (`ManagePackageVersionsCentrally`). `PackageReference` items in `.csproj` files carry no `Version`; add or bump versions only in `Directory.Packages.props`. A per-project exception uses `VersionOverride` and must be documented in `docs/compliance/services-validation.md` (X-06). Every Dockerfile copies that file from the `repo-root` build context, which `platform/docker-compose.yml` defines for each service.

**Solution and Project Organization**

The repository must have a single .NET solution: `Sentinel.sln`, located at the repository root.

- `Sentinel.sln` is the solution for the entire Sentinel platform, not for an individual microservice.
- Every application, infrastructure, domain, API, unit test, and integration test project must be included in `Sentinel.sln`.
- Microservices are organized into separate directories under `services/<service-name>/`, but their projects remain members of the root solution.
- **Never create a separate `.sln` file for an individual microservice.** Do not create files such as `services/tenants-billing/TenantsBilling.sln`.
- When creating a new project, add it to the existing `Sentinel.sln` using `dotnet sln Sentinel.sln add <project-path>`.
- When creating a new microservice, add all its projects to `Sentinel.sln`, including test projects.
- When modifying an existing service, preserve the single-solution structure and ensure all new projects are registered in `Sentinel.sln`.
- Project references must follow the dependency rules defined in `docs/constitution.md`. Solution membership does not imply that projects may reference one another freely.
- Build and test the entire platform from the root solution using `dotnet build Sentinel.sln` and `dotnet test Sentinel.sln`.
- Individual projects may still be built, tested, or executed directly using their `.csproj` paths when necessary. This does not justify creating additional solution files.

**Current repository state:** `Sentinel.sln` contains every .NET project in the repository, including `tenants-billing` (its former `TenantsBilling.sln` was migrated and removed). Verify with `dotnet sln Sentinel.sln list`.

**Non-negotiable rule:** One repository, one solution (`Sentinel.sln`), multiple microservices, and independently organized projects.

## Architecture

### Service layout and dependency rules

Every service lives in `services/<kebab-name>/` and follows the same layout (except api-gateway, a single Ocelot project at `services/api-gateway/ApiGateway.Api` with no layers, GW-04):

```bash
src/<Pascal>.Api  →  <Pascal>.Application  →  <Pascal>.Domain
src/<Pascal>.Infrastructure  →  Application + Domain
tests/<Pascal>.UnitTests, tests/<Pascal>.IntegrationTests
Dockerfile (multi-stage, publishes only .Api) + .dockerignore
```

The constitution enforces these rules:

- **Domain** depends on nothing: no EF, HTTP, messaging, DTOs or frameworks.
- **Application** holds commands, queries, handlers (MediatR in several services), DTOs and ports (interfaces). It has no infrastructure code.
- **Infrastructure** implements the Application ports: EF Core and Npgsql, Kafka (Confluent.Kafka), Redis, HTTP clients and hosted services.
- **Api** contains controllers, middleware, DI wiring, health checks and OpenAPI/Scalar, and nothing else. No business logic belongs here. The constitution says Api → Application only, but in practice every Api project also references Infrastructure so it can call the `Add...Infrastructure` DI extension. Keep that reference limited to DI registration.
- Services share no databases and no domain code. The only shared code is the technical libraries in `libs/` (`docs/adr/ADR-0017-shared-technical-libraries.md`): `libs/src/Sentinel.<Area>` with tests in `libs/tests/Sentinel.<Area>.Tests`, referenced by `ProjectReference`, with no entities, business rules, error codes, roles, schemas or event contracts. The project name sets the layer: `.Abstractions` may go into Application, Infrastructure and Api; the unsuffixed lib into Infrastructure and Api; `.AspNetCore` only into the Api. Domain references no lib, and a lib references no service (the `validate-architecture` hook checks this). Today `libs/` has `Sentinel.Messaging` (`KafkaTracing`, `KafkaClientSecurity` and the reliability kit), `Sentinel.Metering` (+ `.Abstractions`, `.AspNetCore`), `Sentinel.Security` (service tokens by client credentials), `Sentinel.Security.AspNetCore` (`AddSentinelAuthentication`, `SentinelClaims`, `IsServicePrincipal`, ADR-0020), `Sentinel.Observability.AspNetCore` (`ObservabilityExtensions`) `Sentinel.Http.AspNetCore` (`DeprecatedRoute`, `ProblemResult`, `Pagination`, `OpenApiExamples`), `Sentinel.Auditing` (+ `.Abstractions`, `.AspNetCore`; the `audit-events` envelope v1, `IAuditEventPublisher`, `ICurrentActor` and `HttpCurrentActor`, ADR-0019) and, for test projects only, `Sentinel.OpenApi.Testing` (ADR-0018) and `Sentinel.Security.Testing` (`TestIdentityProvider`, ADR-0020). What depends on each service's error codes, roles or schemas is still copied per service, for example `ApiProblems`, `ModelValidationProblems`, `ApiExceptionHandler`, `ResponseBaseDTO`, `ResponseWrapperFilter`, `ExceptionHandlingMiddleware`, `JwtAuthenticationExtensions`, `TenantAccessEvaluator`, `TenantBillingGateway` and the outbox. A change to a lib updates every service that uses it in the same PR, and a Dockerfile of a service that uses a lib copies it with `COPY --from=repo-root libs /libs`.
- New services must be scaffolded with `dotnet new` / `dotnet sln add` / `dotnet add reference` only (exact steps are in constitution §6).

`ingestion` is the full-CQRS exception. It splits infrastructure into `Infrastructure.Write` (Postgres, outbox, Kafka publishing, polling clients for external APIs, MinIO, Redis dedup) and `Infrastructure.Read` (MongoDB).

### Event pipeline

Topics and ACLs are created by the `kafka-init` container in `platform/docker-compose.yml`, from `platform/init-db/kafka/topics-and-acls.sh`. When you add a topic, add it there too. The broker requires SASL/SCRAM-SHA-512 and denies whatever no ACL allows (`docs/adr/ADR-0021-kafka-authentication-and-acls.md`): each service is its own Kafka user (`KafkaSecurity:Username` / `Password`, created by `kafka-scram-init` from `platform/init-db/kafka/scram-users.sh`, password `KAFKA_<SERVICE>_PASSWORD` in `platform/.env`), so a service that starts reading or writing a topic, or uses a new consumer group, needs the ACL in that script. Each Api calls `KafkaClientSecurity.Configure(builder.Configuration)` at startup, and every `ProducerConfig`, `ConsumerConfig` and `AdminClientConfig` goes through `.WithSentinelSecurity()` (`ReliableConsumerLoop.CreateConfig` already does); `KafkaClientSecurityConventionTests` fails otherwise. Without `KafkaSecurity:Username` clients connect without authentication, as the Testcontainers brokers expect.

The sensor → risk → alert → delivery path is connected by `docs/adr/ADR-0008-event-pipeline-contracts.md`; usage, reporting and audit feeds are in ADR-0009 to ADR-0011, and the remaining topics were settled by `docs/adr/ADR-0012-remaining-pipeline-topics.md` (X-24 in `docs/compliance/services-validation.md`; topic map in `.claude/rules/backward-compatibility.md`). The steps below say what each service actually reads and writes; each `docs/services/*.md` has the details in its "Estado da implementação" section (index and verification dates in `docs/services/README.md`). A contract between two services is tested on both sides with the same JSON sample.

1. **ingestion** takes in sensor data over HTTP and polls external sources (USGS earthquakes, NASA FIRMS fire, NOAA CDO, Stormglass) per tenant subscription (`docs/adr/ADR-0005-external-polling-and-region-identity.md`). Each source is enabled in `platform/.env` with its provider key; subscriptions (tenant, data source, area) live in `platform/config/ingestion-polling.json`, mounted as `appsettings.Polling.json`. Polled readings skip the data source's collection frequency and are deduplicated by the provider's event id. It writes through a transactional **outbox** (`OutboxHostedService`) and publishes `SensorEventDetected` (with `TenantId`) to `disaster-event-detected` and `climatic-event-detected`. `sensor-event-detected` was removed (ADR-0012).
2. **risk-catalog** manages event types, severities, IDF curves, risk matrices and regional parameters (identified by a unique `regionCode`, required in v1), and publishes `risk-catalog-published`. After each publication risk-evaluation copies that version (regional factors, severity criteria, matrix) through the paged v1 listings into its local `CatalogSnapshots`, and evaluations read only that copy.
3. **geospatial** handles geometry operations with NetTopologySuite and Elasticsearch. It also exposes a synchronous HTTP API that ingestion and risk-catalog call. It consumes `disaster-event-detected` and `climatic-event-detected` (`KafkaConsumerOptions:Topics`, indexing each event) and sends failures to `geospatial-dead-letter`. It publishes nothing: an HTTP `intersects` call is indexed, not announced.
4. **risk-evaluation** consumes `disaster-event-detected`, `climatic-event-detected` and `risk-catalog-published`, scores risk, caches recent scores in Redis, and, for a sensor event with a tenant inside a catalog region, publishes `RiskUpdatedEvent` to `risk-updated` (`Region` = the region's `regionCode`, `EventId` = the sensor event id). Evaluations, the recent-score cache (`risk:score:v2:{lat}:{lon}`) and `risk-updated` keep the exact position; the HTTP contract still takes and returns whole degrees, and the history returns a whole-degree cell (RE-18).
5. **alert-orchestrator** consumes `risk-updated` (a `TenantId` is required). The deprecated `sensor-event-detected`, `region-intersected` and `risk-events` topics were removed on 2026-12-23, before their announced 2027-01-31 sunset (`docs/adr/ADR-0012-remaining-pipeline-topics.md`, X-29). It manages the `AlertWindow` aggregate (quorum, cooldown, escalation and expiration workers) and publishes to `alert-orchestrator-events` (an output topic with no internal consumer, by decision) and `alert-commands` (`TriggerAlertCommand` with the window's tenant). Every signal counts as a sensor signal, so the default rules require neither a satellite nor distinct sources. With PostgreSQL (`Database:UsePostgreSql=true`, as in compose) every message goes through a transactional outbox: handlers and workers publish before saving the window, the `outbox_messages` rows commit with it, and `OutboxRelayHostedService` sends them (`FOR UPDATE SKIP LOCKED`, `Outbox:*` settings, `docs/adr/ADR-0014-transactional-outbox-producers.md`). Without PostgreSQL the ports publish to Kafka directly.
6. **channels** delivers notifications (SMS/WhatsApp via Twilio, email via SendGrid, push, MQTT, sirens) with retry, fallback and DLQ handling (`notification-events`, `notification-events-dlq`). It also consumes `alert-commands`, turning each trigger into a notification with event id `alert:{window}:{level}`. Only its own reprocessing endpoint publishes to `notification-events`.
7. **reporting** consumes `reporting-events` (`AlertTriggered` from alert-orchestrator, `NotificationSent` / `NotificationFailed` from channels, `docs/adr/ADR-0010-reporting-event-feed.md`) for dashboards, analytics and exports. PostgreSQL (`reporting` database) is its source of truth; the `reporting-events` Elasticsearch index and the Redis cache are derived, and their failures are only logged (`docs/adr/ADR-0013-reporting-persistence.md`). It has a DLQ consumer that republishes recoverable failures to `reporting-events-replay`; the main consumer reads that topic too (a replay that fails again is terminal, REP-09). Its implementation status is in `docs/services/Reporting.md` §6.12.
8. **tenants-billing** manages tenants and plans, and accumulates usage per calendar month in the tenant's time zone against the plan limits (each usage `SourceEventId` is counted once). It consumes `tenant-usage-events` (with `-dlq` / `-replay` topics), published by ingestion (events per collection, through the outbox), alert-orchestrator (one per triggered window) and channels (one per delivered channel), each with a deterministic `EventId` (`docs/adr/ADR-0009-tenant-usage-metering.md`). `ApiRequests` comes from ingestion, alert-orchestrator, channels, reporting, tenants-billing and audit-compliance: the `ApiRequestMeteringMiddleware` of `libs/src/Sentinel.Metering.AspNetCore` counts successful user requests to `/api/v1` for the tenant they authorized (marked by `TenantAccessEvaluator` or audit's `X-Tenant-Id`, else the token's only tenant) and `ApiRequestMeter` publishes one usage per tenant every `ApiRequestMetering:FlushIntervalSeconds` (`docs/adr/ADR-0016-api-request-metering.md`). It publishes `tenants-billing-events` and `audit-events`; with PostgreSQL both go through a transactional outbox: each use case runs in an `IUnitOfWork` transaction, so the change and its `outbox_messages` rows commit together, and `OutboxRelayHostedService` sends them (`Outbox:*` settings, ADR-0014). channels has no outbox by decision: retrying a notification republishes usage and reporting with the same ids. Before each collection, ingestion reads `GET /api/v1/tenants-billing/tenants/{id}/quota` (per-resource status, cached 30 s) and refuses the collection with 429 `QUOTA_EXCEEDED` while the tenant's events are at the plan's hard limit; an unanswered quota lets the collection through, and alerts and notifications are never blocked by quota (`docs/adr/ADR-0015-ingestion-quota-enforcement.md`). Other services check whether a tenant is active over synchronous HTTP (`GET /api/v1/tenants-billing/tenants/{id}`) through their own `TenantBillingGateway`, which reads only the v1 envelope (`data.status` as text).
9. **audit-compliance** consumes auditable events from `audit-events` (and `audit-events-replay`), persists append-only records in MongoDB, and sends invalid messages to `audit-events-dlq`. It exposes queries and async CSV/JSON exports under `/api/v1/audit-compliance`. Producers of `audit-events` (`docs/adr/ADR-0011-tenant-administration-audit.md`, `docs/adr/ADR-0019-platform-configuration-audit.md`), always with the token's `sub` as actor: tenants-billing (`TenantCreated`, `TenantUpdated`, `PlanCreated`), alert-orchestrator (`AlertConfirmed`) and ingestion (`DataSourceRegistered`) through their outbox; risk-catalog (`RiskCatalogChanged`, `RiskCatalogPublished`), risk-evaluation (`RiskModelUpdated`), channels and reporting (`DeadLetterReprocessed`) directly after the write (`Kafka:AuditTopic`), so a failed publish answers an error with the change already saved. A record with no tenant belongs to the platform and is read with `X-Tenant-Id: platform`, by `Audit.Admin` only. Status and contract are in `docs/audit-compliance-service-status.md`, decisions in `docs/adr/ADR-0001-audit-compliance-service.md`.
10. **api-gateway** uses Ocelot (`ocelot.json`) to route to the services. It calls `AddSentinelAuthentication` too: a routed request has no endpoint, so the fallback policy answers 401 to any request without a valid Keycloak token before Ocelot forwards it; roles and tenants are still checked by each service, which receives the same `Authorization` header (ADR-0020, GW-05).

### Authentication and tenant access

`docs/adr/ADR-0002-service-authentication.md` defines the model (roles, tenants, deny by default) and `docs/adr/ADR-0020-identity-provider.md` the identity provider. Keycloak (the `keycloak` service in compose, realm `sentinel` versioned in `platform/keycloak/realm-sentinel.json`) issues every token. Every service API calls `AddSentinelAuthentication` (`libs/src/Sentinel.Security.AspNetCore`), which accepts only RS256 tokens of `Jwt:Issuer` / `Jwt:Audience`, with keys read from the discovery document at `Jwt:MetadataAddress` (`Jwt:RequireHttpsMetadata=false` only in Development and compose), and registers a fallback policy that rejects anonymous requests; only health checks, `/metrics` and dev-only OpenAPI/Scalar are `AllowAnonymous`. Roles are `<Service>.Admin` / `.Read` / `.Write` in the `role` claim, and tenants come from the multi-valued `tenant_id` claim (checked by each API's `Security/TenantAccessEvaluator`).

Service-to-service calls use client credentials: each caller is a confidential Keycloak client (`ServiceToken:TokenEndpoint` / `ClientId` / `ClientSecret`, token fetched and cached by `ServiceTokenProvider` and attached by `ServiceTokenHandler` from `libs/src/Sentinel.Security`), and the roles it may use are the realm roles of its service account. Its tokens carry `sentinel_principal=service`: the lib names the principal by `azp` (the client id) and drops any `.Admin` role, and `IsServicePrincipal()` marks it as a platform-level principal with no tenant. When a service starts calling another one, create its client in the realm file with the needed role, and add its secret (`<SERVICE>_CLIENT_SECRET`) to the `keycloak` and caller services in `platform/docker-compose.yml` and to `platform/.env.example`. Client secrets never go in `appsettings*.json`; use User Secrets locally and `platform/.env` for compose. Integration tests replace Keycloak with `TestIdentityProvider` (`UseTestIdentityProvider()` plus its `Settings`).

Each service keeps its own roles, policies (`Security/JwtAuthenticationExtensions`) and `TenantAccessEvaluator`; keep the evaluator copies in sync when one changes.

### Conventions worth knowing

- Every service exposes its public contract under `/api/v1/<service>`: `ResponseBaseDTO` envelope, RFC 9457 Problem Details (`code` and `traceId` extensions, built by each API's `Contracts/ApiProblems` and `ApiExceptionHandler`) and `page`/`pageSize` pagination (default 10, max 50). The older unversioned routes were deprecated until 2027-01-23 and removed early, on 2026-12-23 (`docs/adr/ADR-0007-api-versioning-and-deprecation.md`, X-28); they answer 404. A future deprecation uses `Sentinel.Http.DeprecatedRouteAttribute` (`Deprecation`/`Sunset`/`Link` headers); add new behavior only to v1. Routes and error codes are listed in `docs/compliance/services-validation.md` §4.2.
- The HTTP contract of each service is versioned in `docs/openapi/<service>.v1.json` (`docs/adr/ADR-0018-openapi-contract-verification.md`). `AddSentinelExamples` (`libs/src/Sentinel.Http.AspNetCore`) adds an example to every body: hand-written ones (`[OpenApiRequestExample<T>]`, in `Api/OpenApi/RequestExamples.cs`) for the main creation and update bodies, Problem Details with the service's codes, the rest generated from the schema. Each service's `tests/<Pascal>.IntegrationTests/OpenApi/OpenApiContractTests` fails when a v1 operation lacks a success status or an example, an example does not follow its schema, an old route is not deprecated, or the document differs from the versioned file (breaking changes listed separately). After an approved contract change, regenerate the file with `SENTINEL_UPDATE_OPENAPI=1 dotnet test <integration tests> --filter "FullyQualifiedName~OpenApi.OpenApiContractTests"` and commit it. .NET 9 builds the schemas from the minimal-API JSON options, so a service that changes the controllers' JSON format (for example enums as strings) mirrors it in `ConfigureHttpJsonOptions`.
- Several services choose adapters from config flags, for example `UsePostgreSql` / `UseRedis` in `*InfrastructureOptions`. With the flags off, they fall back to in-memory repositories and idempotency services. Check these flags when a service "loses" data or ignores Redis.
- Kafka consumers follow `docs/adr/ADR-0003-message-consumption-reliability.md`: the kit (`ReliableConsumerLoop`, `ReliableMessageProcessor`, `KafkaDeadLetterSink`) is in `libs/src/Sentinel.Messaging` (`Sentinel.Messaging.Reliability`), and each consuming service keeps its own `TransientFailureClassifier` in `Infrastructure/Messaging/Reliability`, passed to `ReliableMessageProcessor`. Offsets are committed only after the message is handled or dead-lettered; transient failures get at most 3 attempts, then the consumer seeks back and pauses. Each service has its own dead-letter topic (`<service>-dead-letter`, or the existing `geospatial-dead-letter` / `tenant-usage-events-dlq` formats). Never set `EnableAutoCommit = true` or commit in a `catch`. Build a consumer's config with `ReliableConsumerLoop.CreateConfig` (manual commits and a 30 s `TopicMetadataRefreshIntervalMs`, so a consumer that started before Kafka or `kafka-init` joins its group within seconds instead of 5 minutes); a consumer that needs other settings sets the same `ReliableConsumerLoop.TopicMetadataRefreshIntervalMs`. Dead letters without an automated replay are replayed by `tools/src/Sentinel.DeadLetterReplay` (dry run unless `--execute`): it republishes to the original topic with the `sentinel-replay-group` header, and `ReliableConsumerLoop` commits without processing a replay addressed to another group (`skipped_replay`), so only the consumer that failed reprocesses it (`docs/operations/dead-letter-replay.md`). `tools/` holds operational tools (`tools/src/<Name>`, tests in `tools/tests/<Name>.Tests`); they may reference libs, never services.
- Consumers with side effects are idempotent through an atomic Redis claim (`SET NX` with a lease, released on failure): `alert-orchestrator:idempotency:v2:{eventId}`, `risk-evaluation:consumed:v1:{key}`, ingestion's `ing:{tenant}:{dataSource}:{timestamp}` (HTTP collections) and `ing:{tenant}:{dataSource}:src:{providerEventId}` (polled readings). `SensorEventDetected.EventId` is deterministic per collection sample, so retries republish the same id.
- Observability follows `docs/adr/ADR-0004-platform-observability.md`. Every Api uses `ObservabilityExtensions` from `libs/src/Sentinel.Observability.AspNetCore` (`AddSentinelObservability`, `UseSentinelRequestLogging`, `MapSentinelOperationalEndpoints`), which sets up:
  - Serilog to console + Loki (label `service`, `TraceId`/`SpanId` on every event);
  - OpenTelemetry traces over OTLP to Tempo;
  - Prometheus metrics on `/metrics`;
  - `/health/live` (no dependencies), `/health/ready` (checks tagged `ready`) and `/health` (all checks).

  Loki and OTLP are enabled only when `Loki:Url` / `OpenTelemetry:OtlpEndpoint` are set; compose sets both. Put only log levels in `Serilog` in `appsettings.json`, never sinks. Kafka producers and consumers carry W3C trace context in the message headers through `KafkaTracing` in `libs/src/Sentinel.Messaging`, so a new producer or consumer should use it too. Grafana datasources and dashboards are provisioned from `platform/observability/grafana/provisioning`, Tempo's config is in `platform/observability/tempo`, and Prometheus scrapes every service from `platform/observability/prometheus/prometheus.yml` (add new services there).
- Alerts and dashboards follow `docs/adr/ADR-0006-alerts-and-dashboards.md`: Grafana Alerting rules in `platform/observability/grafana/provisioning/alerting` (webhook from `ALERT_WEBHOOK_URL`), dashboards in `.../dashboards/sentinel`. They are files: edits made in the Grafana UI do not persist. The reliability kit counts consumer outcomes in `MessagingMetrics` (`libs/src/Sentinel.Messaging`, `sentinel_messages_handled_total{topic,outcome}`).
- api-gateway applies a per-client-IP fixed-window rate limit (`RateLimiting:PermitLimit` / `WindowSeconds`, default 300/60 s, 429 with `Retry-After`). It ignores `X-Forwarded-For`, and health and `/metrics` are exempt. Its own endpoints run before Ocelot.
- Required settings (Kafka bootstrap servers, base URLs of other services, store connection strings) have no `localhost` fallback in code: they are read at registration and fail startup with the key name. Local defaults live in `appsettings.json`, and compose overrides them.
- ingestion's write side (Dapper) opens one connection per DI scope from a shared `NpgsqlDataSource`; multi-table writes go through `IUnitOfWork`. A collection, its samples and its outbox rows commit in one transaction with deterministic ids (`ON CONFLICT DO NOTHING`), so a retried collection writes nothing twice. Its schema (`ingestion` section of `postgres/2-schema.sql`) is hand-written and idempotent: change it there, and keep it compatible with existing databases (`ADD COLUMN IF NOT EXISTS`).
- Integration tests of ingestion (`tests/.../Stack`), risk-catalog (`tests/.../Stack`) and reporting (`tests/.../Support/ReportingDatabase`) run the real `2-schema.sql` sections on Testcontainers and replace only calls to other services.
- The public MinIO images are no longer published; compose and the tests use `cgr.dev/chainguard/minio` pinned by digest (runs as uid 65532).
- Database bootstrap scripts are in `platform/init-db/{postgres,mongodb}`. The `risk_catalog`, `alert_orchestrator`, `channels` and `tenants_billing` sections of `postgres/2-schema.sql` are the idempotent scripts generated from each service's EF migrations (`dotnet ef migrations script --idempotent`); regenerate them after adding a migration instead of editing the SQL by hand. The `ingestion` and `reporting` sections are hand-written and idempotent. Migrations are never applied at application startup. Each service connects with its own least-privilege credentials: a `<service>_app` PostgreSQL role limited to its database (`postgres/4-service-roles.sh`, run by hand on an existing volume), its own MongoDB user, a MinIO user limited to ingestion's bucket (`platform/init-db/minio`, applied by the `minio-init` container on every start) and the Redis password (`REDIS_PASSWORD`). A new table needs no grant (default privileges cover tables `POSTGRES_USER` creates); a new service needs its role, password variable and connection string (`docs/operations/secret-rotation.md`).

## Claude Code automation

`.claude/` holds the project's Claude Code setup, documented in `docs/claude-code/README.md`:

- Hooks in `.claude/hooks/`, registered in `.claude/settings.json`:
  - `protect-files` asks before changing this file, the constitution, the RFC, `global.json`, `.claude/rules/`, the hooks or CI;
  - `validate-secrets` denies secrets in versioned files;
  - `validate-architecture` checks `.csproj` layer direction and cross-service references;
  - `validate-build` builds, format-checks and unit-tests the changed projects when a turn ends.
- Subagents in `.claude/agents/`: `architecture-reviewer`, `code-reviewer`, `security-auditor` and `test-engineer`.
- Skills in `.claude/skills/`: `create-microservice`, `create-entity`, `create-api-endpoint`, `cqrs-implementation`, `implement-multitenancy`, `create-kafka-consumer`, `test-generation` and `code-review`. The `code-review` skill replaces the bundled `/code-review` in this repository.
