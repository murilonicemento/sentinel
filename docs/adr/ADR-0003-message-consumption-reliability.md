# ADR-0003: Consumo confiável de mensagens Kafka

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-10-26
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** `docs/compliance/services-validation.md` (achados RE-01, AO-01, AO-04, CH-01, CH-04, TB-07, ING-07, ING-13, GEO-12), `ADR-0001` (consumidor do audit-compliance, modelo adotado aqui)

## Contexto

A auditoria encontrou perda silenciosa de mensagens em quatro consumidores e problemas de vazão e duplicidade nos demais:

- **Commit automático ou fora de hora:** risk-evaluation e channels usavam `EnableAutoCommit = true`; alert-orchestrator e tenants-billing não confirmavam a mensagem com falha, mas seguiam o laço, e o commit seguinte avançava além dela.
- **Falha ao publicar no DLQ:** geospatial, reporting e o consumidor de DLQ do tenants-billing engoliam a exceção e confirmavam o offset.
- **Vazão:** risk-evaluation lia uma mensagem a cada 30 s; geospatial esperava 30 s depois de cada mensagem.
- **Duplicidade:** a idempotência do alert-orchestrator e a deduplicação do ingestion faziam "verificar e depois gravar" em duas operações Redis; channels reenviava SMS e e-mail ao reprocessar uma notificação.

As regras do projeto (`.claude/rules/concurrency.md`, `error-handling.md`) exigem no máximo 3 tentativas com backoff e jitter, retentativa só para falhas transitórias, nenhum commit antes do tratamento durável e consumidores seguros contra entrega duplicada.

## Decisões

### 1. Entrega pelo menos uma vez com o modelo do audit-compliance

Cada serviço consumidor tem uma cópia do kit `Infrastructure/Messaging/Reliability` (não há biblioteca compartilhada; ver `CLAUDE.md`):

- `ReliableConsumerLoop`: `EnableAutoCommit = false`, `EnableAutoOffsetStore = false`; confirma o offset só depois de um resultado durável. Sem resultado durável, volta ao mesmo offset (`Seek`) e pausa, sem pular mensagens.
- `ReliableMessageProcessor`: até 3 tentativas (incluindo a primeira) com backoff exponencial e jitter para falhas transitórias. Mensagens rejeitadas (`INVALID_PAYLOAD`) e falhas não transitórias (`UNEXPECTED_PROCESSING_ERROR`, sem a mensagem da exceção) vão para o DLQ. Se o DLQ falha, a mensagem fica sem commit.
- `TransientFailureClassifier`: escrito por serviço, conforme as dependências (timeouts, rede, Kafka não fatal, `DbException.IsTransient`, Mongo, Redis, HTTP 5xx/408/429, Elasticsearch indisponível, concorrência otimista).

O consumidor de DLQ do tenants-billing não tem DLQ próprio: uma falha não transitória ao agendar o replay pausa o consumo até intervenção.

### 2. Um tópico de DLQ por serviço consumidor

Os serviços sem DLQ de consumo ganharam `alert-orchestrator-dead-letter`, `risk-evaluation-dead-letter` e `channels-dead-letter`, no formato `DeadLetterEnvelope` do audit-compliance (`OriginalTopic`, `Partition`, `Offset`, `Key`, `Payload`, `ErrorCode`, `ErrorReason`, `FailedAt`, `ConsumerGroup`). `notification-events-dlq` continua só com falhas de entrega. Os tópicos com formato próprio mantêm o formato e recebem campos aditivos: `geospatial-dead-letter` (+ `ErrorCode`, `ErrorReason`) e `tenant-usage-events-dlq` (formato lido pelo consumidor de DLQ, + `errorCode`, `failedAt`, `consumerGroup`).

### 3. Idempotência por reivindicação atômica

Quem consome eventos com efeito colateral reivindica a mensagem com `SET NX` e um lease curto (`processing`), marca como concluída (`done`, com retenção) e libera a reivindicação em caso de falha. Outra instância com a reivindicação ativa faz a mensagem ser tratada como falha transitória e relida depois.

| Serviço | Chave | Observação |
|---|---|---|
| alert-orchestrator | `alert-orchestrator:idempotency:v2:{eventId}` | lê também a chave antiga `idempotency:{eventId}` até expirar (24 h) |
| risk-evaluation | `risk-evaluation:consumed:v1:{eventId ou tópico:partição:offset}` | catálogo publicado é upsert por versão, sem reivindicação |
| ingestion | `ing:{tenant}:{dataSource}:{yyyyMMddHHmmss}` (inalterada) | marcador concluído mantém o valor `"1"`, lido por versões antigas com `EXISTS` |

channels usa os registros de `delivery_attempts`: canais já entregues para o mesmo `EventId` e tenant não são reenviados. tenants-billing grava o `SourceEventId` em `recorded_usage_events` na mesma transação do incremento do período (TB-10), então cada evento de uso é contado uma vez; o id também segue nos eventos de cota.

### 4. `EventId` aditivo e determinístico nos eventos de sensor

`SensorEventDetected` (ingestion) passa a ter `EventId`, igual ao da projeção Mongo e derivado da chave da coleta e do índice da amostra (GUID versão 8). Uma coleta retentada republica os mesmos ids; a projeção ignora a chave duplicada e risk-evaluation descarta o evento repetido. `TenantUsageEvent` ganha `EventId` opcional. Consumidores sem o campo continuam funcionando (campo aditivo).

## Consequências

- Uma dependência fora do ar pausa a partição em vez de perder mensagens; a recuperação é automática quando ela volta.
- Mensagens irrecuperáveis ficam visíveis no DLQ de cada serviço; o acesso aos tópicos de DLQ deve ser restrito a operadores, porque carregam o payload original.
- Entregas por SMS continuam podendo duplicar se o processo cair entre o envio ao provedor e o registro em `delivery_attempts`; o risco foi reduzido, não eliminado.
- As cópias do kit precisam ser mantidas em sincronia até existir uma biblioteca compartilhada.

## Decisões ainda pendentes

- ~~Contrato de `risk-catalog-published` (RE-13)~~ resolvido em 2026-10-27: o consumidor passou a ler o contrato do produtor (`Version` numérico, `Notes`, `PublishedAt`, `PublishedBy`).
- ~~Procedimento de replay para os novos DLQs (somente tenants-billing e reporting têm replay automatizado).~~ Resolvido em 2026-12-25: replay dirigido (ver as atualizações posteriores).

## Atualizações posteriores

Esta seção registra o que mudou depois da decisão, sem reescrever o texto original.

- **Kit em `libs/` (2026-12-23, ADR-0017).** `ReliableConsumerLoop`, `ReliableMessageProcessor`, `IDeadLetterSink`/`KafkaDeadLetterSink`, `DeadLetterEnvelope`, `MessageHandlingResult`, `ConsumerReliabilityOptions` e `MessagingMetrics` estão em `libs/src/Sentinel.Messaging` (namespace `Sentinel.Messaging.Reliability`), sem as cinco cópias. O `TransientFailureClassifier` continua em cada serviço e é passado ao `ReliableMessageProcessor`. A política (commit após tratar, 3 tentativas, dead-letter) não mudou.
- **Replay dirigido das dead-letters (2026-12-25).** Por decisão do mantenedor, as dead-letters sem replay automático (risk-evaluation, geospatial, alert-orchestrator, channels e audit-compliance) são reprocessadas pela ferramenta `tools/src/Sentinel.DeadLetterReplay`, que republica chave e payload no tópico de origem com o cabeçalho `sentinel-replay-group` (o grupo que falhou) e `sentinel-replay-of` (a posição da dead letter). O `ReliableConsumerLoop` confirma sem processar uma mensagem endereçada a outro grupo (resultado `skipped_replay` em `sentinel_messages_handled_total`), porque os tópicos de sensor têm dois consumidores; os sinks não copiam `sentinel-replay-group` para a dead letter. Não há tópicos novos. Alternativas avaliadas: um tópico `-replay` por serviço, como reporting e tenants-billing (cinco tópicos e assinaturas novas, e ainda uma ferramenta para copiar da dead-letter), e só um runbook com a CLI do Kafka e reset de offsets (manual, e o reset reprocessa tudo depois do offset). O procedimento está em `docs/operations/dead-letter-replay.md`.
- **Produtores que se recriam após erro fatal (2026-12-26, X-38).** O librdkafka marca como fatais alguns erros do
  produtor idempotente (por exemplo `CLUSTER_AUTHORIZATION_FAILED` ao pedir o producer id), e o produtor passa a recusar
  toda mensagem até ser descartado. Todo produtor dos serviços, das libs e da ferramenta é criado por
  `BuildRecoverable()` (`RecoverableProducer`, `libs/src/Sentinel.Messaging`), que constrói outro produtor depois de um
  erro fatal (a primeira vez na hora, depois no máximo a cada 5 s) e repassa o erro, para quem chamou tentar de novo
  como já fazia (outbox, nova tentativa do consumidor, próxima passada). Enquanto o último resultado de um produtor for
  um erro fatal, o check `kafka-producers` (`KafkaProducerHealth`, tag `ready`) fica `Unhealthy`; a métrica
  `sentinel_kafka_producers_rebuilt_total` conta as reconstruções. Um teste de convenção falha quando um
  `ProducerBuilder` não usa `BuildRecoverable()`.
