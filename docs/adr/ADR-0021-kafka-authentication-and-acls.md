# ADR-0021: Kafka com SASL/SCRAM, um usuário por serviço e ACLs por tópico e grupo

- **Status:** Aceito em 2026-12-25
- **Data:** 2026-12-25
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** `ADR-0002` e `ADR-0020` (autenticação dos serviços), `ADR-0003` (consumo e dead-letters),
  `ADR-0012` (mapa de tópicos), `ADR-0017` (libs técnicas)

## Contexto

O broker do compose aceitava qualquer cliente sem autenticação. Quem alcançasse a rede do compose ou a porta do host
(`localhost:9093`) podia ler qualquer tópico, com os dados de todos os tenants, e publicar em qualquer um, por exemplo
um `TriggerAlertCommand` falso em `alert-commands` ou uso falso em `tenant-usage-events`. Um serviço comprometido
alcançava o mesmo. O runbook de rotação de segredos registrava a lacuna ("Kafka sem autenticação").

## Decisões

1. **SASL/SCRAM-SHA-512 nos dois listeners.** O broker (cp-kafka 7.6.0, com ZooKeeper) expõe `INTERNAL://kafka:9092`
   e `HOST://localhost:9093`, ambos `SASL_PLAINTEXT`, e os brokers se autenticam entre si com o usuário `admin`. SCRAM
   não manda a senha pela rede e não pede infraestrutura nova (Kerberos, OAUTHBEARER com o Keycloak).
2. **Um usuário por serviço**, com o nome do serviço, mais `dead-letter-replay` para a ferramenta de replay e `admin`,
   superusuário, para o broker, o `kafka-init` e o Kafka UI. O `kafka-scram-init` (`platform/init-db/kafka/scram-users.sh`)
   grava os usuários no ZooKeeper antes do broker subir, a cada subida, então rodá-lo de novo também troca as senhas.
3. **ACLs com o mínimo de cada um** (`platform/init-db/kafka/topics-and-acls.sh`, rodado pelo `kafka-init` junto da
   criação dos tópicos): `Read` nos tópicos que o serviço consome e nos grupos de consumo dele, `Write` nos que ele
   publica, `Describe` nos dois. O broker nega o resto (`allow.everyone.if.no.acl.found=false`). A ferramenta de replay
   lê só as dead-letters que ela reprocessa, publica só nos tópicos de origem delas e usa grupos com o prefixo
   `sentinel-dead-letter-replay-`.
4. **Credenciais de processo na lib.** `KafkaClientSecurity` (`libs/src/Sentinel.Messaging`) lê a seção `KafkaSecurity`
   (`Username`, `Password`, `Mechanism`, padrão `ScramSha512`) uma vez na subida de cada API (`Program.cs`) ou da
   ferramenta (variáveis de ambiente), e `WithSentinelSecurity()` aplica as credenciais a cada `ProducerConfig`,
   `ConsumerConfig` e `AdminClientConfig`; `ReliableConsumerLoop.CreateConfig` já as aplica. Sem `Username`, os
   clientes conectam sem autenticação, como os testes com Testcontainers e o `dotnet run` contra um broker local sem
   SASL. Um teste de convenção (`KafkaClientSecurityConventionTests`) falha quando um config de cliente em `services/`,
   `libs/src` ou `tools/src` não passa por `WithSentinelSecurity()`.
5. **Segredos no `platform/.env`** (`KAFKA_ADMIN_PASSWORD`, `KAFKA_<SERVIÇO>_PASSWORD`,
   `KAFKA_DEAD_LETTER_REPLAY_PASSWORD`), com `${VAR:?}` no compose, nunca em `appsettings*.json`.

## Alternativas consideradas

- **SASL/PLAIN:** a senha viaja em texto puro sem TLS, e as senhas ficam em arquivo JAAS no broker. Descartado.
- **OAUTHBEARER com os clientes do Keycloak:** reaproveitaria as identidades de serviço do ADR-0020, mas o broker
  precisa de um handler de validação de token, e o Kafka passaria a depender do Keycloak para subir. Pode substituir o
  SCRAM no deploy fora do compose.
- **mTLS:** pede uma autoridade certificadora e a emissão de certificados por serviço, que a stack não tem.
- **Credenciais injetadas em cada site de config, sem estado de processo:** pediria passar `IConfiguration` ou opções
  a cerca de 35 construtores de produtores e consumidores, nos serviços e nas libs. O estado de processo é suficiente
  porque cada processo é um só principal Kafka.

## Consequências

- Um serviço só lê e publica o que a tabela de tópicos (`.claude/rules/backward-compatibility.md`) diz que ele lê e
  publica; um serviço que passa a usar um tópico ou grupo novo precisa da ACL em `topics-and-acls.sh`, ou recebe
  `TOPIC_AUTHORIZATION_FAILED` / `GROUP_AUTHORIZATION_FAILED`.
- Um serviço novo que usa Kafka precisa do usuário em `scram-users.sh`, da variável no `.env` e no `.env.example`, de
  `KafkaSecurity__Username` / `__Password` no compose e de `KafkaClientSecurity.Configure` no `Program.cs`.
- O `kafka-init` ficou mais lento (cerca de 100 s), por subir uma JVM por tópico e por chamada de ACL.
- `KafkaClientSecurity` é estático: testes que configuram credenciais não podem rodar em paralelo com testes que criam
  clientes no mesmo processo (coleção sem paralelismo nos testes da lib).
- Continuam em aberto: TLS (as mensagens trafegam em texto puro na rede do compose), autenticação do ZooKeeper, onde
  ficam os usuários e as ACLs, e o modo KRaft.

## Decisões pendentes

- TLS nos listeners e autenticação do ZooKeeper (ou KRaft) no deploy fora do compose.
- Avaliar OAUTHBEARER com o Keycloak no lugar do SCRAM.

## Atualizações posteriores

Esta seção registra o que mudou depois da decisão, sem reescrever o texto original.

- **ACLs gravadas antes do broker (2026-12-26, X-36).** Na subida da stack inteira, os serviços conectavam antes de o
  `kafka-init` criar as ACLs, e o produtor idempotente do ingestion e do alert-orchestrator recebia
  `CLUSTER_AUTHORIZATION_FAILED` ao pedir o producer id. O librdkafka trata esse erro como fatal: o produtor ficava
  inutilizável até o processo reiniciar, e os eventos paravam no outbox. As ACLs passaram para
  `platform/init-db/kafka/acls.sh`, gravadas no ZooKeeper pelo `kafka-security-init` (antes `kafka-scram-init`) logo
  depois dos usuários e antes do broker subir; o `kafka-init` cria só os tópicos (`topics.sh`). As decisões 2 e 3
  continuam valendo com esses nomes.
- **TLS nos listeners (2026-12-26, X-41).** Por decisão do mantenedor, os dois listeners do broker passaram para
  `SASL_SSL`: o SCRAM continua autenticando cada serviço, agora dentro de TLS. O `kafka-certs-init`
  (`platform/init-db/kafka/certs.sh`) cria uma CA local e o certificado do broker (nomes `kafka` e `localhost`) em
  volumes próprios; os clientes recebem só o `ca.crt`, por `KafkaSecurity:CaLocation`, e validam o certificado e o nome
  do broker (`KafkaClientSecurity` usa `SASL_SSL` quando o arquivo é configurado e falha na subida se ele não existe).
  Sem `CaLocation` nada muda, como nos brokers do Testcontainers. Não há mTLS: a identidade de cada serviço continua
  sendo o usuário SCRAM. A autenticação do ZooKeeper (ou KRaft) segue pendente.
- **Autenticação do ZooKeeper (2026-12-26, X-42).** Os usuários SCRAM e as ACLs ficam no ZooKeeper, que até aqui
  aceitava qualquer cliente da rede do compose: quem o alcançava podia criar um usuário ou se dar ACLs e contornar as
  decisões 1 e 2. Por decisão do mantenedor, mantendo o ZooKeeper (o KRaft fica para outra decisão), ele passou a
  exigir SASL DIGEST-MD5 de toda sessão (`zookeeper.enforce.auth.enabled`), com um só usuário, `kafka`, usado pelo
  broker e pelo `kafka-security-init` (senha `ZK_KAFKA_PASSWORD`; o arquivo JAAS é gerado na subida por
  `platform/init-db/kafka/zookeeper-jaas.sh`, fora do repositório e dos volumes). O broker cria os znodes com ACL só
  para esse usuário (`zookeeper.set.acl`), e o `kafka-security-init` fecha os de um ZooKeeper já usado
  (`zookeeper-security-migration`). O AdminServer HTTP do ZooKeeper foi desligado. Sem TLS entre o broker e o
  ZooKeeper: o DIGEST-MD5 não expõe a senha, mas o conteúdo das sessões trafega em claro na rede do compose.
- **TLS no ZooKeeper (2026-12-26, X-45).** Por decisão do mantenedor, mantendo o ZooKeeper, ele passou a ouvir só na
  porta TLS 2182 (`secureClientPort`, sem a 2181 em texto puro), com um certificado para o nome `zookeeper` emitido pela
  mesma CA local (`platform/init-db/kafka/certs.sh`, volume `zookeeper-tls`). O broker e o `kafka-security-init`
  validam o certificado pela CA e pelo nome; o SASL DIGEST-MD5 continua sendo a identidade do cliente (sem certificado
  de cliente). O ZooKeeper 3.8 negocia TLS 1.2 com ECDHE. A sessão inteira, com as credenciais SCRAM e as ACLs que o
  broker lê, deixa de trafegar em claro. O KRaft continua em aberto.
