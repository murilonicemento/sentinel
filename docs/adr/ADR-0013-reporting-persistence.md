# ADR-0013: PostgreSQL como fonte de verdade do reporting

- **Status:** Proposto
- **Data:** 2026-11-28
- **Responsável pela decisão:** a definir (responsável pelo serviço `reporting`)
- **Relacionados:** `docs/services/Reporting.md` §6.12, `docs/compliance/services-validation.md` (REP-10), ADR-0003 (consumo confiável), ADR-0010 (alimentação do reporting)

## Contexto

O reporting guarda os eventos de `reporting-events` para dashboards, análises e exportações. Em 2026-11-27 a revisão
do código encontrou três problemas no armazenamento (REP-10):

1. **Fonte de verdade indefinida.** O repositório gravava primeiro no PostgreSQL e tratava Elasticsearch e Redis como
   "best-effort", engolindo as exceções deles. A especificação, ao contrário, dizia que o Elasticsearch era a fonte
   das consultas e que o PostgreSQL não era usado.
2. **Fallback silencioso e não durável.** Se o PostgreSQL falhasse, o repositório passava de forma permanente a gravar
   num arquivo JSON ao lado do binário. Num container, esse arquivo some a cada recriação e não é compartilhado entre
   instâncias. Como o banco `reporting` não existia no `init-db` e o compose não passava a connection string, todos os
   eventos iam para esse arquivo e para o Elasticsearch.
3. **Consumidor travado pela auditoria.** A auditoria de processamento criava, em tempo de execução, uma tabela com a
   coluna `offset`, palavra reservada do PostgreSQL. O `CREATE TABLE` e o `INSERT` falhavam sempre, e a falha era
   tratada como falha do evento: o consumidor reprocessava a mensagem, voltava o offset e pausava, sem passar da
   primeira mensagem de cada partição.

Os testes de integração substituíam esses repositórios por fakes, e o caminho real nunca foi exercitado.

## Decisões

1. **PostgreSQL é a fonte de verdade.** O banco `reporting` é criado por `platform/init-db/postgres/1-database.sql`.
   `reporting_events` guarda cada evento uma vez por `event_id` e atende as leituras. Uma falha no PostgreSQL falha
   o processamento, que segue o ADR-0003 (retentativas e dead-letter).
2. **Elasticsearch e Redis são derivados.** O índice `reporting-events` é gravado depois do PostgreSQL e pode ser
   reconstruído a partir dele. O cache por tenant é apagado a cada evento novo do tenant. Falhas nesses dois são
   registradas em log, sem falhar o processamento. Sem eles, o serviço fica `Degraded`, mas continua pronto.
3. **Schema no `init-db`, não no código.** As duas tabelas estão na seção `reporting` de
   `platform/init-db/postgres/2-schema.sql`, escrita à mão e idempotente, como a do ingestion (o reporting usa Npgsql
   sem EF). O serviço não cria nem altera tabelas.
4. **Auditoria não bloqueia.** `reporting_event_audits` é diagnóstico. A coluna `offset` passou a se chamar
   `message_offset`, e `partition` passou a `message_partition`. Uma falha ao gravar a auditoria é registrada em log e
   não impede o commit da mensagem.
5. **Configuração obrigatória.** `ConnectionStrings:Reporting` faz o serviço falhar na inicialização quando falta, sem
   fallback para `localhost`. O compose passa a connection string e o reporting depende do serviço `postgres`.
6. **Sem fallback em arquivo.** `FileReportingRepository` foi removido.

## Alternativas consideradas

- **Elasticsearch como fonte**, como a especificação dizia. Rejeitada: `.claude/rules/database.md` trata índices de
  busca como dados derivados, e o Elasticsearch não dá as garantias de unicidade e transação que o
  `ON CONFLICT (event_id)` dá para a deduplicação.
- **Correção mínima**: só renomear a coluna e não bloquear na auditoria. Rejeitada: mantinha o fallback em arquivo, o
  banco inexistente e as exceções engolidas, ou seja, o serviço continuaria perdendo eventos ao recriar o container.

## Consequências

- A prontidão passa a depender do PostgreSQL. Elasticsearch ou Redis fora do ar deixam de tornar o serviço indisponível.
- As leituras vêm do PostgreSQL (via cache), então um evento não indexado no Elasticsearch continua aparecendo nas
  consultas da API. O índice serve à busca e aos dashboards do Kibana.
- Os testes de integração rodam sobre um PostgreSQL 15.5 com a seção real do `2-schema.sql`, e há um teste de
  regressão para o consumidor com a auditoria indisponível.

## Migração

- Não há implantação em produção. Em um volume local criado antes desta mudança, crie o banco
  (`CREATE DATABASE reporting;`) e rode a seção `reporting` do `2-schema.sql`, ou recrie o volume.
- Eventos que estavam só no arquivo local ou no Elasticsearch não são migrados. Eles podem ser reprocessados a partir de
  `reporting-events`, dentro da retenção do Kafka, ou republicados pelo `POST /events/replay`.
- A tabela `reporting_event_audits` nunca chegou a ser criada, então a mudança dos nomes de coluna não afeta dados
  existentes.
