# ADR-0016: Medição de requisições de API por tenant em cada API

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** ADR-0002 (autenticação e tenant), ADR-0009 (uso por tenant), ADR-0015 (bloqueio por quota)

## Contexto

Os planos têm limite mensal de requisições de API (`MaxApiRequestsPerMonth`), e o `TenantUsageEvent` tem o campo
`ApiRequests` desde o ADR-0009, mas nenhum serviço o preenchia. A quota de requisições nunca enchia.

O api-gateway não valida o JWT: só roteia e limita por IP. Quem sabe o tenant de uma requisição é cada API, que valida
o tenant pedido contra as claims `tenant_id` do token (`TenantAccessEvaluator`; no audit-compliance, o cabeçalho
`X-Tenant-Id`).

## Decisões

1. **Cada API conta, depois da autorização.** ingestion, alert-orchestrator, channels, reporting, tenants-billing e
   audit-compliance contam as requisições a `/api/v1` que terminam com sucesso (status abaixo de 400). risk-catalog,
   geospatial e risk-evaluation não têm dados por tenant e não contam.
2. **A quem cobrar.** Cada tenant autorizado para um token de usuário é marcado na requisição
   (`ApiRequestAttribution`). Uma requisição que autorizou um tenant é cobrada dele. Uma que autorizou dois tenants
   diferentes não é cobrada. Uma que não autorizou nenhum é cobrada do único tenant da identidade, se ela tiver
   exatamente um. Tokens de serviço não têm tenant e nunca são cobrados.
3. **Soma em memória, publicação periódica.** `ApiRequestMeter` soma por tenant e, a cada
   `ApiRequestMetering:FlushIntervalSeconds` (padrão 60), publica em `tenant-usage-events` um `TenantUsageEvent` por
   tenant, só com `ApiRequests` preenchido, chave igual ao tenant e `EventId` novo por lote. Um lote que falha é
   reenviado com o mesmo `EventId` antes do próximo, e o tenants-billing o conta uma vez. No desligamento normal, o que
   sobrou é publicado em até 5 segundos.
4. **Sem outbox.** A contagem não acompanha uma gravação no banco; uma queda do processo perde até um intervalo de
   contagem. A perda é de cobrança e a favor do cliente.
5. **Cópia por serviço.** Como não há biblioteca compartilhada, cada serviço tem sua cópia de `Metering/` em Api,
   Application e Infrastructure, como o kit de confiabilidade do ADR-0003.

## Alternativas consideradas

- **Contar no api-gateway.** Rejeitada: exigiria validar o JWT no gateway, não contaria quem chama os serviços direto e
  não sabe a quem cobrar um token com vários tenants.
- **Só nos serviços de borda** (ingestion, reporting, alert-orchestrator, channels). Rejeitada: rotas administrativas e
  de auditoria também são uso do plano.
- **Uma mensagem por requisição.** Rejeitada: volume desproporcional em `tenant-usage-events`.

## Consequências

- A quota de `apiRequests` passa a encher, e o status por recurso do ADR-0015 passa a refletir as requisições. Nada é
  bloqueado por ela: só os eventos bloqueiam a ingestão.
- Listagens de uma identidade com vários tenants, sem um tenant pedido, não são cobradas.
- Requisições recusadas (4xx) e falhas (5xx) não contam.
- Seis serviços passam a publicar em `tenant-usage-events`.

## Migração

- Aditiva. O tenants-billing atual já soma `ApiRequests` do payload. Qualquer ordem de implantação.
- Cada serviço lê `ApiRequestMetering:Topic` (obrigatório, `tenant-usage-events` no `appsettings.json`) e
  `ApiRequestMetering:FlushIntervalSeconds`.

## Atualizações posteriores

Esta seção registra o que mudou depois da decisão, sem reescrever o texto original.

- **`Metering/` em `libs/` (2026-12-23, ADR-0017).** A decisão 5 deixou de valer: `IApiRequestMeter` está em `libs/src/Sentinel.Metering.Abstractions`, o `ApiRequestMeter` e o sink Kafka em `Sentinel.Metering`, e `ApiRequestAttribution` e o middleware em `Sentinel.Metering.AspNetCore`. Os seis serviços os referenciam, e não há mais cópias.
