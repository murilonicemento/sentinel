# Rotação de segredos

Procedimento para a stack do `platform/docker-compose.yml`, onde os segredos ficam em `platform/.env` (fora do git).
Verificado em 2026-12-25 para o segredo de cliente do Keycloak, a senha do PostgreSQL, a senha de um usuário de serviço
do MongoDB e a senha de admin do Grafana; os demais itens estão marcados como não verificados. Ambientes publicados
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
| `POSTGRES_PASSWORD` | ingestion, risk-catalog, alert-orchestrator, channels, reporting, tenants-billing | PostgreSQL (papel `POSTGRES_USER`) | [ALTER ROLE](#postgresql) | sim |
| `INGESTION_READ_DB_PASSWORD`, `RISK_EVALUATION_DB_PASSWORD`, `AUDIT_COMPLIANCE_DB_PASSWORD` | ingestion (leitura), risk-evaluation, audit-compliance | MongoDB (usuário do banco do serviço) | [changeUserPassword](#mongodb) | sim (risk-evaluation) |
| `MONGO_INITDB_ROOT_PASSWORD` | operadores e o script de inicialização | MongoDB (`admin`) | [changeUserPassword](#mongodb) no banco `admin` | não |
| `MINIO_ROOT_USER` / `MINIO_ROOT_PASSWORD` | ingestion (`MinIO:AccessKey` / `SecretKey`) | MinIO | [recriar MinIO e ingestion juntos](#minio) | não |
| `KEYCLOAK_ADMIN_PASSWORD`, `KEYCLOAK_DEV_USER_PASSWORD` | operadores; usuário de desenvolvimento `sentinel-dev` | Keycloak | [recriar o Keycloak](#administrador-e-usuário-de-desenvolvimento-do-keycloak) | não |
| `GRAFANA_ADMIN_PASSWORD` | operadores | Grafana (volume `grafana-data`) | [grafana cli](#grafana) | sim |
| `SENDGRID_API_KEY`, `TWILIO_ACCOUNT_SID` / `TWILIO_AUTH_TOKEN`, `PUSH_API_KEY`, `SIREN_API_KEY` | channels | o provedor | [chave do provedor](#chaves-de-provedores-externos) | não |
| `POLLING_FIRMS_MAP_KEY`, `POLLING_NOAA_TOKEN`, `POLLING_STORMGLASS_API_KEY` | ingestion (polling) | o provedor | [chave do provedor](#chaves-de-provedores-externos) | não |
| `ALERT_WEBHOOK_URL` (se a URL carrega um token) | Grafana Alerting | o destino do webhook | troque no `.env` e recrie `grafana` | não |

Redis e Kafka não têm autenticação na stack (ver [Lacunas](#lacunas)).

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

Todos os serviços usam o mesmo papel (`POSTGRES_USER`). As conexões já abertas continuam autenticadas depois da troca,
então o serviço segue respondendo até ser recriado (verificado com `/health/ready`, que testa o PostgreSQL).

```bash
cd platform
NEW="$(openssl rand -base64 32 | tr -d '/+=\n')"
USER_NAME="$(grep '^POSTGRES_USER=' .env | cut -d= -f2)"
# pelo stdin, para a senha não aparecer na lista de processos
printf "ALTER ROLE \"%s\" PASSWORD '%s';\n" "$USER_NAME" "$NEW" | docker exec -i postgres psql -q -U "$USER_NAME" -d postgres
```

Depois, troque `POSTGRES_PASSWORD` no `.env` (edite o arquivo; não passe a senha em linha de comando) e recrie os seis
serviços: `docker compose -f docker-compose.yml up -d --no-deps --force-recreate ingestion risk-catalog alert-orchestrator channels reporting tenants-billing`.
O `POSTGRES_PASSWORD` do container `postgres` só vale na criação do volume; depois disso a senha é a do `ALTER ROLE`.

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

O MinIO lê as credenciais de root do ambiente a cada partida, e o ingestion usa essas mesmas credenciais. Troque
`MINIO_ROOT_PASSWORD` no `.env` e recrie os dois juntos, de dentro de `platform/`:
`docker compose -f docker-compose.yml up -d --no-deps --force-recreate minio ingestion`. Durante a recriação, uma coleta
falha, porque o upload do payload bruto vem antes da gravação (`SensorCollectionService`); a deduplicação libera a
reivindicação na falha, então a coleta pode ser repetida e o polling tenta de novo no próximo ciclo. Não verificado.

## Administrador e usuário de desenvolvimento do Keycloak

Sem volume, o Keycloak cria o admin (`KC_BOOTSTRAP_ADMIN_*`) e importa o realm a cada recriação. Troque
`KEYCLOAK_ADMIN_PASSWORD` ou `KEYCLOAK_DEV_USER_PASSWORD` no `.env` e recrie `keycloak`. Efeitos da recriação:

- mudanças feitas no console ou pela API de administração (fora os segredos de cliente, que vêm do `.env`) se perdem;
- o realm não versiona chaves de assinatura, então o Keycloak gera chaves novas: tokens de usuário emitidos antes deixam
  de valer, e as chamadas entre serviços recebem `401` até o token de serviço em cache vencer (até 300 s). Recrie
  também os cinco serviços com cliente (`ingestion`, `risk-catalog`, `risk-evaluation`, `alert-orchestrator`,
  `channels`) para não esperar.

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
- **PostgreSQL com um papel só.** Os seis serviços usam o mesmo papel do `POSTGRES_USER`: trocar a senha obriga a recriar
  todos, e um vazamento dá acesso a todos os bancos. O ideal é um papel por serviço, com acesso só ao próprio banco.
- **ingestion usa o root do MinIO.** O ideal é um usuário do MinIO com acesso só ao bucket `sentinel-ingestion-service`.
- **Redis e Kafka sem autenticação.** O Kafka ganha SASL/ACL num item próprio do roadmap; o Redis não tem item ainda.
- **O token de serviço não é renovado após um `401`.** `ServiceTokenHandler` usa o token em cache até ele vencer, por isso a
  recriação do Keycloak pede recriar os serviços com cliente.
