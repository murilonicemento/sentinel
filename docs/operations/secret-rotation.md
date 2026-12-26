# Rotação de segredos

Procedimento para a stack do `platform/docker-compose.yml`, onde os segredos ficam em `platform/.env` (fora do git).
Verificado em 2026-12-25 para o segredo de cliente do Keycloak, as senhas do PostgreSQL (admin e papel de serviço), a
senha de um usuário de serviço do MongoDB, o usuário do ingestion no MinIO, a senha do Redis e a senha de admin do
Grafana; os demais itens estão marcados como não verificados. Ambientes publicados
ainda não existem: não há gerenciador de segredos configurado (ver [Lacunas](#lacunas)).

## Regras

- **Ordem:** crie o segredo novo, aplique-o em quem o valida, atualize quem o usa, confira que funciona e só então
  revogue o antigo (`.claude/rules/backward-compatibility.md`). Quando o sistema que valida aceita um só valor por vez
  (todos os itens abaixo, exceto os segredos de cliente do Keycloak, cujo anterior vale por 1 h, e as chaves de
  provedores que aceitam duas ativas), a troca no validador e a recriação de quem usa ficam no mesmo passo, uma logo
  depois da outra.
- **Nunca** imprima, registre em log ou cole em ticket um segredo. Gere com `openssl rand -base64 48 | tr -d '/+=\n'`.
- **Suspeita de vazamento:** rotacione na hora e trate como incidente (`.claude/rules/security.md`, "Security Incident
  Escalation").
- **Compose:** os serviços leem a configuração na partida. Depois de mudar o `.env`, recrie o serviço
  (`docker compose -f platform/docker-compose.yml up -d --no-deps --force-recreate <serviço>`); um `restart` não relê o
  `.env`. Se você usa um override (por exemplo de memória), passe os mesmos `-f` ou defina `COMPOSE_FILE`.
- **Desenvolvimento fora do compose:** segredos ficam nos User Secrets do projeto `.Api`
  (`dotnet user-secrets set "ServiceToken:ClientSecret" "<valor>" --project services/<serviço>/src/<Serviço>.Api`).

## Inventário

| Segredo (`platform/.env`) | Quem usa | Quem valida | Como rotacionar | Verificado |
| --- | --- | --- | --- | --- |
| `INGESTION_`, `RISK_CATALOG_`, `RISK_EVALUATION_`, `ALERT_ORCHESTRATOR_`, `CHANNELS_CLIENT_SECRET` | o serviço de mesmo nome (`ServiceToken:ClientSecret`) | Keycloak (cliente do realm `sentinel`) | [script](#segredo-de-cliente-do-keycloak) | sim (channels) |
| `INGESTION_WRITE_`, `RISK_CATALOG_`, `ALERT_ORCHESTRATOR_`, `CHANNELS_`, `TENANTS_BILLING_`, `REPORTING_DB_PASSWORD` | o serviço de mesmo nome | PostgreSQL (papel `<serviço>_app`, só com o próprio banco) | [ALTER ROLE](#postgresql) | sim (channels) |
| `POSTGRES_PASSWORD` | operadores e os scripts de `init-db/postgres` | PostgreSQL (papel `POSTGRES_USER`, dono das tabelas) | [ALTER ROLE](#postgresql) | sim |
| `INGESTION_READ_DB_PASSWORD`, `RISK_EVALUATION_DB_PASSWORD`, `AUDIT_COMPLIANCE_DB_PASSWORD` | ingestion (leitura), risk-evaluation, audit-compliance | MongoDB (usuário do banco do serviço) | [changeUserPassword](#mongodb) | sim (risk-evaluation) |
| `MONGO_INITDB_ROOT_PASSWORD` | operadores e o script de inicialização | MongoDB (`admin`) | [changeUserPassword](#mongodb) no banco `admin` | não |
| `MINIO_INGESTION_SECRET_KEY` (usuário `MINIO_INGESTION_ACCESS_KEY`) | ingestion (`MinIO:AccessKey` / `SecretKey`) | MinIO (usuário só com o bucket `sentinel-ingestion-service`) | [minio-init](#minio) | sim |
| `MINIO_ROOT_USER` / `MINIO_ROOT_PASSWORD` | operadores e o `minio-init` | MinIO | [recriar o MinIO](#minio) | não |
| `REDIS_INGESTION_`, `REDIS_RISK_CATALOG_`, `REDIS_RISK_EVALUATION_`, `REDIS_ALERT_ORCHESTRATOR_`, `REDIS_CHANNELS_`, `REDIS_REPORTING_PASSWORD` | o serviço de mesmo nome (`user=<serviço>` na connection string) | Redis (usuário ACL só com os prefixos do serviço) | [recriar o Redis e o serviço](#redis) | sim (channels) |
| `REDIS_PASSWORD` | operadores | Redis (usuário `default`) | [recriar o Redis](#redis) | não |
| `KAFKA_INGESTION_`, `KAFKA_RISK_CATALOG_`, `KAFKA_GEOSPATIAL_`, `KAFKA_RISK_EVALUATION_`, `KAFKA_ALERT_ORCHESTRATOR_`, `KAFKA_CHANNELS_`, `KAFKA_REPORTING_`, `KAFKA_TENANTS_BILLING_`, `KAFKA_AUDIT_COMPLIANCE_PASSWORD` | o serviço de mesmo nome (`KafkaSecurity:Password`) | Kafka (usuário SCRAM do serviço, com as ACLs dele) | [kafka-security-init](#kafka) | sim (channels) |
| `KAFKA_DEAD_LETTER_REPLAY_PASSWORD` | operadores, com `tools/src/Sentinel.DeadLetterReplay` | Kafka (usuário `dead-letter-replay`) | [kafka-security-init](#kafka) | não |
| `KAFKA_ADMIN_PASSWORD` | o broker (entre brokers), o `kafka-init`, o Kafka UI e operadores | Kafka (superusuário `admin`) | [recriar o Kafka](#kafka) | não |
| `KEYCLOAK_ADMIN_PASSWORD`, `KEYCLOAK_DEV_USER_PASSWORD` | operadores; usuários de desenvolvimento `sentinel-dev` e `sentinel-platform-reader` | Keycloak | [recriar o Keycloak](#administrador-e-usuário-de-desenvolvimento-do-keycloak) | não |
| `GRAFANA_ADMIN_PASSWORD` | operadores | Grafana (volume `grafana-data`) | [grafana cli](#grafana) | sim |
| `SENDGRID_API_KEY`, `TWILIO_ACCOUNT_SID` / `TWILIO_AUTH_TOKEN`, `PUSH_API_KEY`, `SIREN_API_KEY` | channels | o provedor | [chave do provedor](#chaves-de-provedores-externos) | não |
| `POLLING_FIRMS_MAP_KEY`, `POLLING_NOAA_TOKEN`, `POLLING_STORMGLASS_API_KEY` | ingestion (polling) | o provedor | [chave do provedor](#chaves-de-provedores-externos) | não |
| `ALERT_WEBHOOK_URL` (se a URL carrega um token) | Grafana Alerting | o destino do webhook | troque no `.env` e recrie `grafana` | não |


## Segredo de cliente do Keycloak

O realm tem a política `sentinel-service-secret-rotation` (`clientPolicies` em `platform/keycloak/realm-sentinel.json`),
aplicada aos clientes confidenciais: quando o Keycloak gera um segredo novo, o anterior continua válido por mais 1 h. O
serviço segue renovando o token com o segredo antigo até ser recriado com o novo, sem nenhum `401`. O segredo não vence
sozinho (a política o deixa válido por 10 anos); a troca é sempre feita pelo script, que para no primeiro erro e não
imprime o segredo:

```bash
COMPOSE_FILE=platform/docker-compose.yml platform/scripts/rotate-client-secret.sh channels
```

Ele confere que o realm tem a política e que o segredo do `.env` vale, pede um segredo novo ao Keycloak em execução
(API de administração, com `KEYCLOAK_ADMIN_USERNAME` / `KEYCLOAK_ADMIN_PASSWORD` do `.env`), grava
`<CLIENTE>_CLIENT_SECRET` no `.env` logo em seguida, confere que o novo e o antigo obtêm token, recria o serviço,
espera o `/health/ready` dele e só então revoga o antigo. Saída esperada:

```text
platform/.env: CHANNELS_CLIENT_SECRET updated.
Keycloak: channels accepts the new secret, and the old one for 1 h.
Service channels recreated with the new secret and ready.
Keycloak: old secret of channels revoked.
```

- Com `--keep-old` o script não revoga o antigo, que vence sozinho dentro da hora: use quando outra cópia do serviço
  (por exemplo, a de um desenvolvedor com User Secrets) ainda usa o segredo antigo.
- Uma falha depois da geração deixa o segredo novo no `.env` e o antigo válido até o fim da hora: recrie o serviço nesse
  intervalo (`docker compose ... up -d --no-deps --force-recreate <serviço>`).
- Um Keycloak que subiu antes de a política entrar no realm não a tem (o realm é importado só quando o container é
  criado), e o script para sem trocar nada: recrie o `keycloak` antes.
- O serviço `keycloak` não tem volume: ao ser recriado, importa o realm de novo com os segredos do `.env`, sem o segredo
  anterior. Como o script grava o `.env`, o segredo novo sobrevive à recriação (verificado).
- Confira: `docker logs <serviço>` sem `401` nas chamadas a outros serviços, e o `/health/ready` do serviço.

## PostgreSQL

Cada serviço entra com um papel próprio (`ingestion_app`, `risk_catalog_app`, `alert_orchestrator_app`, `channels_app`,
`tenants_billing_app`, `reporting_app`), com `CONNECT` só no próprio banco e leitura e escrita de linhas, sem DDL. Os
papéis são criados por `platform/init-db/postgres/4-service-roles.sh` com as senhas `<SERVIÇO>_DB_PASSWORD` do `.env`
(`INGESTION_WRITE_DB_PASSWORD` no ingestion). O papel do `POSTGRES_USER` é o admin: dono das tabelas e usado pelos
scripts de esquema, por nenhum serviço. As conexões já abertas continuam autenticadas depois da troca, então o serviço
segue respondendo até ser recriado.

Papel de um serviço (exemplo: channels):

```bash
cd platform
NEW="$(openssl rand -base64 32 | tr -d '/+=\n')"
ADMIN="$(grep '^POSTGRES_USER=' .env | cut -d= -f2)"
# pelo stdin, para a senha não aparecer na lista de processos
printf "ALTER ROLE channels_app PASSWORD '%s';\n" "$NEW" | docker exec -i postgres psql -q -U "$ADMIN" -d postgres
```

Troque `CHANNELS_DB_PASSWORD` no `.env` (edite o arquivo; não passe a senha em linha de comando) e recrie só o
`channels`. Verificado: a senha antiga passa a ser recusada e o serviço volta com `/health/ready` em `200`.

Admin: o mesmo `ALTER ROLE` com `"$ADMIN"` no lugar do papel, e troque `POSTGRES_PASSWORD` no `.env`; nenhum serviço
precisa ser recriado. As variáveis do container `postgres` só valem na criação do volume; depois disso as senhas são as do
`ALTER ROLE`.

**Volume criado antes dos papéis por serviço:** o `4-service-roles.sh` só roda sozinho num volume novo. Num volume
existente, recrie o `postgres` (para ele receber as variáveis novas), rode o script e recrie os seis serviços:

```bash
cd platform
docker compose -f docker-compose.yml up -d --no-deps postgres
docker exec postgres bash /docker-entrypoint-initdb.d/4-service-roles.sh
docker compose -f docker-compose.yml up -d --no-deps --force-recreate ingestion risk-catalog alert-orchestrator channels reporting tenants-billing
```

O script é idempotente: um papel que já existe mantém a senha (troque-a com `ALTER ROLE`) e os grants são aplicados de
novo. Verificado num volume existente.

## MongoDB

Cada serviço tem um usuário no próprio banco (`platform/init-db/mongodb/1-database.js`). Exemplo para o risk-evaluation:

```bash
cd platform
NEW="$(openssl rand -base64 32 | tr -d '/+=\n')"
printf 'db.getSiblingDB("RiskEvaluationDatabase").changeUserPassword("risk_evaluation_app", "%s")\n' "$NEW" |
  docker exec -i mongodb mongosh --quiet -u "$(grep '^MONGO_INITDB_ROOT_USERNAME=' .env | cut -d= -f2)" \
    -p "$(grep '^MONGO_INITDB_ROOT_PASSWORD=' .env | cut -d= -f2-)" --authenticationDatabase admin
```

Troque `RISK_EVALUATION_DB_PASSWORD` no `.env` e recrie `risk-evaluation`. Os outros usuários: `ingestion_app` em
`IngestionReadDatabase` (`INGESTION_READ_DB_PASSWORD`, serviço `ingestion`) e `audit_compliance_app` em
`AuditComplianceDatabase` (`AUDIT_COMPLIANCE_DB_PASSWORD`, serviço `audit-compliance`). Para o root, use
`db.getSiblingDB("admin").changeUserPassword("<usuário root>", "<nova>")` e troque `MONGO_INITDB_ROOT_PASSWORD`. As
variáveis do container `mongodb` só valem na criação do volume.

## MinIO

O ingestion entra com um usuário próprio (`MINIO_INGESTION_ACCESS_KEY`, padrão `ingestion_app`) com a política
`ingestion-bucket`: listar, ler e gravar só no bucket `sentinel-ingestion-service` (`platform/init-db/minio`). O container
`minio-init` cria o bucket, a política e o usuário a cada subida da stack, e o ingestion espera ele terminar.

Segredo do ingestion: troque `MINIO_INGESTION_SECRET_KEY` no `.env` e, de dentro de `platform/`, rode o `minio-init`
(ele grava o segredo novo no usuário existente) e recrie o ingestion:

```bash
docker compose -f docker-compose.yml up minio-init
docker compose -f docker-compose.yml up -d --no-deps --force-recreate ingestion
```

Verificado: o segredo antigo passa a ser recusado (`signature ... does not match`) e o novo lista o bucket. Entre os dois
comandos, uma coleta falha, porque o upload do payload bruto vem antes da gravação (`SensorCollectionService`); a
deduplicação libera a reivindicação na falha, então a coleta pode ser repetida e o polling tenta de novo no próximo ciclo.

Root: o MinIO lê `MINIO_ROOT_USER` / `MINIO_ROOT_PASSWORD` do ambiente a cada partida. Troque no `.env` e recrie `minio`
(o `minio-init` usa o root na próxima subida). Não verificado.

## Redis

Cada serviço entra no Redis com o próprio usuário ACL (`user=<serviço>` na connection string, senha
`REDIS_<SERVIÇO>_PASSWORD`), limitado aos prefixos de chave dele e sem comandos perigosos (`FLUSHALL`, `KEYS`, `CONFIG`,
`ACL`...) nem `SCAN`/`RANDOMKEY`, que listariam os nomes das chaves dos outros serviços. O `platform/init-db/redis/start.sh` grava o arquivo de ACL a partir do ambiente do container a cada subida,
fora do volume; o usuário `default`, com `REDIS_PASSWORD`, é só de operadores.

Como as senhas vêm do ambiente do container, uma troca recria o Redis (um `ACL SETUSER` sem recriar seria desfeito no
próximo restart). Mude a variável no `.env` e, de dentro de `platform/`, recrie o Redis e o serviço:

```bash
docker compose -f docker-compose.yml up -d --no-deps --force-recreate redis channels
```

Para `REDIS_PASSWORD`, basta recriar `redis`. Durante a recriação, os seis serviços ficam sem Redis por alguns segundos e
reconectam sozinhos; o que depende dele (deduplicação, idempotência, cooldowns, caches) falha nesse intervalo, e os
consumidores Kafka tratam a falha como transitória e tentam de novo (ADR-0003). O comportamento de cada serviço nesse
intervalo não foi verificado.

Verificado: depois de recriar `redis` e `channels`, a senha antiga do channels recebe `WRONGPASS`, o channels volta
pronto, e os outros cinco serviços reconectam e ficam saudáveis.

## Kafka

Cada serviço entra no Kafka com o próprio usuário SASL/SCRAM-SHA-512 (`KafkaSecurity:Username` / `Password`, aplicados
a todo produtor, consumidor e cliente de administração por `KafkaClientSecurity` de `libs/src/Sentinel.Messaging`), e as
ACLs de `platform/init-db/kafka/acls.sh` dizem o que cada um lê, publica e com que grupos de consumo; o resto é negado.
Usuários e ACLs ficam no ZooKeeper e são gravados pelo `kafka-security-init` (`init-db/kafka/scram-users.sh` e
`acls.sh`) a cada subida, antes do broker. O broker lê a troca do ZooKeeper sem reiniciar; conexões já autenticadas seguem abertas, e a
senha nova vale a partir da próxima autenticação.

Para trocar a senha de um serviço, mude a variável no `.env` e, de dentro de `platform/`, grave os usuários de novo e
recrie o serviço:

```bash
docker compose -f docker-compose.yml run --rm --no-deps kafka-security-init
docker compose -f docker-compose.yml up -d --no-deps --force-recreate channels
```

Entre os dois comandos, o serviço mantém as conexões que já tinha, mas uma reconexão com a senha antiga é recusada.

A senha de `admin` também é a do broker entre brokers e a do Kafka UI, lida do ambiente na subida. Para trocá-la,
recrie o Kafka depois do `kafka-security-init`:

```bash
docker compose -f docker-compose.yml run --rm --no-deps kafka-security-init
docker compose -f docker-compose.yml up -d --force-recreate kafka kafka-init kafkaui
```

O Kafka não tem volume: recriá-lo perde as mensagens que ainda não foram consumidas, e o `kafka-init` cria os tópicos de
novo (usuários e ACLs ficam no ZooKeeper e sobrevivem; os comandos são idempotentes). Os consumidores seguem do
começo dos tópicos recriados.

Verificado: depois do `kafka-security-init` e da recriação do channels, a senha antiga é recusada (`invalid credentials`),
e o channels volta pronto, no grupo `channels-service-group`. A troca da senha de `admin` não foi testada.

### Senha do ZooKeeper

O ZooKeeper ouve só por TLS, na porta 2182 da rede do compose (sem a 2181 em texto puro; certificado em
[Certificado TLS do Kafka](#certificado-tls-do-kafka)), e aceita só sessões autenticadas por SASL DIGEST-MD5, com o
usuário `kafka` e a senha `ZK_KAFKA_PASSWORD`
(sem aspas nem barras invertidas). O ZooKeeper, o broker e o `kafka-security-init` leem a senha do ambiente na subida,
e `init-db/kafka/zookeeper-jaas.sh` escreve o arquivo JAAS num diretório temporário do container (modo 600). Os
znodes do Kafka têm ACL do usuário `kafka`, não da senha, então trocá-la não exige migrar nada, mas os três precisam da
mesma senha: mude a variável no `.env` e recrie o ZooKeeper e o broker juntos, de dentro de `platform/`:

```bash
docker compose -f docker-compose.yml up -d --force-recreate zookeeper kafka-security-init kafka kafka-init
```

O ZooKeeper não tem volume nomeado: recriar o container mantém o volume anônimo dele, mas um `down` o descarta, e o
`kafka-security-init` grava usuários e ACLs de novo na subida seguinte.

Para inspecionar o ZooKeeper, entre por TLS como `kafka` (um cliente sem TLS ou que conecta por um nome fora do
certificado perde a conexão; um sem autenticação recebe a sessão fechada, e um com a senha errada, `AuthFailed`):

```bash
set -a; . ./.env; set +a
docker run --rm --network platform_sentinel-network -e ZK_KAFKA_PASSWORD \
  -e KAFKA_OPTS="-Dzookeeper.client.secure=true -Dzookeeper.clientCnxnSocket=org.apache.zookeeper.ClientCnxnSocketNetty -Dzookeeper.ssl.trustStore.type=PEM -Dzookeeper.ssl.trustStore.location=/ca/ca.crt -Dzookeeper.ssl.hostnameVerification=true" \
  -v "$PWD/init-db/kafka:/init:ro" -v platform_kafka-ca:/ca:ro \
  --entrypoint /bin/bash confluentinc/cp-kafka:7.6.0 /init/zookeeper-jaas.sh client \
  zookeeper-shell zookeeper:2182 getAcl /config/users
```

Para voltar a um ZooKeeper sem autenticação (reverter esta mudança num ambiente que já subiu com ela), rode antes
`zookeeper-security-migration --zookeeper.acl=unsecure` como `kafka`, ou o broker sem SASL não consegue mais alterar os
znodes.

Verificado na stack local: cliente sem autenticação e cliente com a senha errada recusados; `/config/users` (as
credenciais SCRAM) com ACL só de `sasl:kafka`; migração de um ZooKeeper já usado pelo broker sem reiniciá-lo; subida da
stack inteira com ZooKeeper vazio e o pipeline até o alert-orchestrator com lag 0; troca da senha com o comando acima,
sem reinício do broker e com os serviços prontos. Para o TLS: certificado validado pela CA e pelo nome `zookeeper`
(TLS 1.2, ECDHE-RSA-AES128-GCM-SHA256; o ZooKeeper 3.8 não negocia TLS 1.3 nesta configuração), e recusados um
cliente sem TLS na 2182, um cliente na 2181 e um cliente TLS que conecta pelo IP. O `kafka-security-init` passou a levar
cerca de 3 min numa subida, uma conexão TLS por chamada de `kafka-acls`.

### Certificado TLS do Kafka

Os dois listeners do broker usam `SASL_SSL` (ADR-0021), e o ZooKeeper, TLS na porta 2182. O `kafka-certs-init`
(`init-db/kafka/certs.sh`) cria, na primeira subida, uma CA local e dois certificados de 825 dias: o do broker, válido
para `kafka` e `localhost`, e o do ZooKeeper, válido para `zookeeper`. Eles ficam em quatro volumes: `kafka-ca-key` (a
chave da CA, só esse container), `kafka-ca` (o `ca.crt`, montado só leitura nos serviços em `/etc/sentinel/kafka`, que o
leem por `KafkaSecurity:CaLocation`, e no `kafka-security-init`), `kafka-broker-tls` (a chave e o certificado do broker,
só o broker, que também valida o ZooKeeper pelo `ca.crt` dali) e `zookeeper-tls` (a chave e o certificado do ZooKeeper,
só ele). A cada subida ele reaproveita o que existe e reemite cada certificado quando faltam menos de 30 dias para
expirar. Nenhuma chave vai para o `.env` ou para o repositório.

Para renovar o certificado do broker antes disso (por exemplo, se a chave dele vazou), de dentro de `platform/`:

```bash
docker run --rm -u 0 -v platform_kafka-broker-tls:/b --entrypoint rm confluentinc/cp-kafka:7.6.0 /b/broker.pem
docker compose -f docker-compose.yml run --rm --no-deps kafka-certs-init
docker compose -f docker-compose.yml up -d --no-deps --force-recreate kafka kafka-init
```

A CA não muda, então os serviços não precisam ser recriados: reconectam ao broker novo sozinhos. Como em toda recriação
do Kafka, as mensagens não consumidas se perdem. O certificado do ZooKeeper se renova do mesmo jeito, com o volume
`platform_zookeeper-tls`, o arquivo `zookeeper.pem` e a recriação de `zookeeper`: o broker reconecta sozinho, sem
reiniciar, e os tópicos continuam (verificado).

Para trocar a CA (por exemplo, se a chave dela vazou), apague os quatro volumes e suba a stack de novo; serviços,
`kafka-init` e Kafka UI passam a ler a CA nova na subida:

```bash
docker compose -f docker-compose.yml down
docker volume rm platform_kafka-ca-key platform_kafka-ca platform_kafka-broker-tls platform_zookeeper-tls
docker compose -f docker-compose.yml up -d
```

Um cliente no host (como a ferramenta de replay, `docs/operations/dead-letter-replay.md`) precisa do `ca.crt`:

```bash
docker run --rm -v platform_kafka-ca:/ca:ro --entrypoint cat confluentinc/cp-kafka:7.6.0 /ca/ca.crt > /tmp/sentinel-kafka-ca.crt
```

Verificado em 2026-12-26: o handshake é TLS 1.3 e valida o nome (`kafka` e `localhost` passam, outro nome falha com
`Hostname mismatch`), um cliente sem TLS é recusado, e o pipeline corre com lag 0 em todos os grupos. A renovação acima
foi feita com a stack no ar: certificado com outro serial e serviços prontos, sem erro de TLS. A troca da CA não foi
testada.

## Administrador e usuário de desenvolvimento do Keycloak

Sem volume, o Keycloak cria o admin (`KC_BOOTSTRAP_ADMIN_*`) e importa o realm a cada recriação. Troque
`KEYCLOAK_ADMIN_PASSWORD` ou `KEYCLOAK_DEV_USER_PASSWORD` no `.env` e recrie `keycloak`. Efeitos da recriação:

- mudanças feitas no console ou pela API de administração (fora os segredos de cliente, que vêm do `.env`) se perdem;
- o realm não versiona chaves de assinatura, então o Keycloak gera chaves novas: tokens de usuário emitidos antes deixam
  de valer. Ao receber o primeiro token assinado com a chave nova, cada API relê as chaves do Keycloak antes de validá-lo
  (`AddSentinelAuthentication`), então esse token é aceito; uma releitura por API a cada 5 min, no máximo. Depois dessa
  releitura, tokens assinados com a chave antiga são recusados: a lib desliga a configuração "last known good" do
  IdentityModel, que os aceitaria por até 1 h. Antes dela (a API ainda não recebeu um token novo), as chaves em cache
  ainda incluem a antiga, e esses tokens valem até vencer (5 min). Uma chamada
  entre serviços que recebe `401` (token de serviço emitido com a chave antiga) é reenviada uma vez com um token novo
  (`ServiceTokenHandler`), então não é preciso recriar os serviços com cliente (verificado: a chamada do ingestion ao
  geospatial respondeu `401` e, no reenvio, `200`).

Não verificado como procedimento de rotação; a reimportação com os segredos do `.env` foi verificada.

## Grafana

`GRAFANA_ADMIN_PASSWORD` só vale na criação do admin (volume `grafana-data`). Para trocar depois, troque o valor no
`.env` (para uma futura recriação do volume) e aplique no Grafana em execução:

```bash
grep '^GRAFANA_ADMIN_PASSWORD=' platform/.env | cut -d= -f2- |
  docker exec -i grafana grafana cli admin reset-admin-password --password-from-stdin
```

Verificado: a senha antiga passa a responder `401` em `/api/org` e a nova `200`.

## Chaves de provedores externos

1. Crie uma chave nova no console do provedor. Onde o provedor permite duas chaves ativas, mantenha a antiga até o passo 4.
2. Troque a variável no `.env` e recrie o serviço (`channels` para SendGrid, Twilio, push e sirene; `ingestion` para FIRMS,
   NOAA e Stormglass).
3. Confira: uma entrega no canal (o channels registra a falha por canal em `delivery_attempts` e no log) ou a próxima
   coleta do polling no log do ingestion.
4. Revogue a chave antiga no provedor.

Não verificado: a stack local roda sem chaves de provedor.

## Lacunas

- **Sem gerenciador de segredos.** As regras pedem Azure Key Vault ou o gerenciador aprovado fora do ambiente local
  (`.claude/rules/configuration.md`); nada disso está configurado. Fica para o deploy em Kubernetes.
- **ZooKeeper em vez de KRaft.** O ZooKeeper exige TLS e autenticação desde 2026-12-26, mas o Kafka 3.6 da imagem
  ainda depende dele; o modo KRaft, que o elimina (e é o único no Kafka 4), segue em aberto.
- **CA local sem revogação.** A CA do Kafka é criada pelo próprio compose e não tem lista de revogação: um certificado
  vazado deixa de valer só com a troca da CA.
- **Reenvio só até 1 MiB.** O `ServiceTokenHandler` lê para a memória, antes do primeiro envio, um corpo que não pode
  ser lido duas vezes (stream), para reenviá-lo com o token novo após um `401`; acima de 1 MiB o corpo é enviado uma vez
  e o `401` volta ao chamador. Nenhum cliente de serviço envia corpos desse tamanho hoje.
