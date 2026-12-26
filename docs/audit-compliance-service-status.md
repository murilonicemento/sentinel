# Audit & Compliance Service — Estado da Implementação

Serviço: `services/audit-compliance` (projetos `AuditCompliance.*`, registrados na `Sentinel.sln`).
Especificação: `docs/services/Compliance-Audit.md`. Decisões: `docs/adr/ADR-0001-audit-compliance-service.md`.
Estado verificado no código em 2026-12-23.

## Implementado

| Área | Situação |
| --- | --- |
| Domínio | `AuditRecord`, imutável, com invariantes de catálogo, versão, origem, timestamps e limites. `AuditExport` com transições de estado e expiração. |
| Ingestão | Consumidor Kafka de `audit-events` e `audit-events-replay`. Confirma o offset só após a persistência ou após a publicação confirmada no dead-letter. |
| Idempotência | Índice único `(SourceService, EventId)`, verificado com entregas concorrentes e duplicadas. |
| Falhas | Até 3 tentativas com backoff exponencial e jitter. Se o armazenamento continuar indisponível, o consumo pausa sem confirmar a mensagem. Mensagens inválidas vão para `audit-events-dlq`. |
| Minimização | Mascara chaves sensíveis e aplica limites de estrutura e tamanho em `metadata`, `beforeState` e `afterState`. |
| Integridade | Hash SHA-256 por registro, verificado na leitura (`integrityVerified`). Papel MongoDB sem `update`/`remove` em `auditRecords`. |
| API | Consulta paginada e filtrada, detalhe por id, exportações assíncronas CSV/JSON com download auditado. |
| Segurança | JWT Bearer, papéis `Audit.*`, validação de `X-Tenant-Id` contra as claims `tenant_id` e rate limiting por identidade (`429` com `Retry-After`). |
| Erros | RFC 9457 Problem Details com as extensões `code` e `traceId`. |
| Observabilidade | Serilog (console e Loki), métricas OpenTelemetry em `/metrics`, traces exportados por OTLP ao Tempo (ADR-0004) com propagação de `traceparent` vindo do Kafka, health checks `/health/live`, `/health/ready` e `/health`. Alerta "audit-compliance: mensagens no DLQ" e painéis de dead-letter e falhas de processamento no dashboard de mensageria (ADR-0006). |
| Medição de requisições | Cada requisição de usuário bem-sucedida a `/api/v1/audit-compliance` conta para o tenant do `X-Tenant-Id` validado e sai em `tenant-usage-events`, somada por tenant a cada minuto (ADR-0016). O escopo `platform` não é medido. |
| Produtores | tenants-billing (`TenantCreated`, `TenantUpdated`, `PlanCreated`), alert-orchestrator (`AlertConfirmed`) e ingestion (`DataSourceRegistered`) pelo outbox transacional; risk-catalog (`RiskCatalogChanged`, `RiskCatalogPublished`), risk-evaluation (`RiskModelUpdated`), channels e reporting (`DeadLetterReprocessed`) direto no Kafka depois de gravar (ADR-0011, ADR-0019). O envelope e o ator vêm de `libs/src/Sentinel.Auditing*`. |
| Escopo de plataforma | `X-Tenant-Id: platform` consulta, detalha e exporta os registros sem tenant; só `Audit.Admin` (ADR-0019). `Platform.Read` consulta e detalha, sem exportar (ADR-0022). |
| Plataforma | Serviço no `docker-compose` (porta 7007), tópicos no `kafka-init`, usuário, papel e índices em `platform/init-db/mongodb`, job no Prometheus e rotas no `api-gateway`. |

## Não implementado / pendente

- **Perda possível nos produtores sem outbox** (risk-catalog, risk-evaluation, channels e reporting): se a publicação da auditoria falhar, a requisição responde erro com a mudança já gravada e o registro não existe (ADR-0019).
- geospatial e api-gateway não publicam; coletas e envio de notificações não são auditados, por decisão (ADR-0019).
- Retenção, arquivamento e eliminação de registros (aguardam definição de política).
- Encadeamento de hashes, assinaturas ou armazenamento imutável contra adulteração privilegiada.
- Autenticação dos produtores no Kafka (SASL/ACL).
- Dashboard próprio do serviço com ingestão, lag e exportações (hoje só o DLQ e as falhas aparecem, no dashboard de mensageria).
- Testes de carga. O contrato HTTP é verificado contra `docs/openapi/audit-compliance.v1.json` (ADR-0018); os contratos de evento ainda não têm checagem automática de compatibilidade.

## Contrato do evento (v1)

Publicar em `audit-events`, com a chave da mensagem recomendada igual ao `tenantId`:

```json
{
  "eventId": "8f0c5d1e-1b7a-4c8e-9a51-2f4a5c7e9b10",
  "eventType": "PlanChanged",
  "eventVersion": 1,
  "sourceService": "tenants-billing",
  "occurredAt": "2026-10-24T12:00:00Z",
  "tenantId": "00000000-0000-0000-0000-000000000001",
  "correlationId": "4bf92f3577b34da6a3ce929d0e0e4736",
  "causationId": "cmd-123",
  "action": "plan.change",
  "actor": { "type": "User", "id": "user-42" },
  "resource": { "type": "Tenant", "id": "00000000-0000-0000-0000-000000000001" },
  "metadata": { "fromPlan": "basic", "toPlan": "pro" },
  "beforeState": { "planId": "basic" },
  "afterState": { "planId": "pro" }
}
```

- Os campos `eventId`, `eventType`, `eventVersion`, `sourceService` e `occurredAt` são obrigatórios. `sourceService` deve estar em kebab-case.
- `eventType` precisa ser um dos tipos do catálogo: `TenantCreated`, `TenantUpdated`, `PlanChanged`, `AlertTriggered`, `AlertDispatched`, `NotificationSent`, `NotificationFailed`, `RiskUpdated`, `PlanCreated`, `RiskCatalogChanged`, `RiskCatalogPublished`, `RiskModelUpdated`, `DataSourceRegistered`, `AlertConfirmed` ou `DeadLetterReprocessed`. `AuditExportRequested` e `AuditExportDownloaded` são emitidos pelo próprio serviço.
- `actor.type` aceita `User`, `Service` ou `System`.
- `metadata`, `beforeState` e `afterState` precisam ser objetos JSON.
- Um cabeçalho `traceparent` (W3C) na mensagem é usado como pai do span de ingestão.

Códigos de rejeição enviados ao dead-letter: `MALFORMED_MESSAGE`, `MISSING_REQUIRED_FIELD`, `INVALID_EVENT_ID`, `UNKNOWN_EVENT_TYPE`, `UNSUPPORTED_EVENT_VERSION`, `INVALID_SOURCE_SERVICE`, `INVALID_TIMESTAMP`, `INVALID_ACTOR`, `INVALID_RESOURCE`, `INVALID_FIELD`, `PAYLOAD_LIMIT_EXCEEDED` e `UNEXPECTED_PROCESSING_ERROR`.

## API

Base: `/api/v1/audit-compliance`. Todas as rotas exigem `Authorization: Bearer <jwt>` e `X-Tenant-Id`: o UUID de um tenant das claims `tenant_id`, ou `platform` para os registros sem tenant (só `Audit.Admin`). Nas rotas `/records`, `Platform.Read` aceita qualquer tenant e `platform`; nas exportações, não (ADR-0022).

| Método | Rota | Papel | Respostas |
| --- | --- | --- | --- |
| GET | `/records` | `Audit.Read` ou `Platform.Read` | 200, 400, 401, 403, 429 |
| GET | `/records/{id}` | `Audit.Read` ou `Platform.Read` (estados exigem também `Audit.Sensitive`) | 200, 400, 401, 403, 404, 429 |
| POST | `/exports` | `Audit.Export` | 202 (`Location`), 400, 401, 403, 422, 429 |
| GET | `/exports/{id}` | `Audit.Export` | 200, 400, 401, 403, 404, 429 |
| GET | `/exports/{id}/download` | `Audit.Export` | 200 (arquivo), 400, 401, 403, 404, 409, 410, 429 |

Regras de consulta e exportação:

- `from` (inclusivo) e `to` (exclusivo) são obrigatórios, no formato ISO 8601 com offset. O intervalo máximo é de 90 dias para consulta e 366 dias para exportação.
- Paginação com `page` (a partir de 1, padrão 1) e `pageSize` (padrão 10, máximo 50). Parâmetros inválidos são rejeitados com `400`.
- Ordenação com `sortBy` (`occurredAt`, que é o padrão, ou `recordedAt`) e `sortDirection` (`desc`, que é o padrão, ou `asc`), usando o `Id` como desempate.
- Filtros disponíveis: `eventType`, `actorId`, `sourceService`, `resourceType`, `resourceId` e `correlationId`.
- Exportação: o corpo é `{ "format": "csv" | "json", "from", "to", ...filtros }`.

Códigos de erro (`code`): `VALIDATION_ERROR`, `AUTHENTICATION_REQUIRED`, `ACCESS_DENIED`, `TENANT_CONTEXT_REQUIRED`, `INVALID_TENANT_CONTEXT`, `TENANT_ACCESS_DENIED`, `PLATFORM_ACCESS_DENIED`, `RESOURCE_NOT_FOUND`, `EXPORT_NOT_READY`, `EXPORT_FAILED`, `EXPORT_EXPIRED`, `EXPORT_LIMIT_EXCEEDED`, `RATE_LIMIT_EXCEEDED` e `INTERNAL_ERROR`.

## Configuração

| Chave | Obrigatória | Padrão | Observação |
| --- | --- | --- | --- |
| `MongoDb:ConnectionString` | sim | — | Segredo. Use User Secrets ou variável de ambiente. |
| `MongoDb:DatabaseName` | não | `AuditComplianceDatabase` | |
| `MongoDb:EnsureIndexesOnStartup` | não | `false` (`true` em Development) | Em produção, use o script de `init-db`. |
| `MongoDb:ServerSelectionTimeoutSeconds` / `SocketTimeoutSeconds` | não | 5 / 30 | |
| `Jwt:Issuer` / `Jwt:Audience` | sim | `http://localhost:8081/realms/sentinel` / `sentinel` | Emissor e audiência dos tokens do Keycloak (ADR-0020). |
| `Jwt:MetadataAddress` | sim | discovery do realm `sentinel` | De onde vêm as chaves públicas (JWKS). |
| `Jwt:RequireHttpsMetadata` | não | `true` (`false` em Development e no compose) | |
| `Kafka:BootstrapServers` | sim | `localhost:9093` | |
| `Kafka:ConsumerEnabled` | não | `true` | |
| `Kafka:ConsumerGroupId` | não | `audit-compliance-group` | |
| `Kafka:AuditEventsTopic` / `ReplayTopic` / `DeadLetterTopic` | não | `audit-events` / `audit-events-replay` / `audit-events-dlq` | |
| `Kafka:MaxProcessingAttempts` | não | 3 | Aceita de 1 a 3. |
| `Kafka:InitialRetryDelayMilliseconds` | não | 500 | |
| `Kafka:StorageUnavailablePauseSeconds` | não | 30 | |
| `ApiRequestMetering:Topic` | sim | `tenant-usage-events` | Requisições de API por tenant (ADR-0016). |
| `ApiRequestMetering:FlushIntervalSeconds` | não | 60 | Intervalo de publicação da contagem. |
| `AuditQuery:MaxQueryRangeDays` / `MaxExportRangeDays` | não | 90 / 366 | |
| `Exports:WorkerEnabled` | não | `true` | |
| `Exports:MaxRecords` | não | 10000 | |
| `Exports:FileExpirationHours` | não | 24 | |
| `Exports:ProcessingLeaseMinutes` | não | 10 | |
| `Exports:MaxProcessingAttempts` | não | 3 | |
| `Exports:PollIntervalSeconds` | não | 10 | |
| `RateLimiting:QueriesPerMinute` / `ExportsPerMinute` | não | 120 / 10 | Por identidade (`sub`). |

As opções são validadas na inicialização (`ValidateOnStart`), e um valor ausente ou inválido impede o serviço de subir.

## Execução local

```bash
# Segredos locais (não versionados)
dotnet user-secrets --project services/audit-compliance/src/AuditCompliance.Api set "MongoDb:ConnectionString" "mongodb://audit_compliance_app:<senha>@localhost:27017/AuditComplianceDatabase?authSource=AuditComplianceDatabase"

dotnet run --project services/audit-compliance/src/AuditCompliance.Api

# Ou via compose: defina AUDIT_COMPLIANCE_DB_PASSWORD e as variáveis do Keycloak em platform/.env
docker compose -f platform/docker-compose.yml up -d keycloak audit-compliance
```

O usuário `audit_compliance_app` e os índices são criados pelos scripts de `platform/init-db/mongodb`, que só rodam quando o volume do MongoDB é novo. Em um volume existente, execute os blocos "Audit & Compliance" de `1-database.js` e `2-schema.js` manualmente, com o usuário root.

## Procedimentos operacionais

- **Reprocessar mensagens do dead-letter:** depois de corrigir a causa, rode `tools/src/Sentinel.DeadLetterReplay` com `--dead-letter-topic audit-events-dlq --target-topic audit-events-replay` (`docs/operations/dead-letter-replay.md`); ele republica o `payload` de cada mensagem. O processamento é idempotente, então reenviar um evento já gravado não gera duplicata.
- **Armazenamento indisponível:** o consumidor para de avançar o offset, registra erros (`audit_processing_failures`) e retoma sozinho quando o MongoDB volta. Acompanhe o lag do grupo `audit-compliance-group`.
- **Verificação de integridade:** `GET /records/{id}` retorna `integrityVerified`. Um valor `false` indica que o registro mudou depois da ingestão e deve ser tratado como incidente de segurança.

Métricas: `audit_events_received`, `audit_events_persisted`, `audit_events_duplicated`, `audit_events_rejected{reason}`, `audit_events_dead_lettered{reason}`, `audit_processing_failures{stage}`, `audit_fields_redacted`, `audit_ingestion_lag_seconds`, `audit_message_age_seconds`, `audit_export_duration_seconds`, `audit_export_records` e `audit_exports_failed{reason}`, além das métricas HTTP do ASP.NET Core.

## Testes

```bash
dotnet test services/audit-compliance/tests/AuditCompliance.UnitTests
dotnet test services/audit-compliance/tests/AuditCompliance.IntegrationTests   # requer Docker (Testcontainers: MongoDB 7 e Kafka)
```

Os testes de integração cobrem:

- autenticação e autorização, incluindo isolamento entre tenants;
- validação de parâmetros e formato Problem Details;
- deduplicação concorrente;
- detecção de adulteração;
- fluxo completo de exportação CSV/JSON com autoauditoria;
- pipeline Kafka (entrega duplicada, dead-letter e replay);
- recuperação após indisponibilidade do MongoDB, sem perda de mensagem.
