# ADR-0017: Bibliotecas técnicas compartilhadas em `libs/`, por ProjectReference

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** ADR-0003 (kit de confiabilidade), ADR-0004 (observabilidade), ADR-0016 (medição de requisições);
  constituição §2.2, §5.2, §5.3 e §6.3

## Contexto

Os serviços não compartilham código. Cada serviço tem sua própria cópia do que é comum. Numa contagem feita em
2026-12-23 sobre `services/*/src`, ignorando namespaces, as cópias somam cerca de 10 mil linhas:

| Bloco | Serviços | Linhas no total | Cópias idênticas? |
| --- | --- | --- | --- |
| `Metering/` (ADR-0016) | 6 | 1.476 | sim |
| `Messaging/KafkaTracing` | 9 | 549 | sim |
| `Messaging/Reliability` (ADR-0003) | 5 | 1.944 | sim, exceto `TransientFailureClassifier` (uma variante por serviço) |
| `Observability/ObservabilityExtensions` (ADR-0004) | 9 | cerca de 1.200 | sim |
| `Security/ServiceTokenHandler` | 5 | 105 | sim |
| `Contracts/` (`DeprecatedRouteAttribute`, `Pagination`, `ProblemResult`, `ModelValidationProblems`) | 7 | cerca de 1.300 | sim |
| `ApiProblems`, `ApiExceptionHandler`, `JwtAuthenticationExtensions`, `TenantBillingGateway`, outbox | 3 a 9 | cerca de 3.000 | não: cada serviço tem seus códigos de erro, papéis e esquemas |

Cada mudança em um bloco idêntico vira de 5 a 9 edições iguais, como no ADR-0016, e as cópias só ficam alinhadas por
disciplina e revisão. A constituição (§5.2) proíbe compartilhar entidades de domínio e "bibliotecas compartilhadas que
acoplem indevidamente os serviços", mas não proíbe código técnico comum. O README e o RFC (§10) já listavam bibliotecas
compartilhadas como trabalho planejado.

## Decisões

1. **`libs/` na raiz, dentro do `Sentinel.sln`.** As bibliotecas ficam em `libs/src/Sentinel.<Área>` e os testes em
   `libs/tests/Sentinel.<Área>.Tests`. Cada serviço as referencia por `ProjectReference`. Não há feed NuGet nem versão
   própria: a lib e os serviços evoluem juntos no mesmo commit.
2. **Só código técnico.** Uma lib não tem entidade, agregado, regra de negócio, código de erro de serviço, papel nem
   esquema de banco. Entram transporte, observabilidade, confiabilidade, metering, autenticação de chamadas entre
   serviços e utilitários HTTP. Contratos de eventos continuam de cada serviço (constituição §10.2). A exceção é um
   contrato técnico que a própria lib publica, como o `TenantUsageEvent` de `ApiRequests`. Mesmo nesse caso, o
   consumidor mantém sua cópia e o teste com a mesma amostra JSON.
3. **Camadas.** O nome do projeto diz em que camada do serviço ele pode entrar:
   - `Sentinel.<Área>.Abstractions`: sem dependências de infraestrutura ou web (as mesmas restrições da Application).
     Pode ser referenciado por Application, Infrastructure e Api.
   - `Sentinel.<Área>`: implementações com Kafka, OpenTelemetry, HTTP e afins. Pode ser referenciado por
     Infrastructure e Api.
   - `Sentinel.<Área>.AspNetCore`: middleware, filtros e extensões do pipeline HTTP. Pode ser referenciado só pela Api.

   Domain nunca referencia uma lib. Uma lib nunca referencia um serviço; entre libs, só `Abstractions` e projetos da
   mesma direção.
4. **Pontos de extensão em vez de variantes.** O que difere por serviço entra como parâmetro, opção ou interface
   implementada pelo serviço (por exemplo, o `TransientFailureClassifier` do kit de confiabilidade). Se a diferença não
   couber num ponto de extensão simples, o código fica no serviço.
5. **Mudança na lib é mudança em todos os consumidores.** Uma alteração incompatível em uma lib atualiza, no mesmo PR,
   todos os serviços que a usam. O CI já compila e testa a solution inteira, então nada a mais é necessário.
6. **Docker.** Cada Dockerfile que usa uma lib copia `libs/` do contexto `repo-root`, que o compose já define para
   todos os serviços (`COPY --from=repo-root libs /libs`, como já é feito com `Directory.Packages.props`).
7. **O que migra e o que fica.** Migram os blocos idênticos, ou cuja diferença cabe num ponto de extensão:

   | Lib | Conteúdo | Antes |
   | --- | --- | --- |
   | `Sentinel.Messaging` | `KafkaTracing` e o kit de confiabilidade (`Sentinel.Messaging.Reliability`) | 9 e 5 cópias |
   | `Sentinel.Metering` (+ `.Abstractions`, `.AspNetCore`) | medição de requisições (ADR-0016) | 6 cópias |
   | `Sentinel.Security` | tokens de serviço (`ServiceTokenOptions`, `ServiceTokenProvider`, `ServiceTokenHandler`, `AddServiceTokens`) | 5 cópias |
   | `Sentinel.Observability.AspNetCore` | `ObservabilityExtensions` (ADR-0004) | 10 cópias, com o api-gateway |
   | `Sentinel.Http.AspNetCore` | `DeprecatedRouteAttribute` (ADR-0007), `ProblemResult`, `Pagination` | 7 cópias |

   O `TransientFailureClassifier` continua em cada serviço, porque cada um reconhece as exceções das suas
   dependências. Ele é passado ao `ReliableMessageProcessor` como `Func<Exception, bool>` (decisão 4). Ficam nos
   serviços, por dependerem de códigos de erro, papéis, esquemas ou variantes de cada um: `ApiProblems`,
   `ModelValidationProblems` (usa o `ApiProblems`), `ApiExceptionHandler`, `ResponseBaseDTO`,
   `JwtAuthenticationExtensions`, `TenantAccessEvaluator`, `TenantBillingGateway` e o outbox. Migrar um deles depois
   segue as decisões 2 a 4.

## Alternativas consideradas

- **Pacote NuGet interno com versão.** Cada serviço escolheria quando atualizar, mas isso exige feed, credenciais no CI
  e no build Docker e um processo de release. Com uma solution única e CI único, esse ganho de independência não
  compensa o custo.
- **Manter as cópias.** Rejeitada: o custo cresce a cada bloco novo (o ADR-0016 trouxe mais seis cópias), e a
  divergência entre cópias só é pega na revisão.
- **Uma única lib `BuildingBlocks` com tudo.** Rejeitada: obrigaria a Application a ver dependências de
  infraestrutura, ou forçaria cada serviço a carregar o que não usa. Libs por área e por camada mantêm a direção de
  dependências da constituição.

## Consequências

- Os serviços deixam de ser independentes no código técnico: uma mudança numa lib recompila, testa e, na implantação,
  republica todos os serviços que a usam. Domínio, contratos, persistência e regras continuam de cada serviço.
- Os builds Docker passam a depender de `libs/` no contexto `repo-root`.
- A regra "serviços não compartilham código" muda para "serviços não compartilham código de domínio, contratos nem
  persistência". É preciso atualizar:
  - a constituição (§2.2, §5.2, §5.3 e §6.3);
  - o RFC (§2 e §10);
  - o `CLAUDE.md`, o README e `.claude/rules/backward-compatibility.md` ("Shared Libraries");
  - o hook `validate-architecture`, que hoje bloqueia qualquer referência para fora do serviço. Ele passa a aceitar
    `libs/` e a aplicar as regras de camada da decisão 3.
- As instruções "mantenha as N cópias em sincronia" saem da documentação à medida que cada bloco migra.

## Migração

- Expand and contract por bloco: a lib é criada, os serviços passam a referenciá-la, e as cópias são apagadas no
  mesmo PR. Não há mudança de contrato, configuração ou esquema: chaves de configuração, tópicos, métricas e payloads
  continuam iguais, e os testes existentes dos serviços valem como verificação.
- O rollback de um bloco é reverter o PR.

## Atualizações posteriores

Esta seção registra o que mudou depois da decisão, sem reescrever o texto original.

- **OpenAPI (2026-12-23, ADR-0018).** `Sentinel.Http.AspNetCore` ganhou `OpenApiExamples` (exemplos no documento de cada API), e foi criada `libs/src/Sentinel.OpenApi.Testing`, com testes em `libs/tests/Sentinel.Http.Tests`. Uma lib com sufixo `.Testing` só é referenciada por projetos de teste; o hook não distingue esse sufixo.
- **Auditoria (2026-12-23, ADR-0019).** Foram criadas `Sentinel.Auditing.Abstractions` (envelope v1 de `audit-events`,
  `IAuditEventPublisher`, `ICurrentActor`), `Sentinel.Auditing` (publicador Kafka e serialização para os outboxes) e
  `Sentinel.Auditing.AspNetCore` (`HttpCurrentActor`), com testes em `libs/tests/Sentinel.Auditing.Tests`. O envelope é
  um contrato de plataforma, como o `DeadLetterEnvelope` de `Sentinel.Messaging`; os eventos de cada serviço continuam
  no serviço.
- **Autenticação (2026-12-23, ADR-0020).** Foi criada `Sentinel.Security.AspNetCore`
  (`AddSentinelAuthentication`, `SentinelJwtOptions`, `SentinelClaims`, `IsServicePrincipal`, `TenantIds`), usada pelas
  nove APIs no lugar das cópias de `JwtAuthenticationExtensions` e `JwtOptions`. `Sentinel.Security` passou a obter os
  tokens de serviço por client credentials. Para os testes foi criada `Sentinel.Security.Testing`
  (`TestIdentityProvider`), que não referencia `Sentinel.Security.AspNetCore` (o hook não deixa uma lib `.Testing`
  referenciar uma `.AspNetCore`) e por isso repete os nomes das claims. Papéis, políticas e `TenantAccessEvaluator`
  continuam em cada serviço.
