# ADR-0020: Keycloak como provedor de identidade, tokens RS256 e client credentials entre serviços

- **Status:** Aceito em 2026-12-24
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** `ADR-0002` (substitui as seções 1, 3 e 7 e as pendências de provedor e de biblioteca), `ADR-0001`
  (seção 7, autenticação do audit-compliance), `ADR-0017` (novas libs), `ADR-0019` (ator dos registros de auditoria)

## Contexto

O ADR-0002 adotou JWT HS256 sem provedor de identidade:

- uma chave de usuário (`JWT_SIGNING_KEY`) compartilhada por todas as APIs;
- uma chave por serviço chamador (`<SERVIÇO>_SERVICE_TOKEN_SIGNING_KEY`), listada em `Jwt:TrustedServices` em cada
  serviço chamado, com os papéis concedidos (`AllowedRoles`).

Esse ADR registrou três riscos e pendências:

- quem valida um token HS256 também consegue assiná-lo, então qualquer API comprometida emite tokens de usuário de
  qualquer tenant;
- nada emite os tokens de usuário: eles eram montados à mão para testes e desenvolvimento;
- a configuração de autenticação era replicada nas nove APIs (`JwtAuthenticationExtensions`, `JwtOptions`).

## Decisões

### 1. Keycloak no `docker-compose`, com realm versionado

O provedor de identidade é o Keycloak (`quay.io/keycloak/keycloak:26.8.4`, pinado por digest), serviço `keycloak` de
`platform/docker-compose.yml`, porta `${KEYCLOAK_PORT:-8081}` no host. O realm `sentinel` fica em
`platform/keycloak/realm-sentinel.json` e é importado na subida (`start-dev --import-realm`). O import não sobrescreve
um realm que já existe, e no modo de desenvolvimento o banco do Keycloak fica dentro do container. Quem muda o arquivo
recria o container.

O realm contém:

- **Papéis de realm:** os 28 papéis `<Serviço>.Admin/.Read/.Write` e os quatro do audit-compliance, que são os mesmos
  nomes do ADR-0002 §4.
- **Escopo `sentinel`:** dá forma às claims que as APIs já liam:
  - `aud=sentinel`;
  - `sub`;
  - `role`, multivalorada, com os papéis de realm;
  - `tenant_id`, multivalorada, com o atributo de usuário `tenant_id`, que o perfil de usuário declara como
    multivalorado e editável só por administradores.
- **Escopo `sentinel-service`:** só nos clients de serviço; acrescenta `sentinel_principal=service`.
- **Clients de serviço confidenciais**, só com client credentials (decisão 3).
- **`sentinel-cli`:** client público, só para desenvolvimento, com password grant.
- **Usuário `sentinel-dev`:** tem todos os papéis e o tenant `KEYCLOAK_DEV_TENANT_ID`.

Os segredos dos clients e a senha do usuário de desenvolvimento não estão no arquivo. Eles são placeholders `${VAR}`
que o Keycloak resolve das variáveis do container, vindas de `platform/.env`. O compose recusa subir sem eles.

### 2. As APIs validam RS256 pelo discovery, com a lib `Sentinel.Security.AspNetCore`

`AddSentinelAuthentication(configuration)` (em `libs/src/Sentinel.Security.AspNetCore`) lê as seguintes opções,
validadas na subida:

- `Jwt:Issuer`, `Jwt:Audience` e `Jwt:MetadataAddress`, obrigatórias;
- `Jwt:RequireHttpsMetadata`, que vale `true` por padrão e `false` só no `appsettings.Development.json` e no compose.

A lib baixa as chaves públicas do JWKS indicado no discovery e as renova sozinha quando o Keycloak gira a chave. A
validação:

- exige emissor, audiência, expiração (tolerância de 1 minuto) e assinatura **RS256**, de modo que um token HS256 é
  recusado mesmo com emissor e audiência certos;
- mantém as claims com os nomes do token (`sub` como nome, `role` como papel);
- registra a política de fallback que exige identidade autenticada.

O emissor é o endereço público (`http://localhost:8081/realms/sentinel`), o mesmo que um cliente fora do compose vê. As
APIs leem o discovery pelo endereço interno (`http://keycloak:8080/...`). Com `KC_HOSTNAME_BACKCHANNEL_DYNAMIC=true`, o
Keycloak devolve o JWKS e o endpoint de token no endereço interno, mantendo o emissor público.

Os papéis, as políticas e o `TenantAccessEvaluator` continuam em cada serviço, porque são regras dele (ADR-0017).

### 3. Entre serviços, client credentials no provedor

Cada serviço que chama outro é um client confidencial com o próprio segredo, e os papéis concedidos vão para a conta de
serviço dele:

| Client               | Papéis concedidos                        |
| -------------------- | ---------------------------------------- |
| `ingestion`          | `TenantsBilling.Read`, `Geospatial.Read` |
| `alert-orchestrator` | `TenantsBilling.Read`                    |
| `channels`           | `TenantsBilling.Read`                    |
| `risk-catalog`       | `Geospatial.Read`                        |
| `risk-evaluation`    | `RiskCatalog.Read`                       |

`Sentinel.Security` (`AddServiceTokens`, `ServiceTokenProvider`, `ServiceTokenHandler`) troca as opções
`ServiceToken:Issuer`, `Audience`, `SigningKey` e `Roles` por:

- `ServiceToken:TokenEndpoint`, `ClientId` e `ClientSecret`, obrigatórias;
- `ServiceToken:TimeoutSeconds`, de 1 a 60 e 10 por padrão.

O provider pede o token ao Keycloak e o reutiliza até 60 segundos antes de expirar. Chamadas concorrentes compartilham
um único pedido. Uma recusa vira `HttpRequestException` com o status, sem o corpo da resposta.

`Jwt:TrustedServices` deixa de existir: o que um serviço pode fazer em outro passa a ser decidido no provedor, pelos
papéis da conta de serviço. Como defesa adicional, a lib trata como principal de serviço o token com
`sentinel_principal=service` e faz duas coisas com ele:

- usa o `azp` (o client id, por exemplo `ingestion`) como nome, em vez do `sub` opaco da conta de serviço, para que
  logs e registros de auditoria nomeiem o serviço como antes;
- descarta os papéis terminados em `.Admin`, que um serviço nunca recebe (ADR-0002 §4), mesmo que alguém os conceda
  por engano no Keycloak.

O `TenantAccessEvaluator` de cada serviço e o `HttpCurrentActor` (ADR-0019) reconhecem o principal de serviço pela
mesma claim, por meio de `ClaimsPrincipal.IsServicePrincipal()`, e não mais pelo emissor.

### 4. Troca de uma vez

HS256 sai no mesmo PR, sem período de convivência: não há consumidores externos e todos os chamadores internos mudam
juntos.

Saem:

- `Jwt:SigningKey` e `Jwt:TrustedServices`;
- `ServiceToken:SigningKey`, `ServiceToken:Issuer`, `ServiceToken:Audience` e `ServiceToken:Roles`;
- as variáveis `JWT_ISSUER`, `JWT_AUDIENCE`, `JWT_SIGNING_KEY`, `AUDIT_COMPLIANCE_JWT_SIGNING_KEY` e
  `<SERVIÇO>_SERVICE_TOKEN_SIGNING_KEY`;
- a cópia dos papéis da claim longa `ClaimTypes.Role` para `role` (ADR-0002 §1);
- o fallback do risk-catalog para a claim `tenantId`.

Um token emitido antes desta decisão recebe `401`.

### 5. Testes sem o Keycloak

`libs/src/Sentinel.Security.Testing` faz o papel do provedor nos testes de integração:

- `TestIdentityProvider.UseTestIdentityProvider()` troca o discovery por uma configuração estática com uma chave RSA
  gerada a cada execução;
- `UserToken`, `ServiceToken`, `TokenWithUnknownKey`, `TokenFromAnotherIssuer` e `Create` emitem tokens com a forma dos
  do Keycloak.

Os testes da lib (`libs/tests/Sentinel.Security.Tests`) cobrem os casos recusados: sem token, chave desconhecida, token
expirado, token HS256 e configuração inválida. Cobrem também o principal de serviço, que perde os papéis `.Admin` e é
nomeado pelo client.

## Alternativas consideradas

- **Manter HS256 e só emitir os tokens de usuário num serviço próprio.** Resolve quem emite, mas não o risco de toda
  API poder assinar.
- **Validar com uma chave pública configurada em cada serviço, sem discovery.** Dispensa o acesso ao provedor na
  subida, mas cada rotação de chave exigiria reconfigurar todos os serviços.
- **Manter as chaves por serviço para chamadas internas e usar o provedor só para usuários.** Mantém dois mecanismos e
  a lista `Jwt:TrustedServices` em cada serviço chamado.
- **Período de convivência HS256 + RS256.** Desnecessário sem consumidores externos, e manteria a chave compartilhada
  ativa durante a transição.
- **Duas libs separadas para validação e testes, com a de testes referenciando a de validação.** O hook
  `validate-architecture` não deixa uma lib `.Testing` referenciar uma `.AspNetCore`. Por isso
  `Sentinel.Security.Testing` repete os nomes das claims, e os testes da lib conferem que eles batem.

## Consequências

- O Keycloak passa a ser dependência de todas as APIs:
  - a primeira requisição autenticada de cada API busca o discovery;
  - sem o Keycloak, essa busca falha e a requisição recebe `401`;
  - depois disso, as chaves ficam em cache e um Keycloak fora do ar não derruba as APIs até a próxima renovação.
- Um chamador que não consegue obter o token de serviço falha a chamada. Os efeitos por chamada continuam como antes
  (ADR-0015):
  - a cota é tratada como não respondida;
  - na checagem de tenant ativo, o `TenantBillingGateway` de cada serviço aplica a regra que já tinha.
- O segredo de cada chamador fica no Keycloak e no próprio serviço, e nenhum serviço chamado guarda segredo de outro.
  Girar o segredo de um client é trocar o valor no Keycloak e no `.env` do serviço.
- O realm de desenvolvimento não serve para produção:
  - o `sentinel-cli` aceita password grant;
  - o `sentinel-dev` tem todos os papéis;
  - o modo `start-dev` não tem TLS nem banco persistente.

  Um ambiente implantado precisa de `start` com banco próprio, HTTPS e seus próprios clients e usuários.
- Atribuir tenants a um usuário passa a ser feito no Keycloak, no atributo `tenant_id`.

## Decisões pendentes

- Realm, banco e TLS do Keycloak fora do ambiente local. ~~O fluxo de login de usuários finais (authorization code com
  PKCE) quando houver um front-end~~ resolvido para o ambiente local em 2026-12-26 pelo client `sentinel-portal` (ver
  "Atualizações posteriores").
- Rotação periódica dos segredos dos clients de serviço. O procedimento existe desde 2026-12-25 (`docs/operations/secret-rotation.md`, script `platform/scripts/rotate-client-secret.sh`); falta definir a periodicidade. A política de rotação com sobreposição está no realm desde 2026-12-26 (ver "Atualizações posteriores").
- ~~Validação de tokens no `api-gateway` (pendência herdada do ADR-0002)~~ resolvido em 2026-12-25 (ver "Atualizações posteriores").

## Atualizações posteriores

Esta seção registra o que mudou depois da decisão, sem reescrever o texto original.

- **Validação no `api-gateway` (2026-12-25, GW-05).** O gateway chama `AddSentinelAuthentication` com as mesmas
  configurações `Jwt:*` das APIs. Uma requisição roteada pelo Ocelot não tem endpoint, então recebe a política de
  fallback: sem um token válido do Keycloak (ausente, de outra chave ou de outro emissor, expirado ou malformado), a
  resposta é `401` com `WWW-Authenticate: Bearer`, e a requisição não chega ao serviço.

  O gateway não confere papéis nem tenants. Ele repassa o mesmo `Authorization`, e cada serviço continua decidindo,
  então um token válido sem o papel do serviço ainda recebe `403` dele.

  A ordem do pipeline é limitação de taxa, autenticação, autorização e Ocelot. Assim, uma rajada de tokens inválidos
  também conta no limite por IP. Health checks e `/metrics` continuam sem token.
- **Switch de releitura bloqueante em toda a partida do processo (2026-12-26, X-40).** O IdentityModel lê
  `Switch.Microsoft.IdentityModel.UpdateConfigAsBlocking` uma vez só, quando cria o primeiro `JsonWebTokenHandler` ou
  `ConfigurationManager`, e guarda o valor. O `AppContext.SetSwitch` de `AddSentinelAuthentication` chegava tarde quando
  algo criava um deles antes (nos testes, o `JsonWebTokenHandler` estático do `TestIdentityProvider`), e o primeiro
  token depois de uma troca de chave voltava a receber `401`: era a falha intermitente de `SigningKeyRotationTests` no
  CI. O switch passou para o `runtimeconfig.json` de todo host (`Directory.Build.props`, copiado pelos Dockerfiles), e o
  `SetSwitch` ficou só para hosts de fora do repositório.
- **Segredo anterior válido durante a rotação (2026-12-26, X-44).** Trocar o segredo de um client de serviço recusava
  o antigo na hora, e o serviço, que ainda o usava, não renovava o token até ser recriado. O realm passou a ter a
  política `sentinel-service-secret-rotation` (`clientPolicies` e `clientProfiles` em
  `platform/keycloak/realm-sentinel.json`, executor `secret-rotation` do Keycloak, feature suportada e ligada por
  padrão), aplicada aos clients confidenciais: um segredo gerado pelo Keycloak deixa o anterior válido por mais 1 h
  (`rotated-expiration-period`). O segredo não vence sozinho (`expiration-period` de 10 anos): a troca continua sendo
  feita pelo operador, com `platform/scripts/rotate-client-secret.sh`, que agora gera o segredo pelo Keycloak, grava o
  `.env`, recria o serviço e só então revoga o anterior.
- **Papel `Platform.Read` e client do portal (2026-12-26, ADR-0022).** O realm ganhou:
  - o papel `Platform.Read`, que lê todos os tenants sem escrever, e que a lib descarta de um token de serviço como faz
    com os `.Admin`;
  - o client público `sentinel-portal`, só com authorization code e PKCE `S256` obrigatório, redirecionamento e CORS
    para `http://localhost:5173` e `preferred_username` no ID token. É o login do portal de visualização
    (`docs/frontend/portal-plataforma.md`); outro ambiente precisa de um client com as URLs dele;
  - o usuário de desenvolvimento `sentinel-platform-reader`, só com `Platform.Read` e sem tenant, com a mesma senha do
    `sentinel-dev` (`KEYCLOAK_DEV_USER_PASSWORD`).

  O import não sobrescreve um realm que já existe: para receber as mudanças, recrie o container do Keycloak.
