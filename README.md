# Sentinel — Plataforma de Risco e Alerta de Eventos Naturais

[![Status](https://img.shields.io/badge/status-em%20desenvolvimento-yellow)]()
[![.NET](https://img.shields.io/badge/.NET-9.0-512BD4)]()
[![License](https://img.shields.io/badge/license-MIT-blue)](./LICENSE)

Plataforma distribuída para **detectar, avaliar e alertar** sobre eventos naturais: chuvas extremas, enchentes, deslizamentos, incêndios e terremotos. Ela recebe leituras de sensores e de fontes externas, calcula o risco por região, abre janelas de alerta e notifica por vários canais. É multi-tenant, com trilha de auditoria.

- **Arquitetura:** microsserviços, um por contexto delimitado, com DDD, Clean Architecture, CQRS onde se aplica e integração por eventos no Kafka.
- **Stack:** .NET 9, PostgreSQL, MongoDB, Redis, Kafka, Elasticsearch, MinIO, e Grafana, Prometheus, Loki e Tempo para observabilidade.

## Serviços

Cada serviço expõe seu contrato em `/api/v1/<serviço>`, com autenticação JWT. A porta é a publicada pelo `platform/docker-compose.yml`.

| Serviço | Porta | Responsabilidade |
|---|---|---|
| `api-gateway` | 7000 | Roteia `/gateway/v1/<serviço>` para cada API (Ocelot), com rate limit por IP; só repassa requisições com token válido do Keycloak |
| `ingestion` | 7001 | Recebe coletas de sensores por HTTP e consulta fontes externas (USGS, NASA FIRMS, NOAA CDO, Stormglass); publica os eventos detectados pelo outbox transacional |
| `risk-catalog` | 7002 | Tipos de evento, severidades, curvas IDF, matrizes de risco e parâmetros regionais; publica cada versão do catálogo |
| `geospatial` | 7003 | Operações geométricas (NetTopologySuite) e busca de eventos por raio ou polígono (Elasticsearch) |
| `risk-evaluation` | 7004 | Calcula o risco de cada evento com a cópia local do catálogo publicado e o envia ao alert-orchestrator |
| `alert-orchestrator` | 7005 | Janelas de alerta: quórum de sinais, cooldown, escalonamento e expiração |
| `tenants-billing` | 7006 | Tenants, planos, status do tenant e uso mensal contra os limites do plano |
| `audit-compliance` | 7007 | Registros de auditoria imutáveis, consultas e exportação em CSV ou JSON |
| `channels` | 7008 | Entrega de notificações (SMS e WhatsApp via Twilio, e-mail via SendGrid, push, MQTT, sirene) com retry, fallback e DLQ |
| `reporting` | 7009 | Dashboards, análises e exportações a partir dos alertas e entregas |

O fluxo principal é **sensor → avaliação de risco → janela de alerta → notificação**. Uso, relatórios e auditoria são alimentados por eventos (ADRs 0008 a 0012).

## Pré-requisitos

- Docker e Docker Compose.
- .NET SDK **9.0.115**, fixado em `global.json`. É necessário só para compilar e testar fora dos containers.

## Como rodar localmente

1. Copie o arquivo de ambiente e preencha as chaves:

   ```bash
   cp platform/.env.example platform/.env
   ```

   Os itens obrigatórios são a senha do administrador do Keycloak (`KEYCLOAK_ADMIN_PASSWORD`), a do usuário de desenvolvimento (`KEYCLOAK_DEV_USER_PASSWORD`) e os segredos `*_CLIENT_SECRET`, um por serviço que chama outro, aleatórios e todos diferentes; sem eles o compose não sobe. Troque também as senhas dos bancos (`POSTGRES_PASSWORD`, `MONGO_INITDB_ROOT_PASSWORD` e as dos usuários de serviço do MongoDB, `*_DB_PASSWORD`); use valores sem caracteres especiais de URL, porque eles entram nas connection strings. As fontes externas de polling vêm desligadas (`POLLING_<FONTE>_ENABLED`) e os provedores de notificação (SendGrid, Twilio) são opcionais. Nunca coloque chaves em `appsettings*.json`.

2. Suba a plataforma:

   ```bash
   docker compose -f platform/docker-compose.yml up -d
   ```

   O container `kafka-init` cria os tópicos. Os scripts de `platform/init-db` criam os bancos, os esquemas e os usuários, só na primeira subida de cada volume: depois de mudar um script ou uma senha de banco, recrie o volume (`docker compose -f platform/docker-compose.yml down -v` apaga todos os dados locais). A stack inteira usa cerca de 4 GB de RAM; kibana e kafka-ui são opcionais e podem ficar de fora (`up -d` com a lista de serviços). As migrations não rodam na subida dos serviços.

3. Para parar:

   ```bash
   docker compose -f platform/docker-compose.yml down
   ```

### Acessos locais

| O quê | Endereço |
|---|---|
| APIs | `http://localhost:7001` a `7009`, ou pelo gateway em `http://localhost:7000/gateway/v1/<serviço>` |
| Health checks | `/health/live` e `/health/ready` em cada serviço, sem autenticação |
| Documentação da API (Scalar) | `/scalar` em cada serviço, em ambiente `Development` |
| Grafana | `http://localhost:3000` (`GRAFANA_ADMIN_USER` / `GRAFANA_ADMIN_PASSWORD` do `platform/.env`), com dashboards e alertas já provisionados |
| Prometheus | `http://localhost:9090` |
| Kafka UI | `http://localhost:8080` |
| Kibana | `http://localhost:5601` |
| Keycloak | `http://localhost:8081/admin` (`KEYCLOAK_ADMIN_USERNAME` / `KEYCLOAK_ADMIN_PASSWORD`), realm `sentinel` |
| MinIO | `http://localhost:9001` |

### Autenticação

O provedor de identidade é o Keycloak do compose, com o realm `sentinel` versionado em `platform/keycloak/realm-sentinel.json`. As APIs aceitam só tokens RS256 dele (emissor `http://localhost:8081/realms/sentinel`, audiência `sentinel`). Os papéis ficam na claim `role` (`<Serviço>.Admin`, `.Read`, `.Write`), e os tenants na claim `tenant_id`, que pode ter vários valores. Os serviços que chamam outros obtêm o próprio token por client credentials. O modelo está no [ADR-0020](./docs/adr/ADR-0020-identity-provider.md), que substitui em parte o [ADR-0002](./docs/adr/ADR-0002-service-authentication.md).

Para chamar uma API localmente, peça um token do usuário `sentinel-dev`, que tem todos os papéis e o tenant `KEYCLOAK_DEV_TENANT_ID`:

```bash
TOKEN=$(curl -s http://localhost:8081/realms/sentinel/protocol/openid-connect/token \
  -d grant_type=password -d client_id=sentinel-cli \
  -d username=sentinel-dev --data-urlencode "password=$KEYCLOAK_DEV_USER_PASSWORD" | jq -r .access_token)

curl -H "Authorization: Bearer $TOKEN" http://localhost:7008/api/v1/tenants-billing/plans
```

O token vale 5 minutos. Para dar outros tenants ou papéis a um usuário, edite o atributo `tenant_id` e os papéis de realm no console do Keycloak. O realm só é importado quando ainda não existe: depois de mudar o arquivo, recrie o container (`docker compose -f platform/docker-compose.yml up -d --force-recreate keycloak`).

## Build e testes

O repositório tem uma única solução, `Sentinel.sln`, com todos os projetos.

```bash
dotnet build Sentinel.sln
dotnet test Sentinel.sln

# um projeto ou um teste
dotnet test services/geospatial/tests/Geospatial.UnitTests
dotnet test services/geospatial/tests/Geospatial.UnitTests --filter "FullyQualifiedName~GeoPointTests"
```

- **Unitários:** xUnit e Moq.
- **Integração:** `WebApplicationFactory` e Testcontainers (PostgreSQL, MongoDB, Redis, Kafka, MinIO), portanto precisam do Docker.
- **Contrato entre serviços:** o mesmo exemplo de JSON é testado no produtor e no consumidor.

As versões de pacotes NuGet ficam só em `Directory.Packages.props`.

O CI (`.github/workflows/ci.yml`) roda em pushes e pull requests para `develop` e `master`: restore, `dotnet build -c Release -warnaserror`, `dotnet format whitespace --verify-no-changes` e `dotnet test` com resultados TRX e cobertura Cobertura publicados no artifact `test-results`.

## Estrutura do repositório

```text
sentinel/
├─ libs/                      # bibliotecas técnicas compartilhadas (ADR-0017)
│  ├─ src/Sentinel.<Área>
│  └─ tests/Sentinel.<Área>.Tests
├─ tools/                     # ferramentas de operação (replay das dead-letters)
│  ├─ src/Sentinel.DeadLetterReplay
│  └─ tests/Sentinel.DeadLetterReplay.Tests
├─ services/<serviço>/
│  ├─ src/<Serviço>.{Api,Application,Domain,Infrastructure}
│  ├─ tests/<Serviço>.{UnitTests,IntegrationTests}
│  └─ Dockerfile
├─ platform/
│  ├─ docker-compose.yml, .env.example
│  ├─ config/                 # assinaturas de polling do ingestion
│  ├─ init-db/{postgres,mongodb}
│  └─ observability/{grafana,prometheus,tempo}
├─ docs/
│  ├─ constitution.md         # regras arquiteturais obrigatórias
│  ├─ RFC-Arquitetura.md
│  ├─ services/               # especificação e estado de cada serviço
│  ├─ adr/                    # decisões de arquitetura
│  ├─ compliance/             # relatório de validação dos serviços
│  ├─ operations/             # procedimentos de operação
│  ├─ claude-code/            # hooks, agents e skills do Claude Code
│  └─ diagrams/               # diagramas Mermaid (entities/: um por serviço)
├─ Directory.Packages.props, global.json
└─ Sentinel.sln
```

O `ingestion` é a exceção do CQRS completo: tem `Infrastructure.Write` (PostgreSQL, outbox, Kafka, MinIO, Redis) e `Infrastructure.Read` (MongoDB). Os serviços não compartilham bancos de dados nem código de domínio; o código técnico comum fica em `libs/` (ADR-0017).

## Documentação

O ponto de entrada é o [índice da documentação](./docs/README.md).

- [Constituição do projeto](./docs/constitution.md): regras arquiteturais obrigatórias.
- [RFC de arquitetura](./docs/RFC-Arquitetura.md).
- [Especificações dos serviços](./docs/services/README.md): desenho de cada serviço e a seção "Estado da implementação", com a data em que foi conferida no código.
- [ADRs](./docs/adr/README.md): índice das decisões de arquitetura, do audit-compliance aos contratos do pipeline (uso, relatórios e auditoria).
- [Relatório de validação](./docs/compliance/services-validation.md): achados e decisões por serviço, com a lista dos itens abertos no início.
- [Reprocessar dead-letters](./docs/operations/dead-letter-replay.md): qual caminho usar para cada dead-letter e a ferramenta de replay dirigido.
- [Rotação de segredos](./docs/operations/secret-rotation.md): como trocar cada segredo do `platform/.env` e as lacunas que ainda existem.
- [Diagramas](./docs/diagrams/README.md): arquitetura, sequência, domínio e um diagrama de classes por serviço.
- [CLAUDE.md](./CLAUDE.md): guia técnico condensado do repositório.
- [Claude Code](./docs/claude-code/README.md): hooks, subagents e skills que aplicam a constituição no desenvolvimento assistido.

## Roadmap

| Situação | Itens |
|---|---|
| Feito | Os 10 serviços com contrato `/api/v1`, autenticação JWT e isolamento por tenant; consumo Kafka confiável com DLQ e replay dirigido das dead-letters; outbox no ingestion, alert-orchestrator e tenants-billing (ADR-0014); bloqueio da ingestão no hard limit de eventos (ADR-0015); medição de requisições de API por tenant (ADR-0016); bibliotecas técnicas compartilhadas em `libs/` (ADR-0017); polling de fontes externas; pipeline sensor → risco → alerta → notificação; medição de uso, relatórios e auditoria por eventos; observabilidade (logs, métricas, traces, dashboards, alertas); CI com build, formatação, testes e cobertura |
| Planejado | Deploy em Kubernetes (Helm, autoescala); Keycloak fora do ambiente local (banco, TLS, login de usuários finais) |

## Licença

[MIT](./LICENSE)
