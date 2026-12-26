# Reprocessar mensagens das dead-letters

Procedimento verificado em 2026-12-25 na stack do `platform/docker-compose.yml`. Resolve a pendência do ADR-0003
("procedimento de replay para os novos DLQs").

Uma mensagem vai para a dead-letter do serviço quando é inválida (`INVALID_PAYLOAD`, ou um código do serviço como
`TENANT_NOT_FOUND`) ou quando o processamento falha de um jeito que o serviço não classifica como transitório
(`UNEXPECTED_PROCESSING_ERROR`). Falhas transitórias não chegam à dead-letter: o consumidor volta ao mesmo offset e pausa
(ADR-0003). Reprocesse só depois de corrigir a causa; sem a correção, a mensagem volta para a dead-letter.

## Qual caminho usar

| Dead-letter | Consumidor (grupo) que falhou | Tópicos de origem | Como reprocessar |
| --- | --- | --- | --- |
| `risk-evaluation-dead-letter` | risk-evaluation (`risk-evaluation-group`) | `disaster-event-detected`, `climatic-event-detected`, `risk-catalog-published` | ferramenta |
| `geospatial-dead-letter` | geospatial (`geospatial-service-consumer`) | `disaster-event-detected`, `climatic-event-detected` | ferramenta, com `--group geospatial-service-consumer` (o formato não guarda o grupo) |
| `alert-orchestrator-dead-letter` | alert-orchestrator (`alert-orchestrator-group`) | `risk-updated` | ferramenta |
| `channels-dead-letter` | channels (`channels-service-group`) | `alert-commands`, `notification-events` | ferramenta |
| `audit-events-dlq` | audit-compliance (`audit-compliance-group`) | `audit-events`, `audit-events-replay` | ferramenta, com `--target-topic audit-events-replay` |
| `notification-events-dlq` | channels: notificação que nenhum canal entregou | — | `POST /api/v1/channels/dead-letters/reprocess` (papel `Channels.Write`) |
| `tenant-usage-events-dlq` | tenants-billing | `tenant-usage-events`, `-replay` | automático: o consumidor de DLQ republica em `tenant-usage-events-replay` o que esgotou as tentativas; `INVALID_PAYLOAD` e `TENANT_NOT_FOUND` são terminais |
| `reporting-events-dead-letter` | reporting | `reporting-events`, `-replay` | automático: o consumidor de DLQ republica as falhas recuperáveis em `reporting-events-replay` (REP-09) |

## Replay dirigido

`tools/src/Sentinel.DeadLetterReplay` lê uma dead-letter do começo até o fim que ela tem quando a execução começa e
republica a chave e o payload de cada mensagem selecionada no tópico de origem, com o cabeçalho `sentinel-replay-group`
igual ao grupo que falhou. Os tópicos de sensor são lidos por dois serviços: todo consumidor que usa o
`ReliableConsumerLoop` de `libs/src/Sentinel.Messaging` confirma sem processar uma mensagem endereçada a outro grupo
(métrica `sentinel_messages_handled_total{outcome="skipped_replay"}`), então só quem falhou reprocessa. O audit-compliance
não usa o loop e ignora o cabeçalho; por isso o replay dele vai para `audit-events-replay`, que só ele lê.

A ferramenta não tem grupo de consumo próprio, não confirma offsets e não apaga nada da dead-letter. Ela não escreve
payloads na saída, porque as dead-letters levam dados dos tenants; o acesso a elas e à ferramenta é de operadores.

### Passo a passo

1. Corrija a causa e faça o deploy da correção.
2. Liste o que seria reprocessado (sem `--execute`, a ferramenta só lista). Fora do compose, use o endereço do Kafka do
   ambiente; no compose, o listener do host é `localhost:9093`. O Kafka exige o usuário SASL/SCRAM `dead-letter-replay`,
   que só lê as dead-letters da tabela acima e só publica nos tópicos de origem delas
   (`platform/init-db/kafka/acls.sh`). A ferramenta lê as credenciais do ambiente, nunca da linha de comando. O listener
   usa TLS: `KafkaSecurity__CaLocation` aponta para o `ca.crt` da CA local (copiado do volume `kafka-ca`,
   `docs/operations/secret-rotation.md`); sem ele a ferramenta tenta sem TLS e o broker recusa a conexão:

   ```bash
   docker run --rm -v platform_kafka-ca:/ca:ro --entrypoint cat confluentinc/cp-kafka:7.6.0 /ca/ca.crt > /tmp/sentinel-kafka-ca.crt
   export KafkaSecurity__Username=dead-letter-replay
   export KafkaSecurity__Password="$(grep '^KAFKA_DEAD_LETTER_REPLAY_PASSWORD=' platform/.env | cut -d= -f2-)"
   export KafkaSecurity__CaLocation=/tmp/sentinel-kafka-ca.crt
   dotnet run --project tools/src/Sentinel.DeadLetterReplay -- \
     --bootstrap-servers localhost:9093 --dead-letter-topic risk-evaluation-dead-letter
   ```

   Cada linha mostra a posição na dead-letter (`partição:offset`), o tópico e o grupo de destino, o código de erro, a
   hora da falha e a posição original:

   ```text
   DRY-RUN  0:1  -> climatic-event-detected for risk-evaluation-group  UNEXPECTED_PROCESSING_ERROR  failed 2026-12-25T19:26:27.7791028+00:00  (from climatic-event-detected[0]@2)
   risk-evaluation-dead-letter: 5 read, 5 matched, 5 to replay (dry run; pass --execute to publish), 0 skipped.
   ```

3. Restrinja a seleção ao incidente, por exemplo pelo código e pela janela da falha:

   ```bash
   dotnet run --project tools/src/Sentinel.DeadLetterReplay -- \
     --bootstrap-servers localhost:9093 --dead-letter-topic risk-evaluation-dead-letter \
     --error-code UNEXPECTED_PROCESSING_ERROR \
     --failed-from 2026-12-25T19:00:00Z --failed-until 2026-12-25T20:00:00Z
   ```

   Outros filtros: `--original-topic`, `--group`, `--partition` com `--from-offset` / `--until-offset`, e `--max` para
   reprocessar aos poucos. `--help` lista todos.

4. Repita o comando com `--execute`. Cada mensagem publicada aparece como `REPLAYED`.
5. Confira o resultado:
   - nos logs do serviço (Grafana, Loki, label `service`), o processamento das mensagens reprocessadas;
   - no painel *Sentinel - Mensageria (Kafka)*, em "Mensagens consumidas por resultado", `processed` subindo no serviço
     que falhou e `skipped_replay` nos outros consumidores do tópico;
   - que nenhuma mensagem nova chegou à dead-letter (painel "Enviadas ao DLQ (1h)" e o alerta de dead-letter em
     `platform/observability/grafana/provisioning/alerting/sentinel-rules.yml`).

### Repetição e interrupção

Os consumidores são idempotentes (ADR-0003), então reprocessar uma mensagem já tratada não duplica o efeito:
risk-evaluation e alert-orchestrator descartam o `EventId` já reivindicado, o geospatial reindexa o mesmo documento
(id = `EventId`), o channels não reenvia canais já entregues (`delivery_attempts`) e o audit-compliance ignora o
evento já gravado (índice único). Se a ferramenta parar no meio (`Replay stopped: ...`, código de saída 1), o que
apareceu como `REPLAYED` foi publicado; rode de novo com `--partition` e `--from-offset` a partir da posição seguinte,
ou repita tudo.

Uma mensagem reprocessada que falha de novo volta para a dead-letter sem o cabeçalho `sentinel-replay-group` e pode ser
reprocessada outra vez da mesma forma.

### Limitações

- A seleção é feita lendo a dead-letter inteira; com retenção longa e muito volume, a leitura demora.
- `channels-dead-letter` guarda o comando do alerta ou a notificação; reprocessar dispara a entrega nos canais ainda não
  entregues para aquele `EventId`.
- Não há registro do replay além da saída da ferramenta e do cabeçalho `sentinel-replay-of` (`tópico:partição:offset`
  da dead-letter) em cada mensagem republicada. Guarde a saída no registro do incidente.
