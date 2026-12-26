# Architecture Decision Records

Decisões de arquitetura do Sentinel. Cada ADR registra o contexto, a decisão, as alternativas e as consequências, e
não é reescrito depois: mudanças posteriores entram numa seção "Atualizações posteriores" ou num ADR novo que o supera.

## Índice

| ADR | Decisão | Data | Status | Relacionados |
| --- | --- | --- | --- | --- |
| [0001](ADR-0001-audit-compliance-service.md) | Implementação inicial do audit-compliance: envelope v1, persistência append-only em MongoDB, consultas e exportações | 2026-10-24 | Aceito | Atualizado por 0007, 0011 e 0019 |
| [0002](ADR-0002-service-authentication.md) | JWT HS256 para usuários e tokens de serviço por chamador (`Jwt:TrustedServices`), papéis e tenant por claim | 2026-10-24 | Aceito; seções 1, 3 e 7 substituídas por 0020 | 0001 |
| [0003](ADR-0003-message-consumption-reliability.md) | Consumo Kafka confiável: commit após tratar, 3 tentativas, dead-letter por serviço | 2026-10-26 | Aceito | 0001 |
| [0004](ADR-0004-platform-observability.md) | Serilog → Loki, OpenTelemetry → Tempo, Prometheus e health checks em todos os serviços | 2026-10-27 | Aceito | 0003 |
| [0005](ADR-0005-external-polling-and-region-identity.md) | Polling de fontes externas por assinatura de tenant e `regionCode` como identidade de região | 2026-10-29 | Aceito | 0003, 0004 |
| [0006](ADR-0006-alerts-and-dashboards.md) | Alertas e dashboards do Grafana provisionados por arquivo | 2026-10-29 | Aceito | 0003, 0004, 0005 |
| [0007](ADR-0007-api-versioning-and-deprecation.md) | Contrato público em `/api/v1/<serviço>`; rotas antigas congeladas e depreciadas até 2027-01-23 e removidas depois | 2026-10-29 | Aceito | 0005 |
| [0008](ADR-0008-event-pipeline-contracts.md) | Contratos do pipeline sensor → risco → alerta → entrega (`risk-updated`, `alert-commands`) | 2026-11-01 | Aceito | Complementado por 0009 a 0012 |
| [0009](ADR-0009-tenant-usage-metering.md) | Medição de uso por tenant em `tenant-usage-events`, com `EventId` determinístico | 2026-11-02 | Aceito | 0003, 0008 |
| [0010](ADR-0010-reporting-event-feed.md) | Alimentação do reporting em `reporting-events` | 2026-11-02 | Aceito | 0008, 0009 |
| [0011](ADR-0011-tenant-administration-audit.md) | Auditoria de `TenantCreated` e `TenantUpdated` em `audit-events` | 2026-11-02 | Aceito | 0001, 0002, 0010; ampliado por 0019 |
| [0012](ADR-0012-remaining-pipeline-topics.md) | Destino dos tópicos restantes: depreciações até 2027-01-31 (removidas depois) e tópicos de saída por decisão | 2026-11-02 | Aceito | 0007 a 0011 |
| [0013](ADR-0013-reporting-persistence.md) | PostgreSQL como fonte de verdade do reporting; Elasticsearch e Redis derivados | 2026-11-28 | Aceito | 0003, 0010 |
| [0014](ADR-0014-transactional-outbox-producers.md) | Transactional outbox nos produtores com EF Core (alert-orchestrator e tenants-billing; channels dispensado) | 2026-12-23 | Aceito | 0003, 0008 a 0011 |
| [0015](ADR-0015-ingestion-quota-enforcement.md) | Bloqueio por quota só na ingestão, pelo recurso de eventos | 2026-12-23 | Aceito | 0002, 0009, 0014 |
| [0016](ADR-0016-api-request-metering.md) | Medição de requisições de API por tenant em cada API | 2026-12-23 | Aceito | 0002, 0009, 0015 |
| [0017](ADR-0017-shared-technical-libraries.md) | Bibliotecas técnicas compartilhadas em `libs/`, por ProjectReference, só com código técnico e regras de camada | 2026-12-23 | Aceito | 0003, 0004, 0016 |
| [0018](ADR-0018-openapi-contract-verification.md) | Exemplos no OpenAPI (gerados e à mão) e contrato HTTP versionado em `docs/openapi`, verificado num teste por serviço | 2026-12-23 | Aceito | 0007, 0017 |
| [0019](ADR-0019-platform-configuration-audit.md) | Auditoria das ações de configuração e humanas dos demais serviços, envelope em `Sentinel.Auditing` e escopo `platform` no audit-compliance | 2026-12-23 | Aceito | 0001, 0002, 0011, 0014, 0017 |
| [0020](ADR-0020-identity-provider.md) | Keycloak como provedor de identidade: tokens RS256 validados pelo discovery (`Sentinel.Security.AspNetCore`) e client credentials entre serviços, sem HS256 | 2026-12-23 | Aceito | 0001, 0002, 0017, 0019 |
| [0021](ADR-0021-kafka-authentication-and-acls.md) | Kafka com SASL/SCRAM-SHA-512, um usuário por serviço e ACLs por tópico e grupo; credenciais aplicadas por `KafkaClientSecurity` (`Sentinel.Messaging`) | 2026-12-25 | Aceito | 0002, 0003, 0012, 0017, 0020 |
| [0022](ADR-0022-platform-read-role.md) | Papel `Platform.Read`: leitura de todos os tenants, sem escrita | 2026-12-26 | Proposto | 0002, 0016, 0017, 0019, 0020 |

## Status

Os ADRs 0001 a 0014 foram aceitos em 2026-12-23 pelo responsável pela arquitetura, Murilo (`murilonicemento`). Um
ADR novo nasce como **Proposto** e passa a **Aceito** quando aprovado, com a data e o responsável no cabeçalho e nesta
tabela. Um ADR substituído passa a **Substituído por ADR-NNNN**; um ADR que só recebeu ajustes ganha uma seção
"Atualizações posteriores".

## Criar um ADR

1. Use o próximo número livre e um nome curto em kebab-case: `ADR-NNNN-assunto.md`.
2. Siga a estrutura dos ADRs existentes:
   - cabeçalho com Status, Data, Responsável e Relacionados;
   - Contexto, Decisões, Alternativas consideradas, Consequências e Decisões pendentes.
3. Registre só alternativas que foram de fato avaliadas, e marque o ADR como Proposto até a aprovação.
4. Adicione uma linha nesta tabela e atualize os ADRs relacionados.

Quando um ADR é necessário está em `.claude/rules/documentation.md` ("When an ADR Is Required").
