# ADR-0014: Transactional outbox nos produtores com EF Core

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** ADR-0003 (consumo confiável), ADR-0008 (contratos do pipeline), ADR-0009 (uso por tenant), ADR-0010 (alimentação do reporting), ADR-0011 (auditoria de tenant)

## Contexto

O ingestion grava as coletas e as mensagens no mesmo banco, numa transação, e um relay publica depois
(`OutboxHostedService`). Os outros produtores gravam e, em seguida, publicam direto no Kafka. Se a publicação falha
depois da gravação, a nova tentativa encontra o estado já gravado e não publica de novo. Os ADRs 0009, 0010 e 0011
registraram essa perda como risco aceito.

No alert-orchestrator a perda é grave: uma janela gravada como disparada sem o seu `TriggerAlertCommand` nunca chega ao
channels, e o alerta não é entregue a ninguém. O mesmo vale para o uso, o reporting e os eventos de domínio da janela.

## Decisões

1. **Outbox no mesmo banco do agregado.** Com PostgreSQL, o alert-orchestrator grava cada mensagem em
   `outbox_messages` pelo mesmo `DbContext` da janela. Os ports de publicação (`IEventPublisher`, `ICommandPublisher`,
   `ITenantUsagePublisher`, `IReportingEventPublisher`) passam a ter implementações que só enfileiram a mensagem
   (`OutboxWriter`). O `SaveChanges` do repositório grava janela e mensagens juntas, ou nada.
2. **Publicar antes de salvar.** Como publicar passa a significar "enfileirar para o próximo save", os handlers e os
   workers publicam todas as mensagens de uma mudança antes de salvar a janela. Os workers usam um escopo por janela,
   para que uma janela com falha não deixe mensagens enfileiradas para o save da próxima.
3. **Relay.** `OutboxRelayHostedService` lê as mensagens pendentes em lotes (`FOR UPDATE SKIP LOCKED`, várias
   instâncias não pegam a mesma mensagem), envia na ordem de criação com a chave e o `traceparent` originais e marca as
   enviadas na mesma transação. Uma falha de envio encerra o lote, mantém a mensagem e as seguintes pendentes e é
   tentada na próxima passada. Mensagens enviadas são apagadas depois da retenção (`Outbox:RetentionDays`, padrão 7).
4. **Entrega pelo menos uma vez.** Uma queda entre o envio e o commit reenvia a mensagem. Os consumidores já
   deduplicam: channels por `alert:{janela}:{nível}`, tenants-billing e reporting pelo `EventId`, audit-compliance
   por `SourceService` e `EventId`. `alert-orchestrator-events` e `tenants-billing-events` não têm consumidor
   interno.
5. **Modo em memória inalterado.** Com `Database:UsePostgreSql=false`, usado só em testes e execução local, os ports
   continuam publicando direto no Kafka.
6. **Outros produtores.**
   - **tenants-billing** (`tenants-billing-events`, `audit-events`) segue o mesmo desenho, com tabela
     `outbox_messages` e relay próprios. Seus repositórios gravam com vários `SaveChanges` e com um `UPDATE`
     condicional (mudança de status), então cada caso de uso roda dentro de `IUnitOfWork`: uma transação do banco em
     que o repositório grava, os ports enfileiram e o commit leva tudo junto. Uma exceção desfaz a mudança e as
     mensagens. Sem PostgreSQL, `InMemoryUnitOfWork` só executa o caso de uso e os ports publicam direto.
   - **channels** não ganha outbox. Ao repetir uma notificação, ele não reenvia os canais já entregues e republica o
     uso e o reporting com os mesmos ids (ADR-0009, ADR-0010); a DLQ é publicada de novo pela mesma retentativa.
     Uma falha de publicação, portanto, não perde a mensagem enquanto a notificação for repetida, o que o consumidor
     de `alert-commands` faz (ADR-0003). A exceção é o `POST /api/v1/channels/notifications`, síncrono: depois de
     um 500 é o cliente que precisa repetir a requisição.

## Alternativas consideradas

- **Publicar antes de gravar.** Rejeitada: uma falha na gravação deixaria publicada uma mensagem sobre um estado que
  não existe.
- **Republicar na retentativa a partir do estado da janela.** Rejeitada: exige saber, para cada mensagem, se ela já
  saiu, o que é justamente o que o outbox registra.
- **Biblioteca compartilhada de outbox.** Adiada: o repositório ainda não tem bibliotecas compartilhadas (roadmap do
  README); cada serviço mantém sua cópia, como o kit de confiabilidade do ADR-0003.

## Consequências

- O `TriggerAlertCommand`, o uso, o reporting e os eventos de domínio de uma janela não se perdem mais quando o Kafka
  falha logo depois da gravação. O risco registrado nos ADRs 0009 e 0010 para o alert-orchestrator deixa de existir.
- As mensagens saem com um atraso de até `Outbox:IntervalSeconds` (padrão 5 s) depois da gravação.
- O banco `alert_orchestrator` ganha a tabela `outbox_messages` (migration `AddOutboxMessages`).
- No tenants-billing, a mudança de tenant, plano ou uso não fica mais gravada sem seus eventos e sua auditoria. A
  "perda possível" do ADR-0011 deixa de existir. O banco `tenants_billing` ganha a tabela `outbox_messages`
  (migration `AddOutboxMessages`) e o serviço lê a seção `Outbox` como o alert-orchestrator.

## Migração

- As migrations são aditivas. Em um banco existente, rode as seções `alert_orchestrator` e `tenants_billing` de
  `platform/init-db/postgres/2-schema.sql`, que são idempotentes.
- Na troca de versão, mensagens publicadas pela versão anterior já estão no Kafka; nenhuma é perdida ou duplicada pela
  mudança em si.
