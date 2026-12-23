# ADR-0015: Bloqueio por quota só na ingestão, pelo recurso de eventos

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** ADR-0002 (autenticação entre serviços), ADR-0009 (uso por tenant), ADR-0014 (outbox)

## Contexto

O tenants-billing acumula o uso de cada tenant por mês civil e calcula um status de quota contra os limites do plano
(ADR-0009). Até agora nenhum serviço agia sobre esse status: os `TenantBillingGateway` só conferiam se o tenant estava
ativo. Um tenant no hard limit continuava consumindo tudo.

O status também era um só, o maior percentual entre eventos, alertas, requisições de API e canais. Com ele não dava
para saber qual recurso tinha acabado.

Bloquear em qualquer ponto do pipeline tem um custo diferente. Recusar uma coleta nova deixa de medir um risco que o
tenant não pagou para medir. Recusar um alerta ou uma notificação de um evento já aceito pode deixar alguém sem aviso
de um desastre real.

## Decisões

1. **Status por recurso.** O tenants-billing expõe `GET /api/v1/tenants-billing/tenants/{tenantId}/quota` (papel
   `Read`), com o período corrente (`yyyy-MM` no fuso do tenant), o status do período e, para `events`, `alerts`,
   `apiRequests` e `channels`, os campos `used`, `limit`, `percentage` e `status`. O status de cada recurso vem do seu
   próprio percentual contra os limites de soft e hard limit do plano. Um período sem uso está dentro do limite.
2. **Só a ingestão bloqueia, e só pelos eventos.** Antes de aceitar uma coleta (HTTP ou polling), o ingestion consulta a
   quota do tenant. Com `events.status` em `HardLimit`, a coleta é recusada antes de qualquer gravação: no `/api/v1`, a
   resposta é 429 `QUOTA_EXCEEDED`; no polling, o resto das leituras daquela assinatura é descartado (métrica
   `result="quota_exceeded"`). Essas leituras não voltam depois; o período seguinte começa uma quota nova.
3. **Alertas e notificações nunca são bloqueados por quota.** O alert-orchestrator e o channels continuam conferindo
   só se o tenant está ativo. O excedente de alertas e canais fica registrado no uso e nos eventos de quota.
4. **Falha aberta.** Se o tenants-billing não responder (erro, tempo esgotado ou tenant desconhecido), a coleta é
   aceita. A quota é uma regra de cobrança e não impede, sozinha, a entrada de um evento de risco.
5. **Cache curto.** O ingestion guarda a resposta por 30 segundos por tenant e por instância, incluindo a falha aberta,
   para que um polling com muitas leituras faça uma consulta só e uma queda do tenants-billing não atrase cada coleta.

## Alternativas consideradas

- **Cada serviço bloqueia pelo seu recurso** (ingestion pelos eventos, alert-orchestrator pelos alertas, channels pelos
  canais). Rejeitada: um alerta real deixaria de sair por motivo de cobrança.
- **Só expor o status, sem bloquear.** Rejeitada: os limites dos planos continuariam sem efeito.
- **Tratar o hard limit como tenant inativo nos gateways.** Rejeitada: bloquearia também alertas e notificações, e
  pelo status combinado, não pelo recurso esgotado.

## Consequências

- Um tenant no hard limit de eventos para de alimentar o pipeline até o próximo período ou até mudar de plano.
- A recusa chega com atraso: o uso é contado de forma assíncrona (`tenant-usage-events`) e a resposta fica em cache por
  até 30 segundos. Uma coleta pode passar um pouco do limite.
- `ApiRequests` continua sem medição (ADR-0009), então seu status nunca sai de `WithinLimit`.
- As rotas antigas `/api/ingestion/*` também recusam a coleta, com o tratamento de erro que já tinham.

## Migração

- Rota e campo novos são aditivos. Implantar primeiro o tenants-billing: um ingestion novo diante de um tenants-billing
  antigo recebe 404 na quota e, pela falha aberta, aceita a coleta.
- Nenhuma mudança de banco.

## Atualizações posteriores

Esta seção registra o que mudou depois da decisão, sem reescrever o texto original.

- **`ApiRequests` medido (2026-12-23, ADR-0016).** O status de `apiRequests` passa a refletir as requisições de API. Continua sem bloquear nada.
