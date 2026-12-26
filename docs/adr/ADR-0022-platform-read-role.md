# ADR-0022: Papel `Platform.Read` para leitura de todos os tenants

- **Status:** Proposto
- **Data:** 2026-12-26
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** `ADR-0002` (§4 papéis, §5 contexto de tenant), `ADR-0016` (medição de `ApiRequests`), `ADR-0017`
  (o que pode ir para `libs/`), `ADR-0019` (escopo `platform` da auditoria), `ADR-0020` (Keycloak e claims)

## Contexto

Há a intenção de criar um portal web, em repositório próprio, para o operador da plataforma **visualizar** tenants,
planos, eventos, alertas, avaliações, notificações, relatórios e auditoria. O portal não cria, altera nem remove nada.

O modelo atual não tem uma identidade para isso:

- um usuário só acessa os tenants da claim `tenant_id` (ADR-0002 §5); só o principal de serviço atua em escopo de
  plataforma (ADR-0020);
- a auditoria de plataforma (`X-Tenant-Id: platform`) exige `Audit.Admin` (ADR-0019), que também libera escrita.

Dá para aproximar o resultado sem mudar código, com um usuário que tenha só papéis `.Read` e todos os tenants na claim
`tenant_id`. Esse usuário não lê a auditoria de plataforma nem os registros sem tenant do geospatial, e cada tenant novo
precisa ser incluído na claim à mão.

Um portal sem botões de escrita não garante somente leitura: o token continua valendo fora dele. A restrição precisa
estar nos papéis e no backend.

## Decisões

### 1. Um papel de realm `Platform.Read`

O realm `sentinel` ganha o papel `Platform.Read`, atribuído só a pessoas que operam a plataforma. Ele:

- satisfaz a política de leitura de cada serviço, sem precisar dos papéis `<Serviço>.Read`;
- dá leitura sobre todos os tenants, sem claim `tenant_id`;
- não satisfaz nenhuma política de escrita, de exportação ou de administração.

A lib `Sentinel.Security.AspNetCore` declara o nome do papel e uma extensão `HasPlatformRead()`, ao lado de
`IsServicePrincipal()`. A lib descarta o papel de um token de serviço, como já faz com os papéis `.Admin`: serviços
continuam recebendo só os papéis de leitura de que precisam.

Isso coloca um nome de papel numa lib, o que o `ADR-0017` deixa fora. A exceção se justifica porque o papel é da
plataforma, não de um serviço. Os papéis, as políticas e o `TenantAccessEvaluator` de cada serviço continuam nele.

### 2. A checagem de leitura é separada da de escrita

Cada `TenantAccessEvaluator` ganha `CanReadTenant`, que aceita o que `CanAccessTenant` aceita e também
`Platform.Read`. **`CanAccessTenant` não muda** e continua sendo a checagem das escritas.

Sem essa separação, um usuário com `Platform.Read` e um papel `.Write` para o próprio tenant passaria a escrever em
qualquer tenant.

As listagens usam o escopo de plataforma que já existe para o principal de serviço (`TenantAccessScope.Platform`,
`AlertWindowAccessScope.Platform`, lista sem filtro no tenants-billing, escopo nulo na busca do geospatial).

### 3. O que o papel lê

"Leitura" é a operação que não grava nada e não expõe mais do que a política de leitura do serviço já expõe a um
membro do tenant. Não basta ser `GET`, nem estar atrás da política de leitura: algumas operações sob ela gravam.

| Serviço | Incluído | Mudança de escopo |
| --- | --- | --- |
| tenants-billing | tenants, quota, planos | lista e detalhe de qualquer tenant |
| ingestion | eventos detectados e estatísticas | escopo de plataforma |
| alert-orchestrator | janelas de alerta | escopo de plataforma |
| channels | tentativas de entrega | escopo de plataforma |
| reporting | resumo, análises, exportações e status de processamento | qualquer tenant |
| audit-compliance | registros (`records`) de qualquer tenant e de `platform` | o cabeçalho `X-Tenant-Id` continua obrigatório |
| geospatial | buscas de eventos (`events/search-by-radius`, `events/search-by-polygon`) | escopo de plataforma, `tenantId` opcional |
| risk-catalog, risk-evaluation | catálogo e avaliações | nenhuma; só a política |

No geospatial, as buscas já filtram por tenant (GEO-16). Hoje um usuário sem `tenant_id` recebe `403`, e só o principal
de serviço busca em todos os tenants. Com `Platform.Read`, a busca passa a se comportar como a do principal de serviço:
todos os tenants, ou só o `tenantId` pedido. Isso inclui os registros das operações HTTP, que não têm tenant e hoje só
o principal de serviço vê.

Ficam de fora:

- todo `POST`, `PUT`, `PATCH` e `DELETE` protegido por política de escrita ou administração, inclusive
  `POST /api/v1/risk-evaluation/evaluations`;
- as operações do geospatial (`operations/*`). Elas estão sob `Geospatial.Read`, mas cada chamada indexa um evento
  (`IndexAsync` nos use cases), ou seja, grava. Hoje a política de leitura fica no controller inteiro, então as buscas
  precisam de uma política própria que aceite `Platform.Read`, e as operações continuam só com
  `Geospatial.Admin`/`Read`;
- os estados anterior e posterior de um registro de auditoria, que continuam exigindo `Audit.Sensitive`;
- as exportações de auditoria. `[TenantContext]` é o mesmo filtro em `AuditRecordsController` e
  `AuditExportsController`, então a liberação do `Platform.Read` vale só nos registros. Se valesse no filtro inteiro,
  quem tivesse `Platform.Read` e `Audit.Export` exportaria os registros de qualquer tenant.

### 4. Não é cobrado do tenant e fica registrado

- Uma requisição de identidade com `Platform.Read` não conta como `ApiRequests` de nenhum tenant. Não basta deixar de
  marcar o tenant: `ApiRequestAttribution.Resolve` cobra o único tenant da claim, então a exclusão precisa estar nele.
- Cada leitura que só foi autorizada pelo `Platform.Read` gera um log estruturado com `sub`, tenant consultado (quando
  houver), rota e `TraceId`.

## Alternativas consideradas

- **Usuário só com papéis `.Read` e todos os tenants na claim.** Não muda código, mas a lista é mantida à mão, o token
  cresce com o número de tenants e a auditoria de plataforma fica de fora.
- **Superadmin com os papéis `.Admin`.** Dá escrita a quem só precisa ler.
- **Portal com um client de serviço próprio.** Já teria escopo de plataforma, mas exige um backend para guardar o
  segredo e perde a identidade da pessoa nos logs e na auditoria.

## Consequências

- Uma única credencial passa a ler os dados de todos os tenants. Um vazamento dela expõe a plataforma inteira, então a
  atribuição do papel deve ser restrita e, fora do ambiente local, protegida por segundo fator.
- Muda a política de leitura, o `TenantAccessEvaluator` e os pontos de leitura de todos os serviços no mesmo PR. O
  geospatial também ganha uma política separada para as buscas.
- Nenhum contrato HTTP muda e identidades sem o papel se comportam como antes.
- Cada serviço precisa de testes provando que o `Platform.Read`:
  - lê outro tenant;
  - recebe `403` nas escritas, nas operações do geospatial e nas exportações de auditoria, inclusive combinado com
    `Audit.Export`;
  - não amplia a escrita de quem também tem um papel `.Write`.

## Decisões pendentes

- Listagens que o portal precisa e ainda não existem: fontes de dados, coletas e notificações.
- ~~Client do portal no Keycloak (authorization code com PKCE, pendência do ADR-0020) e como o navegador chega ao
  api-gateway (CORS ou proxy na mesma origem)~~ resolvido no ambiente local em 2026-12-26 (ver "Implementação"); falta
  o client de cada outro ambiente.
- Se o log da decisão 4 basta ou se a leitura entre tenants deve virar registro em `audit-events`.

## Implementação (2026-12-26)

O código segue as decisões acima e o ADR continua proposto até ser aceito.

- **Libs:**
  - `Sentinel.Security.AspNetCore` ganhou `SentinelPlatformRoles.Read`, `HasPlatformRead()` (usuário autenticado, não
    principal de serviço, com o papel) e `PlatformReadAccess.Record`, o log da decisão 4 (categoria
    `Sentinel.Security.PlatformRead`, nível Information, com `sub`, tenant, método e caminho; `*` quando a leitura
    abrange todos os tenants).
  - `NormalizeServicePrincipal` descarta `Platform.Read` de um token de serviço, como faz com os `.Admin`.
  - `ApiRequestAttribution.Resolve` (`Sentinel.Metering.AspNetCore`, que passou a referenciar a lib de segurança)
    devolve `null` para quem tem o papel, então a requisição não é cobrada nem do tenant do próprio token.
- **Serviços:**
  - As políticas de leitura dos oito serviços com tenant aceitam `Platform.Read`; as de escrita e de administração não
    mudaram.
  - As cinco cópias do `TenantAccessEvaluator` ganharam `CanReadTenant` e `ReadsAllTenants`, usados só nos pontos de
    leitura:
    - `GET tenants/{id}` e `/quota` e a listagem de tenants do tenants-billing;
    - os `GET` de `detected-events` da ingestão;
    - a busca e o detalhe de janelas do alert-orchestrator, que ganhou um `ReadScope()` separado do escopo da
      confirmação;
    - as tentativas de entrega do channels;
    - os quatro `GET` por tenant do reporting.
  - No geospatial, a política do controller passou para cada ação: as `operations/*` continuam com `GeospatialRead` e
    as duas buscas usam `GeospatialSearchEvents`, que aceita o papel, em escopo de plataforma como um token de serviço.
  - Na auditoria, `[TenantContext(AllowPlatformRead = true)]` vale só no `AuditRecordsController`: os registros de
    qualquer tenant e do escopo `platform` são lidos, e as exportações continuam exigindo pertença ao tenant ou
    `Audit.Admin`.
- **Contratos:** só as descrições mudaram: a do header `X-Tenant-Id` dos registros da auditoria e a da listagem de
  tenants (`docs/openapi/audit-compliance.v1.json` e `tenants-billing.v1.json`).
- **Realm:** o papel `Platform.Read`, o client público `sentinel-portal` (PKCE `S256`, `http://localhost:5173`) e o
  usuário `sentinel-platform-reader` (ver ADR-0020).
- **Testes:** `*PlatformReadTests` em alert-orchestrator, channels, ingestion, reporting, tenants-billing e
  audit-compliance, e casos novos nos testes de geospatial, risk-catalog, risk-evaluation e das libs. Eles cobrem:
  - leitura de outro tenant e de todos;
  - `403` nas escritas, nas operações do geospatial e nas exportações (também com `Audit.Export`);
  - nenhuma ampliação de escrita com um papel `.Write`;
  - nenhuma cobrança de `ApiRequests`.
- **Portal:** o guia de implementação do frontend está em `docs/frontend/portal-plataforma.md`.
