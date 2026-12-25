# Rotação de segredos

Procedimento para a stack do `platform/docker-compose.yml`, onde os segredos ficam em `platform/.env` (fora do git).
Verificado em 2026-12-25 para o segredo de cliente do Keycloak, as senhas do PostgreSQL (admin e papel de serviço), a
senha de um usuário de serviço do MongoDB, o usuário do ingestion no MinIO, a senha do Redis e a senha de admin do
Grafana; os demais itens estão marcados como não verificados. Ambientes publicados
ainda não existem: não há gerenciador de segredos configurado (ver [Lacunas](#lacunas)).

## Regras

- **Ordem:** crie o segredo novo, aplique-o em quem o valida, atualize quem o usa, confira que funciona e só então
  revogue o antigo (`.claude/rules/backward-compatibility.md`). Quando o sistema que valida aceita um só valor por vez
  (todos os itens abaixo, exceto as chaves de provedores que aceitam duas ativas), a troca no validador e a recriação de
  quem usa ficam no mesmo passo, uma logo depois da outra.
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
| `REDIS_PASSWORD` | ingestion, risk-catalog, risk-evaluation, alert-orchestrator, channels, reporting | Redis (`requirepass`) | [recriar o Redis e quem usa](#redis) | sim |
| `KEYCLOAK_ADMIN_PASSWORD`, `KEYCLOAK_DEV_USER_PASSWORD` | operadores; usuário de desenvolvimento `sentinel-dev` | Keycloak | [recriar o Keycloak](#administrador-e-usuário-de-desenvolvimento-do-keycloak) | não |
| `GRAFANA_ADMIN_PASSWORD` | operadores | Grafana (volume `grafana-data`) | [grafana cli](#grafana) | sim |
| `SENDGRID_API_KEY`, `TWILIO_ACCOUNT_SID` / `TWILIO_AUTH_TOKEN`, `PUSH_API_KEY`, `SIREN_API_KEY` | channels | o provedor | [chave do provedor](#chaves-de-provedores-externos) | não |
| `POLLING_FIRMS_MAP_KEY`, `POLLING_NOAA_TOKEN`, `POLLING_STORMGLASS_API_KEY` | ingestion (polling) | o provedor | [chave do provedor](#chaves-de-provedores-externos) | não |
| `ALERT_WEBHOOK_URL` (se a URL carrega um token) | Grafana Alerting | o destino do webhook | troque no `.env` e recrie `grafana` | não |

O Kafka não tem autenticação na stack (ver [Lacunas](#lacunas)).

## Segredo de cliente do Keycloak

Use o script, que para no primeiro erro, não imprime o segredo e só grava o `.env` depois que o Keycloak aceitou o
valor novo e recusou o antigo:

```bash
COMPOSE_FILE=platform/docker-compose.yml platform/scripts/rotate-client-secret.sh channels
```

Ele gera o segredo, troca-o no cliente pelo Keycloak em execução (API de administração, com
`KEYCLOAK_ADMIN_USERNAME` / `KEYCLOAK_ADMIN_PASSWORD` do `.env`), confere que o segredo novo obtém token e o antigo não,
grava `<CLIENTE>_CLIENT_SECRET` no `.env` e recria o serviço. Saída esperada:

```text
Keycloak: channels now accepts only the new secret.
platform/.env: CHANNELS_CLIENT_SECRET updated.
Service channels recreated with the new secret.
```

- Entre a troca no Keycloak e a recriação, o serviço usa o token que já tem em cache (vida de 300 s,
  `accessTokenLifespan`); se ele vencer nesse intervalo, a renovação falha até o serviço subir de novo.
- O serviço `keycloak` não tem volume: ao ser recriado, importa o realm de novo com os segredos do `.env`. Como o script
  grava o `.env`, o segredo novo sobrevive à recriação (verificado).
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

O Redis sobe com `--requirepass` a partir de `REDIS_PASSWORD`, e os seis serviços que o usam recebem a senha na
connection string. O valor não fica em volume, então a troca é recriar o Redis e quem o usa no mesmo passo, de dentro de
`platform/`:

```bash
docker compose -f docker-compose.yml up -d --no-deps --force-recreate redis ingestion risk-catalog risk-evaluation alert-orchestrator channels reporting
```

Durante a recriação, os serviços ficam sem Redis por alguns segundos, e o que depende dele (deduplicação, idempotência,
cooldowns, caches) falha nesse intervalo; os consumidores Kafka tratam a falha como transitória e tentam de novo
(ADR-0003). O comportamento de cada serviço nesse intervalo não foi verificado.

Verificado: a senha antiga é recusada e os seis serviços voltam com o check `redis` saudável.

## Administrador e usuário de desenvolvimento do Keycloak

Sem volume, o Keycloak cria o admin (`KC_BOOTSTRAP_ADMIN_*`) e importa o realm a cada recriação. Troque
`KEYCLOAK_ADMIN_PASSWORD` ou `KEYCLOAK_DEV_USER_PASSWORD` no `.env` e recrie `keycloak`. Efeitos da recriação:

- mudanças feitas no console ou pela API de administração (fora os segredos de cliente, que vêm do `.env`) se perdem;
- o realm não versiona chaves de assinatura, então o Keycloak gera chaves novas: tokens de usuário emitidos antes deixam
  de valer. Ao receber o primeiro token assinado com a chave nova, cada API relê as chaves do Keycloak antes de validá-lo
  (`AddSentinelAuthentication`), então esse token é aceito; uma releitura por API a cada 5 min, no máximo. Tokens
  assinados com a chave antiga continuam aceitos até vencer (5 min): o IdentityModel guarda a configuração anterior por
  até 1 h. Numa suspeita de vazamento da chave, isso não corta os tokens já emitidos. Uma chamada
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
- **Sem sobreposição nos segredos de cliente.** O Keycloak aceita um segredo por cliente nesta configuração; a política de
  rotação de segredo de cliente do Keycloak (segredo anterior válido por um período) não está habilitada no realm.
- **Kafka sem autenticação.** Ganha SASL/ACL num item próprio do roadmap.
- **Redis com uma senha só.** Os seis serviços compartilham a mesma senha (sem ACL por usuário), e as chaves de cada um
  se separam só pelo prefixo. ACLs do Redis por serviço ficam para quando houver deploy fora do compose.
- **Tokens da chave antiga valem até vencer.** Depois de uma troca de chaves, as APIs aceitam tokens assinados com a
  chave anterior por até 1 h (configuração "last known good" do IdentityModel), limitados pela vida do token (5 min). Para
  um vazamento da chave de assinatura, que pede corte imediato, é preciso desligar isso no gerenciador de configuração do
  JwtBearer; não foi feito.
- **Reenvio só de corpo em memória.** O `ServiceTokenHandler` reenvia após `401` chamadas sem corpo ou com corpo em
  memória (JSON, bytes); um corpo em stream não pode ser lido de novo e recebe o `401`. Nenhum cliente de serviço usa
  stream hoje.
