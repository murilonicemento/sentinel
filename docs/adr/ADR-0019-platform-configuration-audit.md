# ADR-0019: Auditoria das ações de configuração e das ações humanas dos demais serviços

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** ADR-0001 (audit-compliance), ADR-0002 (autenticação), ADR-0011 (auditoria de tenants), ADR-0014 (outbox), ADR-0017 (bibliotecas compartilhadas)

## Contexto

Só o tenants-billing publicava em `audit-events` (`TenantCreated` e `TenantUpdated`, ADR-0011). Mudanças de configuração que alteram o comportamento da plataforma inteira não deixavam registro: o catálogo de risco, o modelo de avaliação, os planos e as fontes de dados. Também não ficavam registradas as ações humanas que interferem no pipeline, como confirmar um alerta ou reprocessar uma mensagem que falhou. O ADR-0011 adiou essa ampliação.

O audit-compliance também só aceitava consultas de um tenant (`X-Tenant-Id` com um UUID). Um registro sem tenant (uma ação da plataforma) era gravado, mas ninguém conseguia consultá-lo.

## Decisões

### 1. O que é auditado

Ações de configuração e ações humanas. Coletas de dados, envio de notificações e operações geoespaciais ficam de fora: são o tráfego normal do pipeline e já aparecem no reporting e na medição de uso.

| Serviço | Ação | Evento | `Action` | Tenant |
|---|---|---|---|---|
| tenants-billing | criar plano | `PlanCreated` | `plan.create` | nenhum |
| risk-catalog | criar tipo de evento, severidade, critério, matriz, curva IDF ou parâmetro regional; mudar status de tipo de evento | `RiskCatalogChanged` | `event-type.create`, `event-type.status.change`, `severity.create`, `severity-criterion.create`, `risk-matrix.create`, `idf-curve.create`, `regional-parameter.create` | nenhum |
| risk-catalog | publicar versão do catálogo | `RiskCatalogPublished` | `catalog.publish` | nenhum |
| risk-evaluation | atualizar o modelo de risco | `RiskModelUpdated` | `risk-model.update` | nenhum |
| ingestion | registrar fonte de dados | `DataSourceRegistered` | `data-source.create` | o da fonte |
| alert-orchestrator | confirmar recebimento de alerta | `AlertConfirmed` | `alert.confirm` | o da janela |
| channels | reprocessar notificação da DLQ | `DeadLetterReprocessed` | `notification.reprocess` | o da notificação |
| reporting | pedir replay de evento que falhou | `DeadLetterReprocessed` | `reporting-event.replay` | nenhum |

As rotas antigas (congeladas, ADR-0007) chamam os mesmos serviços e auditam igual. O audit-compliance ganhou os sete tipos novos no catálogo, todos na versão 1.

Quando o tenant de origem não é um UUID (alert-orchestrator e channels guardam o tenant como texto), o registro é da plataforma e o valor original vai para `Metadata` (`WindowTenantId`, `NotificationTenantId`). O audit-compliance rejeita um `TenantId` que não seja UUID.

O que não é gravado: o caminho e a query do endpoint de uma fonte de dados (só o host, porque a URL de um provedor pode levar a chave), o corpo e os destinatários de uma notificação e o payload de um replay.

### 2. Envelope e ator numa biblioteca (decisão de 2026-12-23)

O envelope v1 (`AuditEventEnvelope`, `AuditActor`, `AuditResource`) e as portas `IAuditEventPublisher` e `ICurrentActor` foram para `libs/src/Sentinel.Auditing.Abstractions`. O publicador Kafka (`KafkaAuditEventPublisher`, chave = tenant, timeout de 10 s) e a serialização usada pelos outboxes estão em `Sentinel.Auditing`. O ator HTTP (`HttpCurrentActor`, registrado por `AddHttpCurrentActor`) está em `Sentinel.Auditing.AspNetCore`. A exceção às regras do ADR-0017 tem precedente: o `DeadLetterEnvelope` de `Sentinel.Messaging` também é um envelope de plataforma. Os eventos de cada serviço (tipo, `Action`, estados) continuam no serviço.

O ator é o `sub` do token validado, como no ADR-0011. Ele é `Service` quando o token vem de um serviço confiável (ADR-0002) e `User` nos demais casos. O ponto de extensão é a regra de cada serviço: o `TenantAccessEvaluator.IsServicePrincipal` nos serviços que o têm, e o emissor diferente de `Jwt:Issuer` no risk-catalog e no risk-evaluation. O tenants-billing passou a usar a lib e manteve o JSON que já publicava.

### 3. Entrega (decisão de 2026-12-23)

- **Com outbox onde ele já existe:** tenants-billing e alert-orchestrator (ADR-0014) e ingestion. O evento de auditoria é gravado na mesma transação que a mudança. No ingestion o tópico fica na linha do outbox, como os outros tópicos do serviço, e a mensagem sai sem chave.
- **Publicação direta depois de gravar:** risk-catalog, risk-evaluation, channels e reporting. Se a publicação falhar, a requisição responde erro e a mudança já está gravada (ver Consequências).
- O tópico vem de `Kafka:AuditTopic` (`Kafka:Topics:Audit` no alert-orchestrator), com padrão `audit-events`.

### 4. Escopo de plataforma no audit-compliance (decisão de 2026-12-23)

`X-Tenant-Id: platform` seleciona os registros sem tenant na consulta, no detalhe e nas exportações. Só o papel `Audit.Admin` pode usá-lo; outro papel recebe 403 `PLATFORM_ACCESS_DENIED`. Esse escopo não é medido como uso de API, porque não pertence a nenhum tenant (ADR-0016). A mudança é aditiva:

- o cabeçalho continua obrigatório: sem ele, a resposta é 400 `TENANT_CONTEXT_REQUIRED`, como antes;
- quem consulta um tenant nunca vê registros da plataforma;
- uma exportação da plataforma não é encontrada no escopo de um tenant.

## Alternativas consideradas

- **Auditar também coletas, notificações e operações geoespaciais.** Rejeitada: o volume seria o do pipeline inteiro, e esses fatos já estão no reporting e na medição de uso.
- **Outbox em todos os produtores.** Rejeitada por ora: risk-catalog, risk-evaluation, channels e reporting não têm outbox, e criar um em cada um exige tabela e relay novos (o channels já foi dispensado pelo ADR-0014).
- **Registros da plataforma visíveis sem cabeçalho** (`X-Tenant-Id` ausente). Rejeitada na implementação: mudaria o significado de uma requisição que hoje responde 400, e um valor explícito (`platform`) deixa a intenção clara.
- **Copiar o envelope em cada serviço**, como o `ApiProblems`. Rejeitada: o envelope não depende de nada do serviço, e oito cópias de um contrato de plataforma divergiriam.

## Consequências

- **Perda possível nos produtores sem outbox.** No risk-catalog, risk-evaluation, channels e reporting, uma falha ao publicar a auditoria faz a requisição responder erro com a mudança já gravada (ou a mensagem já republicada), e o registro não existe. Repetir uma criação no catálogo responde 409 e não audita de novo; já um novo `PUT` do modelo ou um novo reprocessamento audita de novo. Só um outbox elimina essa perda.
- **Entrega pelo menos uma vez** nos produtores com outbox; o audit-compliance descarta um `(SourceService, EventId)` repetido. Os ids dos eventos diretos incluem o instante ou um GUID, então um retry do cliente gera um registro novo.
- **Contratos.** `PlanCreated` é comparado byte a byte dos dois lados (`AuditEventContractTests` no tenants-billing, `PlatformAuditContractTests` no audit-compliance). Os demais têm ids e instantes gerados: o audit-compliance ingere uma amostra de cada um, e os testes de cada produtor verificam os mesmos campos.
- **Implantação:** primeiro o audit-compliance, cujo catálogo aceita os tipos novos. Um produtor que chegue antes tem as mensagens rejeitadas para `audit-events-dlq` (tipo desconhecido), e elas podem ser reenviadas por `audit-events-replay`.

## Decisões pendentes

- Outbox nos quatro produtores diretos, se a perda possível não for aceitável.
- Auditar edições e remoções do catálogo quando existirem (hoje o catálogo só cria e muda status).
