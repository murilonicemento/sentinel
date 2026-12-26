# Backward Compatibility Rules

## Purpose

Prevent unintended breakage for existing consumers, integrations, data contracts, and infrastructure dependencies across Sentinel services.

## Compatibility Scope

The tables below were verified against the code, `platform/docker-compose.yml` and `platform/init-db` on 2026-12-23. Each service's `docs/services/*.md` has the details in its "Estado da implementação" section (index and verification dates in `docs/services/README.md`).

### Public APIs and External Integrations

Every service exposes its public contract under `/api/v1/<service>`; the older routes were deprecated until 2027-01-23 and removed early, on 2026-12-23 (`docs/adr/ADR-0007-api-versioning-and-deprecation.md`, X-28), together with the `/gateway/...` routes that led to them, and they answer 404. Internal callers read only the v1 bodies: the `TenantBillingGateway` copies expect `data.status` as text, and the `GeospatialClient` copies require the v1 envelope. ingestion reads tenants-billing's `GET /api/v1/tenants-billing/tenants/{tenantId}/quota` before each collection and blocks on `data.events.status = HardLimit` (ADR-0015): keep that field and its values compatible.

| Service               | API or Integration                                   | Purpose                                                       | Authentication / Configuration                                                                     |
| --------------------- | ---------------------------------------------------- | ------------------------------------------------------------- | -------------------------------------------------------------------------------------------------- |
| ingestion             | USGS Earthquake (`earthquake.usgs.gov`)              | Earthquake data (`fdsnws/event/1/query`)                      | No API key required; polling off unless `POLLING_EARTHQUAKE_ENABLED=true`                          |
| ingestion             | NASA FIRMS (`firms.modaps.eosdis.nasa.gov`)          | Fire detections (VIIRS S-NPP NRT CSV, FRP in MW)              | Map key in the request path, from `POLLING_FIRMS_MAP_KEY`                                          |
| ingestion             | NOAA NCEI CDO v2 (`ncei.noaa.gov/cdo-web/api/v2`)    | `Flood`, `Landslide`, `TemperatureAnomaly`, `HumidityAnomaly` | `token` header, from `POLLING_NOAA_TOKEN`                                                          |
| ingestion             | Stormglass v2 (`api.stormglass.io/v2/weather/point`) | `WindGust`, `Rainfall`, `PressureChange`                      | Raw key in the `Authorization` header, from `POLLING_STORMGLASS_API_KEY`                           |
| ingestion             | MinIO (S3)                                           | Raw payloads (`raw/{collectionId}.json`); bucket `sentinel-ingestion-service` | `MinIO:AccessKey` / `SecretKey`, from `MINIO_INGESTION_ACCESS_KEY` / `MINIO_INGESTION_SECRET_KEY` in compose (a user limited to the bucket, created by `minio-init`) |
| channels              | SendGrid                                             | Email delivery                                                | `SENDGRID_API_KEY`                                                                                 |
| channels              | Twilio                                               | SMS and WhatsApp delivery                                     | `TWILIO_ACCOUNT_SID` and `TWILIO_AUTH_TOKEN`                                                       |
| channels              | MQTT broker                                          | MQTT notification channel (`notifications/mqtt`)              | `ChannelsService:Providers:MQTT:Options` (local default `localhost:1883`)                         |
| channels              | HTTP Push and HTTP Siren                             | Custom push and siren providers                               | `localhost:5010/api/push`, `localhost:5011/api/siren`; `PUSH_API_KEY`, `SIREN_API_KEY`             |
| all APIs             | Keycloak 26.8.4 (realm `sentinel`, `platform/keycloak/realm-sentinel.json`) | Issues the RS256 user and service tokens (ADR-0020); the realm's roles, claims and clients are a contract with every API | Admin from `KEYCLOAK_ADMIN_*`; client secrets `<SERVICE>_CLIENT_SECRET` in `platform/.env` |
| geospatial, reporting | Elasticsearch 8.17.4                                 | `geospatial-events-v2` and `reporting-events` indices         | No authentication configured                                                                       |

Polling subscriptions (tenant, data source, area) live in `platform/config/ingestion-polling.json` (`docs/adr/ADR-0005-external-polling-and-region-identity.md`). Provider credentials never go in `appsettings*.json`.

### Database Schemas

PostgreSQL 15.5 is used, with one database per service, created by `platform/init-db/postgres/1-database.sql`. Each service connects with its own `<service>_app` role, limited to its database and to row reads and writes (`4-service-roles.sh`); `POSTGRES_USER` owns the tables and runs the schema scripts.

| Database           | Tables and Schema Notes                                                                                                                                                                  |
| ------------------ | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| ingestion          | `tenant`, `data_source`, `event_type_permission`, `data_collection`, `sensor_sample`, `outbox`. Hand-written, idempotent SQL in the `ingestion` section of `2-schema.sql` (Dapper, no EF). |
| risk_catalog       | `users`, `event_type`, `severity`, `severity_criterion`, `idf_curve`, `regional_parameter` (unique `region_code`), `risk_matrix`                                                         |
| alert_orchestrator | `alert_windows`, `alert_signals`, `outbox_messages` (transactional outbox since ADR-0014; sent rows deleted after `Outbox:RetentionDays`)                                                  |
| channels           | `delivery_attempts`                                                                                                                                                                      |
| tenants_billing    | `tenants`, `plans`, `tenant_usage`, `recorded_usage_events`, `outbox_messages` (transactional outbox since ADR-0014; sent rows deleted after `Outbox:RetentionDays`)                       |
| reporting          | `reporting_events` (source of truth since ADR-0013, unique `event_id`), `reporting_event_audits` (`message_partition`, `message_offset`). Hand-written, idempotent SQL in the `reporting` section of `2-schema.sql` (Npgsql, no EF). |

The `risk_catalog`, `alert_orchestrator`, `channels` and `tenants_billing` sections of `platform/init-db/postgres/2-schema.sql` are generated from the EF Core migrations (`dotnet ef migrations script --idempotent`) and must be regenerated after a migration. The `ingestion` and `reporting` sections are hand-written. The integration tests of ingestion, risk-catalog and reporting run their sections on PostgreSQL 15.5.

**MongoDB 7**

- **ingestion (read):** `climaticEvents` and `disasterEvents` (unique indexes on `EventId`), written by the pipeline and read by v1. The frozen legacy routes read `events`, which nothing writes.
- **risk-evaluation:** `RiskEvaluations` (exact `double` coordinates; documents stored before RE-18 hold whole-degree integers and stay readable), `RiskModels`, `RiskFactors`, `CatalogVersions` and `CatalogSnapshots`.
- **audit-compliance:** `AuditComplianceDatabase` with `auditRecords` (append-only, unique index on `SourceService` + `EventId`), `auditExports`, and the GridFS bucket `auditExportFiles`. The custom role `auditComplianceApp` denies `update`/`remove` on `auditRecords`. Index and role definitions live in `platform/init-db/mongodb` and `MongoIndexInitializer`.

**Redis 7** (one ACL user per service, `REDIS_<SERVICE>_PASSWORD`, limited to the key prefixes below by `platform/init-db/redis/start.sh`; the `default` user with `REDIS_PASSWORD` is for operators). A new key prefix needs its pattern in that script, or the service gets `NOPERM`. Service users may not run `SCAN` or `RANDOMKEY` (Redis does not filter them by key pattern), so caches invalidate by generation, never by listing keys.

- **ingestion:** Deduplication claims `ing:{tenant}:{dataSource}:{yyyyMMddHHmmss}` (HTTP collections) and `ing:{tenant}:{dataSource}:src:{providerEventId}` (polled readings), with a lease while processing and a TTL after it.
- **risk-catalog:** Read cache (event types, severity criteria, risk matrices, IDF curves, regional parameters; TTL of 1 hour) under `risk-catalog:cache:v2:{generations}:{logical key}`, where `{generations}` holds the counter `risk-catalog:generation:{prefix}` of every prefix of the logical key; invalidating a `<prefix>:*` pattern increments its counter. The older unprefixed keys (`risk-matrix:...`, `idf-curve:...`) are no longer read and expire within the hour.
- **risk-evaluation:** Recent scores by exact position under `risk:score:v3:{generation}:{latitude}:{longitude}` (TTL of 5 minutes; each `risk-catalog-published` increments `risk:score:generation`; the older `v2` and whole-degree keys expire on their own), and consumption claims `risk-evaluation:consumed:v1:{key}`.
- **alert-orchestrator:** Idempotency claims `alert-orchestrator:idempotency:v2:{eventId}`. `DistributedAlertCooldownService` (15 min per `(region, riskType, tenantId)`) is registered but no handler calls it, so no cooldown key is written today (verified 2026-12-26).
- **channels:** Tenant settings under `ChannelsService:TenantSettings:{tenantId}`, with a TTL of 300 seconds.
- **reporting:** `reporting:events:{tenantId}` (TTL of 5 minutes, deleted on each new event of the tenant) and `reporting:event:{tenantId}:{eventId}` (TTL of 10 minutes). Derived from PostgreSQL (ADR-0013).

**Elasticsearch**

- `geospatial-events-v2` (`Elasticsearch:DefaultIndex`): Geospatial operations and consumed sensor events, with an explicit mapping (`mainPoint` geo_point, `tenantId` keyword) created by the service; searches filter on `tenantId` (GEO-16). The older `geospatial-events` index (dynamic mapping, no tenant) was no longer read and was deleted on 2026-12-26 (X-37; `DELETE /geospatial-events` on an environment that still has it).
- `reporting-events`: Derived projection of the `reporting_events` table (ADR-0013); it can be rebuilt from PostgreSQL.

### Events and Messages

Producers and consumers were verified in the code. A topic with no producer or no consumer is a known integration gap (X-24 in `docs/compliance/services-validation.md`), not proof that the topic is unused: keep it until the gap is resolved.

The broker enforces this table (ADR-0021): each service is a SASL/SCRAM user whose ACLs in `platform/init-db/kafka/acls.sh` (written to ZooKeeper before the broker starts) allow reading the topics it consumes (with its consumer groups) and writing the topics it produces, and nothing else. Treat the Kafka user names, the consumer group names and the ACL script as compatibility-sensitive: renaming a group or moving a producer to another topic without updating the ACLs fails with `GROUP_AUTHORIZATION_FAILED` / `TOPIC_AUTHORIZATION_FAILED`.

| Topic                                                       | Producer                                                                | Consumer                       | Payload                                                                                                                                  |
| ----------------------------------------------------------- | ----------------------------------------------------------------------- | ------------------------------ | ---------------------------------------------------------------------------------------------------------------------------------------- |
| `disaster-event-detected` / `climatic-event-detected`       | ingestion outbox (`{domain}-event-detected`)                            | risk-evaluation, geospatial (ADR-0012) | `SensorEventDetected { CollectionId, EventType, Intensity, Latitude, Longitude, CollectedAt, EventId, TenantId }` (`TenantId` since ADR-0008; absent in older messages) |
| `risk-catalog-published`                                    | risk-catalog                                                            | risk-evaluation                | `{ Version: int, Notes, PublishedAt, PublishedBy }`                                                                                      |
| `risk-updated` (`Kafka:RiskUpdatedTopic`)                   | risk-evaluation (ADR-0008), keyed `{tenant}:{region}`                   | alert-orchestrator             | `RiskUpdatedEvent { EventId, Region, RiskType, RiskScore, TenantId, Timestamp, Metadata }`; `Region` is the catalog `regionCode`, `TenantId` is required |
| `alert-orchestrator-events`                                 | alert-orchestrator (outbox, ADR-0014)                                   | None (output topic by decision, ADR-0012) | `AlertWindowOpened`, `AlertTriggered`, `AlertConfirmed`, `AlertEscalated`, `AlertClosed`, `AlertWindowExpired`                           |
| `alert-commands`                                            | alert-orchestrator (outbox, ADR-0014)                                   | channels (ADR-0008)            | `TriggerAlertCommand` (PascalCase, `EscalationLevel` as a number, `TenantId` required by channels)                                      |
| `notification-events` / `notification-events-dlq`           | channels (reprocessing endpoint) / channels (undelivered notifications, including alert commands) | channels / None | `NotificationEvent { EventId, TenantId, UserId, EventType, CorrelationId, PriorityEnum, Message, Channels, FallbackEnabled, Metadata }` |
| `tenants-billing-events`                                    | tenants-billing (outbox, ADR-0014)                                      | None (output topic by decision, ADR-0012) | `TenantCreated`, `PlanCreated`, `PlanPolicyUpdated`, `TenantQuotaSoftLimitReached`, `TenantQuotaHardLimitReached`, `TenantSuspended`, `TenantReactivated`, `TenantCanceled` |
| `tenant-usage-events` and its `-dlq` and `-replay` topics   | ingestion (outbox), alert-orchestrator (outbox, ADR-0014), channels (ADR-0009); `ApiRequests` from ingestion, alert-orchestrator, channels, reporting, tenants-billing and audit-compliance (ADR-0016); the `-dlq` and `-replay` topics are written by tenants-billing | tenants-billing                | `TenantUsageEvent { TenantId, EventsConsumed, AlertsTriggered, ApiRequests, ChannelUsage, EventId }` (deterministic `EventId`, counted once) |
| `reporting-events`                                          | alert-orchestrator (`AlertTriggered`, outbox since ADR-0014), channels (`NotificationSent` / `NotificationFailed`) (ADR-0010) | reporting                      | `ReportingEventEnvelope { EventId, EventType, TenantId, Region, Severity, Channel, RiskScore, Status, Timestamp, Source }`; `Channel` also accepts `whatsapp`, `mqtt`, `siren` and `none` since ADR-0010 |
| `reporting-events-dead-letter` / `reporting-events-replay`  | reporting                                                               | reporting / reporting          | Dead-letter envelope / replay wrapper `{ sourceTopic, reprocessedBy, replayRequested, requestedAtUtc, originalPayload }` (REP-09)        |
| `audit-events` and its `-replay` topic                      | tenants-billing (`TenantCreated`, `TenantUpdated`, `PlanCreated`, keyed by tenant, ADR-0011; outbox, ADR-0014), alert-orchestrator (`AlertConfirmed`) and ingestion (`DataSourceRegistered`, no key) through their outbox; risk-catalog (`RiskCatalogChanged`, `RiskCatalogPublished`), risk-evaluation (`RiskModelUpdated`), channels and reporting (`DeadLetterReprocessed`) directly (ADR-0019) | audit-compliance               | `AuditEventEnvelope` v1 `{ EventId, EventType, EventVersion, SourceService, OccurredAt, TenantId, CorrelationId, CausationId, Action, Actor, Resource, Metadata, BeforeState, AfterState }` |
| `audit-events-dlq`                                          | audit-compliance                                                        | None                           | `DeadLetterEnvelope { OriginalTopic, Partition, Offset, Key, Payload, ErrorCode, ErrorReason, FailedAt, ConsumerGroup }`                 |
| `<service>-dead-letter`, `geospatial-dead-letter`           | each consuming service (ADR-0003)                                       | None                           | `DeadLetterEnvelope`                                                                                                                     |

### Shared Libraries

The technical libraries in `libs/` (ADR-0017) are shared by `ProjectReference`: `Sentinel.Messaging` (`KafkaTracing`, the `Sentinel.Messaging` activity source and meter, `KafkaClientSecurity` and its `KafkaSecurity:Username` / `Password` / `Mechanism` / `CaLocation` settings, the reliability kit and its `DeadLetterEnvelope`, and the `sentinel-replay-group` / `sentinel-replay-of` headers of a dead-letter replay, read by `tools/src/Sentinel.DeadLetterReplay` as well), `Sentinel.Metering` (+ `.Abstractions`, `.AspNetCore`; the `ApiRequestMetering:*` settings and the `TenantUsageEvent` sample), `Sentinel.Security` (the `ServiceToken:TokenEndpoint` / `ClientId` / `ClientSecret` settings), `Sentinel.Security.AspNetCore` (the `Jwt:Issuer` / `Audience` / `MetadataAddress` / `RequireHttpsMetadata` settings and the `sub`, `role`, `tenant_id`, `azp` and `sentinel_principal` claims, ADR-0020), `Sentinel.Observability.AspNetCore` (`Loki:Url`, `OpenTelemetry:OtlpEndpoint`, `/health/*` and `/metrics`) `Sentinel.Http.AspNetCore` (the `Deprecation`/`Sunset`/`Link` headers and the pagination limits) and `Sentinel.Auditing` (+ `.Abstractions`, `.AspNetCore`; the `audit-events` envelope v1 and the `Kafka:AuditTopic` setting, ADR-0019). A change to a lib reaches every service that uses it in the same deployment, so treat its configuration keys, activity sources, metric names, headers and payloads as compatibility-sensitive. Code that depends on each service's error codes, roles or schemas (roles, policies and `TenantAccessEvaluator`, `ApiProblems`, `TenantBillingGateway`, the outbox) is still copied and must be kept in sync across services.

## Rules

- Identify affected consumers and integrations before changing public contracts, database schemas, event payloads, or externally consumed configuration.
- Treat API contracts, event schemas, database schemas, cache key formats, and third-party integration requirements as compatibility-sensitive interfaces.
- Avoid removing or renaming public fields, event properties, database columns, topics, configuration keys, or cache keys without a migration plan.
- Prefer additive changes when feasible.
- Evaluate whether adding fields or enum values could break consumers that use strict schema validation or exhaustive enum handling.
- Preserve existing event semantics, including field meanings, units, timestamps, identifiers, and tenant context.
- Do not assume that all producers and consumers are deployed simultaneously or run the same application version.
- Consider mixed application versions during deployments and rolling upgrades.
- Maintain compatibility with existing persisted data and queued messages during migrations.
- Treat changes to database migrations, indexes, constraints, serialization formats, and cache key conventions as potential compatibility risks.
- Treat changes to external API versions, authentication requirements, rate limits, and provider-specific payloads as integration risks.
- Update affected documentation, configuration examples, contract tests, and migration instructions when a contract changes.
- Verify undocumented or unconfirmed producers and consumers before modifying related topics or payloads.
- Do not assume that an integration, topic, table, or configuration entry is unused solely because its consumer or producer has not been identified.

## Migration Strategy

### Compatibility Window

- **Public APIs:** Use the deprecation period defined by the team, currently proposed as 90 days.
- **Internal APIs and events:** Maintain compatibility throughout the gradual rollout until the relevant consumers have been migrated.
- **Messages already in queues:** Ensure they remain processable during the transition, including retained messages and dead-letter queues.

### Deprecation Policy

Assign an owner to each deprecation, document the replacement, and specify the planned removal date. For public APIs, use the default 90-day deprecation period unless an exception is approved. For internal topics, removal must also depend on confirmation that consumers have migrated and pending messages have been handled.

### Rollout and Rollback Strategy

Use an expand-and-contract approach for potentially breaking changes:

1. **Expand:** Add the new field or behavior without removing the existing one.
2. **Migrate:** Update consumers to accept the new format.
3. **Switch:** Start relying on the new field or behavior.
4. **Contract:** Remove the old format only after confirming that no remaining consumer depends on it.

### Database Schema Migration Strategy

Use gradual database migrations. For example, when replacing `name` with `display_name`:

1. Add `display_name` while keeping `name`.
2. Update the application to read and write both fields compatibly.
3. Migrate existing data.
4. Confirm that no active application version depends on `name`.
5. Remove `name` in a subsequent migration.

### Event and Message Schema Evolution Strategy

Prefer additive changes, preserve the meaning of existing fields, and define explicit serialization and event evolution rules. Test old, new, and invalid messages. Also account for messages retained in queues, retries, and dead-letter queues.

### Cache Key and Cached Data Migration Strategy

- Temporarily support both key formats when necessary.
- Read from the old key and write to the new format during the transition.
- Use a versioned prefix, such as `v2`, to separate incompatible formats.
- Allow cached data to expire naturally when discarding the old data is safe.

### External Provider API Upgrade Strategy

- Encapsulate each integration in a dedicated client or adapter.
- Validate incoming data formats before processing responses.
- Create tests using representative examples of external responses.
- Keep credentials out of source code and version-controlled configuration files.
- Update an integration only after reviewing the provider documentation and testing the new contract.
- Handle timeouts, transient failures, and invalid responses.
- When possible, support a gradual migration between provider API versions.

### Configuration and Secret Rotation Strategy

1. Create a new credential.
2. Update the service to use the new credential.
3. Verify that requests succeed.
4. Revoke the old credential.
5. Confirm that no service is still using the old key.

## Validation

### Contract Tests

Create tests for the most important HTTP and event contracts first. There is no need to test everything at once.

### API Compatibility Checks

Each service's OpenAPI document is versioned in `docs/openapi/<service>.v1.json` and compared in its `OpenApiContractTests` integration test, which runs in the CI test job (ADR-0018). The test reports removed operations, success statuses, parameters, request bodies and response properties, newly required request parameters and properties, changed types and request enum values that are no longer accepted. Regenerating the file (`SENTINEL_UPDATE_OPENAPI=1`) accepts the change, so review its diff as a contract change. A dedicated tool such as oasdiff can replace the comparison later.

### Event Schema Compatibility Checks

Keep event examples or schemas in a version-controlled location and validate changes before approving them. If Sentinel adopts a schema registry in the future, evaluate its compatibility policies.

### Database Migration Validation

Use automated tests to validate migrations against a representative schema, inspect the resulting data, and verify relevant constraints. Apply this validation to both EF Core migrations and manual SQL scripts.

### Backward Compatibility Tests for Mixed Application Versions

For significant changes to inter-service contracts, test combinations of versions that could realistically coexist during a rollout. There is no need to test every mathematically possible combination, as that would become a project of its own.

### Integration Tests for External Providers

Use mocked responses for frequent and predictable tests. Reserve real provider checks for appropriate scenarios because they may depend on network access, credentials, usage limits, and external availability.

### Rollback Validation

Test rollback to the previous version for high-risk changes. Prefer schema changes that allow temporary coexistence between application versions, and document any irreversible changes or changes that require a specific recovery procedure.

### Required Automated Checks in CI

Start with the build, existing tests, OpenAPI validation, and critical tenant isolation tests. Add API, event, and database compatibility checks as the contracts become formalized.
