# Portal da plataforma: guia de implementação do frontend

Este guia é para quem vai construir, do zero e em repositório próprio, o **portal da plataforma Sentinel**: uma
aplicação web **somente leitura** em que o operador da plataforma vê tenants, planos, eventos, alertas, avaliações de
risco, notificações, relatórios e auditoria de todos os tenants.

O acesso vem do papel `Platform.Read` (`docs/adr/ADR-0022-platform-read-role.md`). O portal **não cria, altera nem
remove nada**, e o backend garante isso: um token com `Platform.Read` recebe `403` em qualquer escrita.

O que está aqui foi conferido no código e nos contratos `docs/openapi/*.v1.json` em 2026-12-26. Quando um contrato
mudar, o arquivo `docs/openapi/<serviço>.v1.json` muda junto (ADR-0018): ele é a fonte de verdade dos tipos.

## Sumário

1. [Escopo](#1-escopo)
2. [Arquitetura](#2-arquitetura)
3. [Stack](#3-stack)
4. [Estrutura do projeto](#4-estrutura-do-projeto)
5. [Ambiente local](#5-ambiente-local)
6. [Autenticação](#6-autenticação)
7. [Convenções da API](#7-convenções-da-api)
8. [Cliente HTTP e tipos](#8-cliente-http-e-tipos)
9. [Catálogo de endpoints](#9-catálogo-de-endpoints)
10. [Telas](#10-telas)
11. [Comportamentos transversais](#11-comportamentos-transversais)
12. [Lacunas do backend](#12-lacunas-do-backend)
13. [Segurança no navegador](#13-segurança-no-navegador)
14. [Testes](#14-testes)
15. [Build e implantação](#15-build-e-implantação)
16. [Plano de entrega](#16-plano-de-entrega)

## 1. Escopo

**Dentro:**

- login pelo Keycloak e saída;
- leitura de todos os recursos listados na [seção 9](#9-catálogo-de-endpoints), de qualquer tenant;
- filtros, paginação, mapas e gráficos sobre esses dados;
- download dos relatórios CSV/JSON do reporting.

**Fora:**

- qualquer `POST`, `PUT`, `PATCH` ou `DELETE` que mude estado (as duas buscas do geospatial são `POST`, mas só leem);
- confirmar alertas, cadastrar tenants, planos, fontes de dados ou catálogo, reprocessar dead letters;
- exportações assíncronas da auditoria (exigem `Audit.Export`) e os estados anterior e posterior de um registro de
  auditoria (exigem `Audit.Sensitive`);
- métricas, logs e traces técnicos: continuam no Grafana (`http://localhost:3000` no compose). O portal só mostra um
  link para ele.

## 2. Arquitetura

```mermaid
flowchart LR
    B[Navegador<br/>SPA React] -- "/gateway/v1/*<br/>Bearer token" --> P[Vite dev server ou nginx<br/>mesma origem]
    P -- proxy --> G[api-gateway :7000<br/>valida o token, rate limit]
    G --> S1[tenants-billing]
    G --> S2[ingestion]
    G --> S3[alert-orchestrator]
    G --> S4[channels]
    G --> S5[reporting]
    G --> S6[audit-compliance]
    G --> S7[geospatial]
    G --> S8[risk-catalog / risk-evaluation]
    B -- "OIDC: authorization code + PKCE" --> K[Keycloak :8081<br/>realm sentinel]
```

- **SPA estática.** O portal é uma Single Page Application sem backend próprio. Ela guarda o token só no navegador e
  chama as APIs pelo api-gateway.
- **Mesma origem.** As APIs não habilitam CORS. O navegador chama `/gateway/...` na mesma origem da SPA, e o servidor que
  entrega a SPA (Vite em desenvolvimento, nginx em produção) repassa para o api-gateway. O Keycloak já responde CORS às
  origens cadastradas no client `sentinel-portal`.
- **Autorização no backend.** O api-gateway recusa com `401` uma requisição sem token válido. Cada serviço confere o
  papel e o tenant e responde `403` quando falta permissão. A SPA esconde o que não pode usar, mas não é ela que protege
  os dados.

## 3. Stack

| Necessidade | Escolha | Por quê |
| --- | --- | --- |
| Linguagem | TypeScript 5 (`strict: true`) | Tipos gerados dos contratos OpenAPI |
| UI | React 19 | Ecossistema de tabelas, gráficos e mapas |
| Build e servidor de desenvolvimento | Vite 6 | Rápido; o proxy de desenvolvimento resolve a mesma origem |
| Rotas | TanStack Router | Rotas tipadas e parâmetros de busca validados (filtros na URL) |
| Dados remotos | TanStack Query 5 | Cache, paginação, retentativas e estados de carregamento |
| Tabelas | TanStack Table 8 | Tabelas sem estilo próprio, com paginação controlada pelo servidor |
| Componentes | shadcn/ui (Radix + Tailwind CSS 4) | Componentes acessíveis, copiados para o projeto |
| Gráficos | Recharts | Séries temporais, barras e pizza dos relatórios |
| Mapas | MapLibre GL JS + react-map-gl | Eventos, regiões e buscas geográficas, sem chave de API |
| OIDC | oidc-client-ts + react-oidc-context | Authorization code com PKCE, renovação silenciosa |
| Tipos da API | openapi-typescript + openapi-fetch | Tipos e cliente gerados de `docs/openapi/*.v1.json` |
| Datas | date-fns + date-fns-tz | Exibição em `America/Sao_Paulo` com instantes em UTC |
| Validação de filtros | Zod | Parâmetros de URL e formulários de filtro |
| Testes | Vitest, Testing Library, MSW, Playwright | Unidade, componente, mock de API e ponta a ponta |
| Qualidade | ESLint, Prettier | Padrão do código |

Use Node.js 22 LTS e pnpm. Fixe as versões no `package.json` e versione o `pnpm-lock.yaml`.

## 4. Estrutura do projeto

```text
sentinel-portal/
├── contracts/                      # cópia de docs/openapi/*.v1.json do repositório sentinel
├── src/
│   ├── main.tsx                    # providers: OIDC, QueryClient, Router
│   ├── config.ts                   # leitura e validação das variáveis VITE_*
│   ├── auth/
│   │   ├── oidc.ts                 # UserManager (oidc-client-ts)
│   │   ├── RequireAuth.tsx         # redireciona ao login; confere Platform.Read
│   │   └── claims.ts               # roles, sub e expiração do access token
│   ├── api/
│   │   ├── generated/              # saída do openapi-typescript (não editar)
│   │   ├── client.ts               # fetch com token, envelope e Problem Details
│   │   ├── errors.ts               # ApiError e mapeamento de status e code
│   │   └── <serviço>.ts            # hooks do TanStack Query por serviço
│   ├── components/                 # tabela paginada, filtros, mapa, estados vazios e de erro
│   ├── features/
│   │   ├── overview/
│   │   ├── tenants/
│   │   ├── events/
│   │   ├── alerts/
│   │   ├── notifications/
│   │   ├── geo/
│   │   ├── risk/
│   │   ├── reports/
│   │   └── audit/
│   ├── routes/                     # definição das rotas do TanStack Router
│   └── lib/                        # formatação de datas, números e ids
├── tests/e2e/                      # Playwright
├── public/silent-renew.html        # opcional, se não usar refresh token
├── nginx.conf                      # implantação
├── .env.example
└── vite.config.ts
```

## 5. Ambiente local

### 5.1 Backend

No repositório `sentinel`:

```bash
cp platform/.env.example platform/.env   # preencha os segredos pedidos
docker compose -f platform/docker-compose.yml up -d
```

O import do realm não sobrescreve um realm que já existe. Se o seu Keycloak subiu antes do client `sentinel-portal` e do
papel `Platform.Read`, recrie o container para importar o realm de novo:

```bash
docker compose -f platform/docker-compose.yml up -d --force-recreate keycloak
```

Depois de recriar, o Keycloak gera chaves novas. Os serviços passam a aceitar os tokens novos sozinhos, e os tokens
antigos deixam de valer.

| Endereço | O que é |
| --- | --- |
| `http://localhost:7000` | api-gateway |
| `http://localhost:8081` | Keycloak (`KEYCLOAK_PORT`); realm `sentinel` |
| `http://localhost:3000` | Grafana |

**Usuário de desenvolvimento:** `sentinel-platform-reader`, só com `Platform.Read` e sem tenant. A senha é a de
`KEYCLOAK_DEV_USER_PASSWORD` no `platform/.env`, a mesma do `sentinel-dev`. O `sentinel-dev` tem todos os papéis de
escrita, então não use ele para testar o portal.

Os dados aparecem conforme o pipeline roda. Para ter eventos, alertas e notificações, ative uma fonte de polling no
`platform/.env` (por exemplo `POLLING_EARTHQUAKE_ENABLED=true`, sem chave) ou envie coletas pelo Scalar da ingestão com o
`sentinel-dev`.

### 5.2 Frontend

`.env.example` do portal:

```dotenv
VITE_OIDC_AUTHORITY=http://localhost:8081/realms/sentinel
VITE_OIDC_CLIENT_ID=sentinel-portal
VITE_API_BASE=/gateway/v1
VITE_GRAFANA_URL=http://localhost:3000
```

`vite.config.ts`:

```ts
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173, // o client sentinel-portal aceita redirecionamentos só para http://localhost:5173
    strictPort: true,
    proxy: {
      "/gateway": { target: "http://localhost:7000", changeOrigin: true },
    },
  },
});
```

`config.ts` valida as variáveis na subida, e a aplicação não abre se faltar alguma:

```ts
import { z } from "zod";

export const config = z
  .object({
    VITE_OIDC_AUTHORITY: z.string().url(),
    VITE_OIDC_CLIENT_ID: z.string().min(1),
    VITE_API_BASE: z.string().startsWith("/"),
    VITE_GRAFANA_URL: z.string().url().optional(),
  })
  .parse(import.meta.env);
```

Nenhuma variável `VITE_*` pode conter segredo: tudo o que começa com `VITE_` vai para o JavaScript entregue ao navegador.

## 6. Autenticação

### 6.1 Client do Keycloak

O realm (`platform/keycloak/realm-sentinel.json`) tem o client **`sentinel-portal`**:

| Atributo | Valor |
| --- | --- |
| Tipo | público (sem segredo) |
| Fluxo | authorization code com PKCE `S256` obrigatório |
| Password grant, implicit, service account | desligados |
| Redirect URIs | `http://localhost:5173/*` |
| Web origins (CORS) | `http://localhost:5173` |
| Post logout redirect URIs | `http://localhost:5173/*` |
| Escopo padrão | `sentinel` (`aud=sentinel`, `sub`, `role`, `tenant_id`) |
| ID token | `preferred_username` (nome de login), para exibir no topo |

Outro ambiente precisa de um client com as URLs dele. Não reutilize as URLs de `localhost`.

### 6.2 Configuração do oidc-client-ts

```ts
// src/auth/oidc.ts
import { UserManager, WebStorageStateStore } from "oidc-client-ts";
import { config } from "../config";

export const userManager = new UserManager({
  authority: config.VITE_OIDC_AUTHORITY,
  client_id: config.VITE_OIDC_CLIENT_ID,
  redirect_uri: `${window.location.origin}/auth/callback`,
  post_logout_redirect_uri: `${window.location.origin}/`,
  response_type: "code",          // PKCE é automático
  scope: "openid",                // o escopo sentinel é padrão do client
  automaticSilentRenew: true,     // renova pelo refresh token antes de expirar
  userStore: new WebStorageStateStore({ store: window.sessionStorage }),
});
```

- O access token dura **5 minutos** (`accessTokenLifespan` do realm). Com `automaticSilentRenew`, a biblioteca usa o
  refresh token antes do vencimento.
- Use a rota `/auth/callback` para `userManager.signinRedirectCallback()` e depois volte para a página de origem.
- A saída é `userManager.signoutRedirect()`, que encerra a sessão no Keycloak.

### 6.3 Conferir o papel

O access token é um JWT com claims do realm:

```json
{
  "iss": "http://localhost:8081/realms/sentinel",
  "aud": "sentinel",
  "sub": "1a2b…",
  "azp": "sentinel-portal",
  "role": ["Platform.Read"],
  "tenant_id": []
}
```

Depois do login, leia `role` (decodifique o payload; a SPA não valida a assinatura, isso é do backend):

- **sem `Platform.Read`:** mostre a tela "Acesso não autorizado" com o botão Sair, e não chame as APIs;
- **com papéis de escrita** (`*.Write`, `*.Admin`) além do `Platform.Read`: o portal continua só de leitura, mas mostre
  um aviso. O token vale fora do portal com essas permissões, e o recomendado é um usuário só com `Platform.Read`.

### 6.4 Enviar o token

Toda chamada leva `Authorization: Bearer <access_token>`. Ao receber `401`:

1. tente `userManager.signinSilent()` uma vez;
2. repita a requisição;
3. se falhar de novo, chame `signinRedirect()` e guarde a URL atual para voltar.

## 7. Convenções da API

### 7.1 Endereço

Pelo gateway: `{VITE_API_BASE}/<serviço>/<recurso>`, por exemplo `/gateway/v1/tenants-billing/tenants`. O gateway
repassa para `/api/v1/<serviço>/<recurso>` do serviço. Use sempre as rotas `/gateway/v1/...`.

### 7.2 Envelope de sucesso

Toda resposta `200` com corpo JSON vem neste formato:

```json
{ "statusCode": 200, "success": true, "data": { } }
```

Os downloads (CSV ou JSON do reporting) são a exceção: o corpo é o próprio arquivo.

### 7.3 Paginação

Listagens recebem `page` (a partir de 1, padrão 1) e `pageSize` (padrão 10, máximo 50). Fora disso, a resposta é `400`.
`data` vem assim:

```json
{ "items": [], "page": 1, "pageSize": 10, "totalItems": 0, "totalPages": 0 }
```

Guarde `page` e `pageSize` na URL da tela, para o link e o botão voltar funcionarem.

### 7.4 Erros (RFC 9457)

Erros vêm como `application/problem+json`:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Forbidden",
  "status": 403,
  "detail": "The authenticated identity is not authorized for the requested tenant.",
  "code": "TENANT_ACCESS_DENIED",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "errors": { "pageSize": ["The pageSize must be between 1 and 50."] }
}
```

| Status | Como tratar |
| --- | --- |
| `400` (`VALIDATION_ERROR` e outros) | Mostre `errors` junto aos campos do filtro |
| `401` | Renove o token (seção 6.4) |
| `403` | "Sem permissão para este recurso"; não repita |
| `404` | Estado "não encontrado" da tela de detalhe |
| `409`, `410` | Mostre o `detail` |
| `429` | Respeite o `Retry-After` (segundos) e repita uma vez |
| `5xx`, `502`, `503` | Mensagem genérica, botão "Tentar de novo" e o `traceId` |

Mostre o `traceId` nos erros, com um botão de copiar: é ele que liga a tela ao trace no Grafana. Nunca mostre o corpo
bruto da resposta.

### 7.5 Datas e números

- Os instantes vêm em ISO 8601 UTC (`2026-12-26T14:03:00Z`). Envie os filtros também em UTC.
- Exiba em `America/Sao_Paulo` (ou no fuso do tenant, quando a tela é de um tenant: `timeZone` em
  `tenants-billing`), com o fuso indicado.
- O período de cota (`period`, `yyyy-MM`) é o mês civil no fuso do tenant.
- Pontuações de risco (`riskScore`, `score`) vão de 0 a 1; exiba com duas casas.

### 7.6 Limites de taxa

- **api-gateway:** 300 requisições por minuto por IP de origem. Atrás do proxy de desenvolvimento ou de um nginx, todos
  os usuários aparecem com o mesmo IP e dividem esse limite. Evite telas que disparem dezenas de chamadas de uma vez.
- **audit-compliance:** 120 consultas por minuto.

Com TanStack Query, use `staleTime` de 30 s, sem refetch ao focar a janela, e limite a concorrência das telas que
consultam vários tenants (seção 10.2).

### 7.7 Contexto de tenant com `Platform.Read`

| Serviço | Como o tenant entra | O que `Platform.Read` vê |
| --- | --- | --- |
| tenants-billing | caminho `{tenantId}` | todos os tenants |
| ingestion | não entra | eventos de todos os tenants, juntos |
| alert-orchestrator | não entra | janelas de todos os tenants e as sem tenant |
| channels | não entra | tentativas de todos os tenants |
| reporting | caminho `{tenantId}` | qualquer tenant, um por chamada |
| audit-compliance | cabeçalho `X-Tenant-Id` obrigatório (UUID ou `platform`) | qualquer tenant e o escopo `platform` |
| geospatial | campo opcional `tenantId` no corpo | todos os tenants, ou só o informado |
| risk-catalog, risk-evaluation | não entra (não são dados de tenant) | tudo |

## 8. Cliente HTTP e tipos

### 8.1 Gerar os tipos

Copie `docs/openapi/*.v1.json` do repositório `sentinel` para `contracts/` e gere um arquivo por serviço:

```json
{
  "scripts": {
    "api:types": "for f in contracts/*.v1.json; do n=$(basename $f .v1.json); openapi-typescript $f -o src/api/generated/$n.ts; done"
  }
}
```

Regere sempre que copiar uma versão nova dos contratos, e revise o diff dos tipos.

### 8.2 Cliente

Um cliente por serviço, com o token e o tratamento do envelope e dos erros:

```ts
// src/api/client.ts
import createClient, { type Middleware } from "openapi-fetch";
import { userManager } from "../auth/oidc";
import { config } from "../config";

export class ApiError extends Error {
  constructor(
    public status: number,
    public code: string | undefined,
    public traceId: string | undefined,
    public fieldErrors: Record<string, string[]> | undefined,
    message: string,
  ) {
    super(message);
  }
}

const auth: Middleware = {
  async onRequest({ request }) {
    const user = await userManager.getUser();
    if (user?.access_token) request.headers.set("Authorization", `Bearer ${user.access_token}`);
    return request;
  },
  async onResponse({ response }) {
    if (response.ok) return response;
    const problem = await response.clone().json().catch(() => ({}));
    throw new ApiError(response.status, problem.code, problem.traceId, problem.errors,
      problem.detail ?? problem.title ?? response.statusText);
  },
};

export function serviceClient<Paths extends {}>(service: string) {
  // As rotas do OpenAPI começam em /api/v1/<serviço>; o gateway expõe /gateway/v1/<serviço>.
  const client = createClient<Paths>({
    baseUrl: config.VITE_API_BASE.replace(/\/v1$/, ""),
    fetch: (input) => {
      const request = input instanceof Request ? input : new Request(input);
      const url = new URL(request.url);
      url.pathname = url.pathname.replace(/^\/gateway\/api\/v1\//, "/gateway/v1/");
      return fetch(new Request(url, request));
    },
  });
  client.use(auth);
  return client;
}

/** Tira o envelope ResponseBaseDTO. */
export const unwrap = <T,>(body: { data?: T } | undefined): T => body!.data as T;
```

```ts
// src/api/tenantsBilling.ts
import { useQuery, keepPreviousData } from "@tanstack/react-query";
import type { paths } from "./generated/tenants-billing";
import { serviceClient, unwrap } from "./client";

const api = serviceClient<paths>("tenants-billing");

export const useTenants = (page: number, pageSize: number, status?: string) =>
  useQuery({
    queryKey: ["tenants", page, pageSize, status],
    queryFn: async () =>
      unwrap((await api.GET("/api/v1/tenants-billing/tenants", {
        params: { query: { page, pageSize, status } },
      })).data),
    placeholderData: keepPreviousData,
  });
```

Retentativas no TanStack Query: no máximo 2, só para rede, `429` e `5xx`. Nunca repita `400`, `401` (o cliente já
renova), `403` ou `404`.

## 9. Catálogo de endpoints

Os caminhos abaixo são os do gateway. Entre parênteses, o papel que o serviço confere: `Platform.Read` passa em todos.
Os tipos completos estão nos arquivos `docs/openapi/<serviço>.v1.json`.

### 9.1 tenants-billing

#### `GET /gateway/v1/tenants-billing/tenants`

Lista os tenants, ordenados por nome e depois por id.

| Parâmetro | Onde | Obrigatório | Valores |
| --- | --- | --- | --- |
| `page`, `pageSize` | query | não | seção 7.3 |
| `status` | query | não | `Active`, `Suspended`, `Canceled`, `Pending` |

```json
{
  "items": [
    {
      "id": "8b0f3c5e-2d47-4f0e-9c52-6f1d2a7b9e10",
      "name": "Defesa Civil de Petrópolis",
      "planId": "0c7f…",
      "status": "Active",
      "region": "RJ-PETROPOLIS",
      "timeZone": "America/Sao_Paulo",
      "createdAt": "2026-11-02T13:00:00Z",
      "updatedAt": "2026-12-20T09:30:00Z"
    }
  ],
  "page": 1, "pageSize": 10, "totalItems": 1, "totalPages": 1
}
```

Erros: `400`.

#### `GET /gateway/v1/tenants-billing/tenants/{tenantId}`

Um tenant, no mesmo formato de item da lista. Erros: `403`, `404 TENANT_NOT_FOUND`.

#### `GET /gateway/v1/tenants-billing/tenants/{tenantId}/quota`

Consumo do período atual:

```json
{
  "tenantId": "8b0f…",
  "period": "2026-12",
  "status": "SoftLimit",
  "events":      { "used": 8200, "limit": 10000, "percentage": 82.0, "status": "SoftLimit" },
  "alerts":      { "used": 12,   "limit": 100,   "percentage": 12.0, "status": "WithinLimit" },
  "apiRequests": { "used": 950,  "limit": 50000, "percentage": 1.9,  "status": "WithinLimit" },
  "channels":    { "used": 40,   "limit": 500,   "percentage": 8.0,  "status": "WithinLimit" }
}
```

`status` vale `WithinLimit`, `SoftLimit` ou `HardLimit`. Com `events.status = HardLimit`, a ingestão recusa novas coletas
do tenant. Erros: `403`, `404`.

#### `GET /gateway/v1/tenants-billing/plans`

Planos, ordenados por nome. Item: `id`, `name`, `maxEventsPerMonth`, `maxAlertsPerMonth`, `maxApiRequestsPerMonth`,
`maxChannelsPerMonth`, `softLimitPercentage`, `hardLimitPercentage`, `isActive`. Não há `GET` de um plano por id: carregue
a lista (no máximo 50 por página) e cruze com o `planId` do tenant.

### 9.2 ingestion

#### `GET /gateway/v1/ingestion/detected-events`

Eventos detectados de todos os tenants, do mais recente para o mais antigo (desempate pelo id). Só aceita `page` e
`pageSize`.

```json
{
  "items": [
    {
      "eventId": "f1c2…",
      "collectionId": "a9d0…",
      "tenantId": "8b0f…",
      "domain": "Disaster",
      "eventType": "Earthquake",
      "intensity": 5.4,
      "latitude": -22.51,
      "longitude": -43.18,
      "collectedAt": "2026-12-26T12:40:00Z"
    }
  ],
  "page": 1, "pageSize": 10, "totalItems": 1, "totalPages": 1
}
```

`domain` vale `Climatic` ou `Disaster`. Não há filtro por tenant, tipo ou data (seção 12).

#### `GET /gateway/v1/ingestion/detected-events/statistics`

| Parâmetro | Onde | Obrigatório | Formato |
| --- | --- | --- | --- |
| `initialDate`, `endDate` | query | não | ISO 8601; inclusivos; `initialDate` ≤ `endDate` |

```json
{
  "totalEvents": 1240,
  "totalByType": { "Earthquake": 40, "Rainfall": 1200 },
  "minIntensity": 0.2,
  "maxIntensity": 7.1,
  "averageIntensity": 2.3
}
```

### 9.3 alert-orchestrator

#### `GET /gateway/v1/alert-orchestrator/alert-windows`

Janelas de alerta, das mais novas para as mais antigas (desempate pelo id).

| Parâmetro | Onde | Obrigatório | Valores |
| --- | --- | --- | --- |
| `region` | query | um dos dois | `regionCode` do catálogo |
| `status` | query | um dos dois | `Open`, `Triggered`, `Closed`, `Expired` |
| `page`, `pageSize` | query | não | seção 7.3 |

**Pelo menos `region` ou `status` é obrigatório.** Sem nenhum dos dois, a resposta é `400`.

```json
{
  "items": [
    {
      "id": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "region": "RJ-PETROPOLIS",
      "riskType": "Flood",
      "tenantId": "8b0f…",
      "openedAt": "2026-12-26T12:00:00Z",
      "expiresAt": "2026-12-26T13:00:00Z",
      "status": "Triggered",
      "threshold": 0.7,
      "signalCount": 3,
      "triggeredAt": "2026-12-26T12:20:00Z",
      "finalRiskScore": 0.86,
      "signals": [
        { "source": "Sensor", "timestamp": "2026-12-26T12:19:00Z", "eventId": "f1c2…", "riskScore": 0.9, "riskType": "Flood" }
      ],
      "confirmedAt": null,
      "escalationLevel": "Level1"
    }
  ],
  "page": 1, "pageSize": 10, "totalItems": 1, "totalPages": 1
}
```

- `tenantId` pode ser `null`: é uma janela de plataforma.
- `escalationLevel` vale `Level1`, `Level2` ou `Level3`, ou `null` antes do disparo.
- `signals[].source` vale `Sensor`, `Satellite`, `MachineLearning` ou `ExternalApi`.
- `signals[].eventId` é o `eventId` do evento detectado da ingestão.

#### `GET /gateway/v1/alert-orchestrator/alert-windows/{id}`

Uma janela, no mesmo formato. Erro: `404 ALERT_WINDOW_NOT_FOUND`.

### 9.4 channels

#### `GET /gateway/v1/channels/notifications/{eventId}/attempts`

Tentativas de entrega de uma notificação, em ordem cronológica. Aceita `page` e `pageSize`.

```json
{
  "items": [
    {
      "attemptId": "c0d1…",
      "eventId": "alert:3fa85f6457174562b3fc2c963f66afa6:1",
      "tenantId": "8b0f…",
      "channel": "Sms",
      "provider": "Twilio",
      "status": "Failed",
      "attemptCount": 2,
      "errorMessage": "Provider timeout",
      "timestamp": "2026-12-26T12:20:05Z"
    }
  ],
  "page": 1, "pageSize": 10, "totalItems": 1, "totalPages": 1
}
```

`channel` vale `Sms`, `Email`, `Push`, `Mqtt`, `WhatsApp` ou `Siren`, e `status`, `Pending`, `Sent`, `Failed` ou
`Retried`.

**Como ligar um alerta às entregas:** cada disparo vira uma notificação com
`eventId = "alert:" + <id da janela sem hífens> + ":" + <nível 1 a 3>`. Para a janela
`3fa85f64-5717-4562-b3fc-2c963f66afa6` no `Level2`, consulte
`/gateway/v1/channels/notifications/alert:3fa85f6457174562b3fc2c963f66afa6:2/attempts`. Codifique o `eventId` com
`encodeURIComponent`. Não existe listagem geral de notificações (seção 12).

### 9.5 reporting

Todas as rotas recebem o tenant no caminho; uma chamada traz um tenant.

#### `GET /gateway/v1/reporting/tenants/{tenantId}/summary`

```json
{ "tenantId": "8b0f…", "processedEvents": 320, "totalAlerts": 14, "successfulDeliveries": 40, "averageRiskScore": 0.41 }
```

#### `GET /gateway/v1/reporting/tenants/{tenantId}/analytics`

| Parâmetro | Onde | Obrigatório | Formato |
| --- | --- | --- | --- |
| `Region`, `EventType`, `Severity`, `Channel`, `Status` | query | não | texto |
| `StartDate`, `EndDate` | query | não | ISO 8601 UTC, inclusivos; `StartDate` ≤ `EndDate` |

```json
{
  "tenantId": "8b0f…",
  "processedEvents": 320, "alertCount": 14, "successfulDeliveries": 40, "failedDeliveries": 3,
  "averageRiskScore": 0.41, "maxRiskScore": 0.93, "deliveryRate": 0.93, "failureRate": 0.07,
  "regions":    [{ "key": "RJ-PETROPOLIS", "count": 10 }],
  "channels":   [{ "key": "Sms", "count": 25 }],
  "severities": [{ "key": "High", "count": 6 }],
  "timeSeries": [{ "key": "2026-12-26", "count": 8 }]
}
```

`timeSeries` agrupa por dia UTC (`key` em `yyyy-MM-dd`). O contrato escreve os filtros com inicial maiúscula
(`StartDate`), mas o servidor não diferencia maiúsculas nos nomes dos parâmetros.

#### `GET /gateway/v1/reporting/tenants/{tenantId}/exports`

Os mesmos filtros de `analytics`, mais `format=csv` (padrão) ou `format=json`. A resposta é o arquivo
(`reporting-{tenantId}.csv`). Baixe com `fetch` e o token, depois crie um `Blob` e um link temporário. Um `<a href>`
direto não leva o `Authorization` e recebe `401`.

#### `GET /gateway/v1/reporting/tenants/{tenantId}/processing-status`

```json
{ "status": "Healthy", "timestamp": "2026-12-26T12:45:00Z", "processedEvents": 320, "rejectedEvents": 0 }
```

### 9.6 audit-compliance

Toda rota exige o cabeçalho **`X-Tenant-Id`**: o UUID de um tenant ou `platform` (registros que não pertencem a nenhum
tenant, como mudanças de catálogo e de planos). Sem ele a resposta é `400 TENANT_CONTEXT_REQUIRED`, e com um valor
inválido, `400 INVALID_TENANT_CONTEXT`.

#### `GET /gateway/v1/audit-compliance/records`

| Parâmetro | Onde | Obrigatório | Valores |
| --- | --- | --- | --- |
| `from`, `to` | query | sim | ISO 8601 UTC; intervalo `[from, to)`; no máximo 90 dias |
| `eventType` | query | não | `TenantCreated`, `TenantUpdated`, `PlanCreated`, `PlanChanged`, `AlertTriggered`, `AlertDispatched`, `AlertConfirmed`, `NotificationSent`, `NotificationFailed`, `RiskUpdated`, `RiskCatalogChanged`, `RiskCatalogPublished`, `RiskModelUpdated`, `DataSourceRegistered`, `DeadLetterReprocessed`, `AuditExportRequested`, `AuditExportDownloaded` |
| `actorId`, `sourceService`, `resourceType`, `resourceId`, `correlationId` | query | não | texto |
| `sortBy` | query | não | `occurredAt` (padrão), `recordedAt` |
| `sortDirection` | query | não | `desc` (padrão), `asc` |
| `page`, `pageSize` | query | não | seção 7.3 |

```json
{
  "items": [
    {
      "id": "5d0e…",
      "tenantId": "8b0f…",
      "eventId": "e7a1…",
      "eventType": "TenantUpdated",
      "eventVersion": 1,
      "action": "tenant.status.change",
      "actor": { "type": "User", "id": "1a2b…" },
      "sourceService": "tenants-billing",
      "occurredAt": "2026-12-20T09:30:00Z",
      "recordedAt": "2026-12-20T09:30:01Z",
      "correlationId": "…",
      "causationId": null,
      "resource": { "type": "Tenant", "id": "8b0f…" }
    }
  ],
  "page": 1, "pageSize": 10, "totalItems": 1, "totalPages": 1
}
```

Erros: `400`, `403`, `429` (120 consultas por minuto).

#### `GET /gateway/v1/audit-compliance/records/{id}`

```json
{
  "record": { },
  "metadata": { },
  "beforeState": null,
  "afterState": null,
  "statesRedacted": true,
  "integrityHash": "sha256:…",
  "integrityVerified": true,
  "schemaVersion": 1
}
```

Com `Platform.Read`, `statesRedacted` vem `true` e os estados vêm `null`: eles exigem `Audit.Sensitive`. Mostre "Estados
ocultos para o seu perfil". `integrityVerified = false` indica um registro adulterado: destaque em vermelho.

**Fora do portal:** `POST /exports`, `GET /exports/{id}` e `GET /exports/{id}/download` exigem `Audit.Export` e
respondem `403`.

### 9.7 geospatial

As duas buscas são `POST` porque recebem uma geometria, mas não gravam nada. As operações `operations/*` gravam um
registro a cada chamada e respondem `403` ao portal.

#### `POST /gateway/v1/geospatial/events/search-by-radius?page=&pageSize=`

```json
{ "center": { "latitude": -22.51, "longitude": -43.18 }, "radiusMeters": 5000, "tenantId": null }
```

#### `POST /gateway/v1/geospatial/events/search-by-polygon?page=&pageSize=`

```json
{ "polygon": [ { "latitude": -22.4, "longitude": -43.3 }, { "latitude": -22.4, "longitude": -43.0 }, { "latitude": -22.6, "longitude": -43.0 } ], "tenantId": null }
```

Validação: latitude entre -90 e 90, longitude entre -180 e 180, `radiusMeters > 0`, polígono com pelo menos 3 pontos.
`tenantId` é opcional: sem ele, a busca cobre todos os tenants.

Resposta das duas, do mais recente para o mais antigo:

```json
{
  "items": [
    {
      "collectionId": "a9d0…",
      "tenantId": "8b0f…",
      "operationType": "sensor-event-detected",
      "payload": { },
      "result": { },
      "timestamp": "2026-12-26T12:40:00Z",
      "mainPoint": { "latitude": -22.51, "longitude": -43.18 }
    }
  ],
  "page": 1, "pageSize": 10, "totalItems": 1, "totalPages": 1
}
```

`operationType` é `sensor-event-detected` para os eventos do pipeline e `contains-point`, `intersects`, `distance` ou
`within-radius` para os registros das operações HTTP de outros serviços, que vêm com `tenantId` `null`. `payload` e `result` têm formato livre:
mostre como JSON recolhido.

### 9.8 risk-catalog

| Rota | Parâmetros | Resposta (`data`) |
| --- | --- | --- |
| `GET /gateway/v1/risk-catalog/event-types` | `isActive`, `page`, `pageSize` | página de `{ id, code, name }` |
| `GET /gateway/v1/risk-catalog/event-types/{code}` | — | `{ id, code, name }`; `404` |
| `GET /gateway/v1/risk-catalog/event-types/{code}/severity-criteria` | `version`, `page`, `pageSize` | página de critérios |
| `GET /gateway/v1/risk-catalog/severity-criteria` | `version`, `page`, `pageSize` | página de `{ eventTypeCode, severityLevel, minValue, maxValue, unit, version }` |
| `GET /gateway/v1/risk-catalog/risk-matrix-entries` | `version`, `page`, `pageSize` | página de `{ eventTypeCode, severityLevel, riskLevel, version }` |
| `GET /gateway/v1/risk-catalog/risk-matrices` | `eventTypeCode`, `severityLevel`, `version` | uma entrada da matriz; `404` |
| `GET /gateway/v1/risk-catalog/idf-curves` | `eventTypeCode`, `returnPeriodYears` | `{ durationMinutes, intensity, returnPeriodYears, version }`; `404` |
| `GET /gateway/v1/risk-catalog/regional-risk-parameters` | `page`, `pageSize` | página de regiões |
| `GET /gateway/v1/risk-catalog/regional-risk-parameters/{regionId}` | — | uma região; `404` |

- `severityLevel` vale `Low`, `Moderate`, `High` ou `Extreme`; `riskLevel` vale `Low`, `Medium`, `High` ou `Critical`.
- `version` omitido significa a versão publicada mais recente.
- Região: `{ regionId, regionCode, adjustmentFactor, description, centerLatitude, centerLongitude, regionBounds: {
  coordinates: [{ latitude, longitude }] }, coverageRadiusKm }`. `regionCode` é o mesmo `region` das janelas de alerta.

### 9.9 risk-evaluation

#### `GET /gateway/v1/risk-evaluation/evaluations`

| Parâmetro | Onde | Obrigatório | Formato |
| --- | --- | --- | --- |
| `latitude` | query | sim | inteiro de -90 a 90 |
| `longitude` | query | sim | inteiro de -180 a 180 |
| `page`, `pageSize` | query | não | seção 7.3 |

Avaliações da célula de 1 grau (posições que truncam para esses graus), das mais novas para as mais antigas. Item:
`{ id, latitude, longitude, score, level, timestamp }`, com `level` em `Low`, `Medium`, `High` ou `Critical`.

Para um ponto clicado no mapa, use `Math.trunc` nas coordenadas (truncar, não arredondar: -22,9 vira -22).

#### `GET /gateway/v1/risk-evaluation/evaluations/{id}`

Uma avaliação. Erro: `404 RISK_EVALUATION_NOT_FOUND`.

## 10. Telas

### 10.1 Navegação

```text
/                         Visão geral
/tenants                  Tenants
/tenants/:id              Detalhe do tenant (abas: resumo, cota, relatórios, auditoria)
/plans                    Planos
/events                   Eventos detectados
/alerts                   Alertas
/alerts/:id               Detalhe do alerta (sinais e entregas)
/notifications            Consulta de entregas por eventId
/map                      Mapa (busca geográfica, regiões, avaliações)
/risk-catalog             Catálogo de risco (abas)
/risk-evaluations         Avaliações por célula
/audit                    Auditoria
/auth/callback            Retorno do login
/unauthorized             Sem Platform.Read
```

Layout: barra lateral com as seções acima, topo com o usuário (`preferred_username` do ID token, que o client
`sentinel-portal` inclui), o botão Sair e o link para o Grafana. Todos os filtros ficam na URL (`?status=Active&page=2`).

### 10.2 Visão geral (`/`)

**Objetivo:** mostrar o estado da plataforma de relance.

| Bloco | Fonte |
| --- | --- |
| Tenants por status | `GET tenants?status=…` para cada status, `pageSize=1`; use `totalItems` |
| Alertas disparados agora | `GET alert-windows?status=Triggered&pageSize=10` |
| Janelas abertas | `GET alert-windows?status=Open&pageSize=1` (`totalItems`) |
| Eventos detectados (24 h) | `GET detected-events/statistics?initialDate=<agora-24h>&endDate=<agora>` |
| Últimos eventos | `GET detected-events?pageSize=10` |
| Tenants perto do limite | `GET tenants/{id}/quota` dos tenants ativos, no máximo 4 chamadas simultâneas; destaque `SoftLimit` e `HardLimit` |

O bloco de cotas faz uma chamada por tenant: carregue-o por último, com `staleTime` de 5 minutos e no máximo 50 tenants.
Com mais, ofereça um link para a lista de tenants em vez do bloco.

### 10.3 Tenants (`/tenants`) e detalhe (`/tenants/:id`)

**Lista:** tabela com nome, status (badge), região, fuso, plano (nome cruzado da lista de planos) e criado em. Filtro
por status e paginação do servidor. Ordem: a do servidor (nome).

**Detalhe:**

- **Resumo:** dados do tenant e do plano.
- **Cota:** quatro barras de progresso (eventos, alertas, requisições de API, canais) com `used/limit`, percentual e cor
  pelo `status`, mais o período.
- **Relatórios:** `summary` e `processing-status` em cartões; `analytics` com filtros de data, região, severidade e
  canal; gráficos de série temporal (`timeSeries`), barras (`regions`, `severities`) e pizza (`channels`); botão
  "Baixar CSV/JSON" (`exports`).
- **Auditoria:** a tela de auditoria (10.10) com `X-Tenant-Id` fixo no tenant.

### 10.4 Planos (`/plans`)

Tabela com os limites mensais, os percentuais de aviso e de bloqueio e se o plano está ativo.

### 10.5 Eventos detectados (`/events`)

Tabela paginada: coletado em, tenant (nome cruzado de `tenants`), domínio, tipo, intensidade e coordenadas. Ao lado,
cartões com as estatísticas de um período escolhido (`statistics`) e um gráfico de barras de `totalByType`.

Clicar numa linha abre um painel com o evento e um mapa do ponto. Um botão "Avaliações desta célula" leva a
`/risk-evaluations?lat=&lon=`.

O backend não filtra por tenant nem por tipo. Um filtro desses na tela vale só para a página carregada; deixe isso claro
("filtrando os itens desta página").

### 10.6 Alertas (`/alerts`) e detalhe (`/alerts/:id`)

**Lista:** o filtro de status começa em `Triggered`, porque a API exige status ou região. A região é um select com os
`regionCode` do catálogo. Colunas: aberto em, região, tipo de risco, tenant, status, escalonamento, score final, sinais e
confirmado em.

**Detalhe:**

- linha do tempo: aberto, disparado, escalonado, confirmado, expira em;
- tabela de sinais, cada uma com link para o evento detectado (`eventId`);
- mapa com a região (bounds do catálogo pelo `regionCode`);
- **Entregas:** para cada nível de 1 até o `escalationLevel` atual, as tentativas de
  `notifications/alert:{id sem hífens}:{nível}/attempts`;
- nenhum botão de confirmar.

### 10.7 Notificações (`/notifications`)

Campo para colar um `eventId`, mostrando as tentativas de entrega (canal, provedor, status, número de tentativas, erro e
horário). Aceita também o id de uma janela de alerta e monta os `eventId` dos três níveis. Sem listagem geral (seção 12).

### 10.8 Mapa (`/map`)

MapLibre com camadas que liga e desliga:

- **Regiões do catálogo:** polígonos de `regionBounds` (ou círculo com `coverageRadiusKm`), rótulo `regionCode` e cor pelo
  número de alertas `Triggered` da região.
- **Busca geográfica:** desenhar um círculo (raio) ou um polígono e chamar `search-by-radius` ou `search-by-polygon`, com
  um filtro opcional de tenant. Os resultados viram marcadores e uma lista paginada ao lado.
- **Avaliações de risco:** ao clicar num ponto, `evaluations?latitude=trunc(lat)&longitude=trunc(lon)` num painel.

Use um estilo de mapa sem chave de API (por exemplo os tiles do OpenStreetMap, respeitando a política de uso deles, ou um
servidor de tiles próprio).

### 10.9 Catálogo de risco (`/risk-catalog`) e avaliações (`/risk-evaluations`)

**Catálogo**, em abas:

- **Tipos de evento:** filtro por ativo/inativo.
- **Critérios de severidade:** filtro por tipo e por versão.
- **Matriz de risco:** grade com tipo de evento × severidade, colorida pelo `riskLevel`, a partir de
  `risk-matrix-entries`, com seletor de versão.
- **Curvas IDF:** formulário (tipo de evento e período de retorno) com o resultado.
- **Regiões:** tabela, com um link para o mapa.

**Avaliações:** latitude e longitude inteiras (ou vindas da URL), lista paginada com score, nível e horário.

### 10.10 Auditoria (`/audit`)

- **Seletor de escopo:** um tenant (busca na lista de tenants) ou "Plataforma" (`platform`). Ele vira o cabeçalho
  `X-Tenant-Id`.
- **Período:** obrigatório, padrão nos últimos 7 dias, no máximo 90 dias. Valide antes de chamar.
- **Filtros:** tipo de evento (select com os valores da seção 9.6), serviço de origem, ator, tipo e id do recurso e
  correlation id.
- **Ordenação:** por `occurredAt` ou `recordedAt`, ascendente ou descendente.
- **Detalhe** num painel lateral: metadados em JSON, selo de integridade e o aviso de estados ocultos.

### 10.11 Telas de estado

- **Carregando:** skeleton da tabela, sem bloquear a página.
- **Vazio:** mensagem específica ("Nenhum alerta disparado agora").
- **Erro:** mensagem, `traceId` copiável e "Tentar de novo".
- **Sem permissão:** `/unauthorized` (seção 6.3).

## 11. Comportamentos transversais

- **Tabela paginada única:** um componente sobre TanStack Table com `manualPagination`, `pageCount = totalPages` e seletor
  de 10, 25 e 50 itens por página.
- **Ids:** mostre os 8 primeiros caracteres com o completo num tooltip e um botão de copiar.
- **Nomes de tenant:** carregue `GET tenants` (todas as páginas, `pageSize=50`) uma vez, com cache de 5 minutos, e use um
  mapa de id para nome em todas as telas.
- **Idioma:** pt-BR; formate números com `Intl.NumberFormat("pt-BR")` e datas com o fuso indicado.
- **Acessibilidade:** navegação por teclado, contraste AA e cor nunca como única indicação de status (use texto no badge).
- **Somente leitura visível:** nenhum botão de ação de escrita, nem desabilitado.

## 12. Lacunas do backend

O que o portal precisaria e a API ainda não oferece. Até ser resolvido, a tela faz o que está na coluna "Até lá".

| Lacuna | Até lá |
| --- | --- |
| Listagem de fontes de dados e de coletas da ingestão | Telas fora da primeira versão |
| Listagem geral de notificações do channels | Consulta por `eventId` (10.7) e entregas no detalhe do alerta |
| Filtros por tenant, tipo e data em `detected-events` | Filtro só na página carregada |
| Listagem de alertas sem `region` nem `status` | Começar com `status=Triggered` |
| Visão consolidada do reporting entre tenants | Uma chamada por tenant, com concorrência limitada |
| Plano por id | Lista de planos em cache |
| Client do Keycloak para outros ambientes | Criar um client por ambiente (seção 6.1) |

## 13. Segurança no navegador

- Tokens ficam no `sessionStorage` (oidc-client-ts), nunca no `localStorage` nem em cookies criados pela SPA, e nunca
  em logs, URLs ou mensagens de erro.
- Não use `dangerouslySetInnerHTML`. Mostre `payload`, `metadata` e mensagens de erro como texto ou JSON formatado: eles
  vêm de sistemas externos.
- Content Security Policy no nginx (seção 15), com `connect-src` só para a própria origem e o Keycloak.
- Não envie dados dos tenants para serviços de terceiros (analytics, rastreamento de erros) sem aprovação.
- Uma credencial com `Platform.Read` lê a plataforma inteira: fora do ambiente local, o usuário deve ter segundo fator no
  Keycloak.

## 14. Testes

| Nível | Ferramenta | O que cobrir |
| --- | --- | --- |
| Unidade | Vitest | `unwrap`, `ApiError`, formatação de datas, montagem dos `eventId` de notificação, truncamento de coordenadas |
| Componente | Testing Library + MSW | Cada tela com os exemplos da seção 9: sucesso, vazio, `400`, `403`, `404`, `429` e `500` |
| Contrato | openapi-typescript | O build falha se uma rota ou campo usado sumir do contrato |
| Ponta a ponta | Playwright contra o compose | Login com `sentinel-platform-reader`, navegar por todas as telas, renovação do token, sem `Platform.Read` cai em `/unauthorized` |

Os handlers do MSW usam os exemplos de `docs/openapi/*.v1.json` (cada operação tem um exemplo, ADR-0018), para os mocks
não divergirem do backend.

## 15. Build e implantação

`pnpm build` gera arquivos estáticos em `dist/`. Um nginx entrega a SPA e repassa `/gateway` ao api-gateway:

```nginx
server {
  listen 80;
  root /usr/share/nginx/html;

  add_header Content-Security-Policy "default-src 'self'; connect-src 'self' https://sso.example.com; img-src 'self' data: https://*.tile.openstreetmap.org; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'" always;
  add_header X-Content-Type-Options nosniff always;
  add_header Referrer-Policy no-referrer always;

  location /gateway/ {
    proxy_pass http://api-gateway:8080;
    proxy_set_header Host $host;
  }

  location / {
    try_files $uri /index.html;
  }
}
```

- As variáveis `VITE_*` entram no build. Para usar a mesma imagem em vários ambientes, gere um `config.js` na subida do
  container em vez de embuti-las.
- Fora do ambiente local, sirva tudo por HTTPS, com um client do Keycloak com as URLs desse ambiente.
- O rate limit do gateway é por IP. Atrás do nginx, todos os usuários do portal dividem o mesmo limite. Se isso virar
  problema, a mudança é no gateway (atribuir o limite pelo usuário do token), não no portal.

## 16. Plano de entrega

1. **Fundação:** projeto, providers, login e saída, checagem de `Platform.Read`, layout, cliente HTTP, tipos gerados e
   tabela paginada.
2. **Tenants e planos:** lista, detalhe com cota, planos.
3. **Operação:** alertas com entregas, eventos detectados, notificações, visão geral.
4. **Relatórios e auditoria:** abas do tenant e tela de auditoria.
5. **Geografia e risco:** mapa, catálogo e avaliações.
6. **Endurecimento:** testes ponta a ponta, CSP, imagem nginx, tratamento de `429`.
