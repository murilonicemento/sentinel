# Diagramas do Sentinel

Diagramas em [Mermaid](https://mermaid.js.org/), versionados como arquivos `.mmd`. Cada arquivo diz no cabeçalho a data
em que foi conferido contra o código. Um diagrama descreve o que está implementado; o que é só planejado aparece
tracejado e identificado.

## Arquitetura e fluxos

| Arquivo | Tipo | O que mostra | Quando consultar |
| --- | --- | --- | --- |
| [`arch.mmd`](arch.mmd) | flowchart | Os 10 serviços, seus armazenamentos, chamadas HTTP entre serviços, tópicos Kafka, provedores externos e observabilidade | Visão geral da plataforma |
| [`sequence-diagram.mmd`](sequence-diagram.mmd) | sequence | Caminho sensor → risco → alerta → entrega, com a publicação do catálogo, o uso e o reporting | Entender a ordem das mensagens no pipeline |
| [`flow-cqrs.mmd`](flow-cqrs.mmd) | graph | Commands, queries e eventos do pipeline principal, com os nomes das classes do código | Localizar onde cada caso de uso escreve ou lê |
| [`simple-flow.mmd`](simple-flow.mmd) | flowchart | Fluxo de negócio sem detalhes técnicos | Apresentar o produto |
| [`domain.mmd`](domain.mmd) | graph | Domínio, subdomínios e bounded contexts, com o serviço de cada um | Decidir onde uma responsabilidade nova se encaixa |

## Modelo de domínio por serviço

Um diagrama de classes por serviço, em [`entities/`](entities/), com entidades, agregados, value objects, enums e os
contratos de mensagem que o serviço publica ou consome. O api-gateway não tem domínio.

| Serviço | Diagrama | Núcleo do modelo |
| --- | --- | --- |
| ingestion | [`entities/ingestion.mmd`](entities/ingestion.mmd) | `DataSource`, `DataCollection`, `SampleSensor`, `OutboxMessage`, `SensorEventDetected` |
| risk-catalog | [`entities/risk-catalog.mmd`](entities/risk-catalog.mmd) | `EventType`, `SeverityCriterion`, `RiskMatrix`, `IDFCurve`, `RegionalParameter` |
| geospatial | [`entities/geospatial.mmd`](entities/geospatial.mmd) | Value objects geométricos e `GeospatialOperationEvent` indexado |
| risk-evaluation | [`entities/risk-evaluation.mmd`](entities/risk-evaluation.mmd) | `RiskEvaluationEntity`, `RiskCatalogSnapshot`, `RiskCalculationService`, `RiskUpdatedEvent` |
| alert-orchestrator | [`entities/alert-orchestrator.mmd`](entities/alert-orchestrator.mmd) | Agregado `AlertWindow`, `Signal`, eventos de domínio, `TriggerAlertCommand` |
| channels | [`entities/channels.mmd`](entities/channels.mmd) | `NotificationEvent`, `DeliveryAttempt` |
| reporting | [`entities/reporting.mmd`](entities/reporting.mmd) | `ReportingEvent`, agregações de dashboard e análise |
| tenants-billing | [`entities/tenants-billing.mmd`](entities/tenants-billing.mmd) | `Tenant`, `Plan`, `TenantUsage` |
| audit-compliance | [`entities/audit-compliance.mmd`](entities/audit-compliance.mmd) | `AuditRecord` append-only, `AuditExport` |

## Convenções

- **Setas**: no `arch.mmd`, setas sólidas são HTTP síncrono e tracejadas são tópicos Kafka. Nos diagramas de classes,
  `-->` é associação, `*--` é composição e `..>` é dependência ou produção de mensagem.
- **Estereótipos**: `<<aggregate root>>`, `<<value object>>`, `<<enumeration>>`, `<<evento publicado>>`,
  `<<evento consumido>>`.
- **Omissões deliberadas**: tópicos depreciados (`sensor-event-detected`, `region-intersected`, `risk-events`) e os
  dead-letters de cada serviço só aparecem quando explicam o diagrama. O mapa completo de tópicos está em
  `.claude/rules/backward-compatibility.md`.
- **Nomes**: os de classes, campos e tópicos são os do código; os rótulos estão em português.

## Visualizar e manter

- Para ver um diagrama, use a extensão Mermaid da IDE ou cole o conteúdo em <https://mermaid.live>.
- Ao mudar o código que um diagrama descreve, atualize o diagrama e a data do cabeçalho no mesmo PR.
- A sintaxe não é validada no CI. Em 2026-11-26 todos os diagramas foram renderizados sem erro com
  `@mermaid-js/mermaid-cli` 12.2.0. Para validar localmente, sem adicionar dependências ao repositório:

  ```bash
  npx -y @mermaid-js/mermaid-cli@12.2.0 -i docs/diagrams/arch.mmd -o /tmp/arch.svg
  ```

  O mermaid-cli usa o Puppeteer. Se já houver um Chrome instalado, use `PUPPETEER_SKIP_DOWNLOAD=1` na instalação e
  passe `-p puppeteer.json` com `{"executablePath": "/caminho/do/chrome"}`.
- Nos diagramas de classes, o rótulo de uma relação não pode conter `:` além do separador.
