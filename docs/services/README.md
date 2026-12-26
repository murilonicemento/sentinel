# Especificações dos serviços

Cada serviço tem uma especificação com o desenho do bounded context e uma seção **Estado da implementação**, que
descreve o que o código faz hoje. Quando o desenho e o estado divergem, vale o estado da implementação.

| Serviço | Especificação | Estado da implementação | Última verificação declarada |
| --- | --- | --- | --- |
| ingestion | [Ingestion.md](Ingestion.md) | §11 | 2026-12-23 |
| risk-catalog | [Risk-Catalog.md](Risk-Catalog.md) | §10 | 2026-12-23 |
| geospatial | [Geospatial.md](Geospatial.md) | §11 | 2026-11-04 |
| risk-evaluation | [Risk-Evaluation.md](Risk-Evaluation.md) | §15 | 2026-11-27 |
| alert-orchestrator | [Alert-Orchestrator.md](Alert-Orchestrator.md) | §5.5 | 2026-12-23 |
| channels | [Channels-Service.md](Channels-Service.md) | "Estado da implementação" | 2026-11-04 |
| reporting | [Reporting.md](Reporting.md) | §6.12 | 2026-11-27 |
| tenants-billing | [Tenants-Billing.md](Tenants-Billing.md) | §15 | 2026-12-23 |
| audit-compliance | [Compliance-Audit.md](Compliance-Audit.md) | §21, com detalhes em [`../audit-compliance-service-status.md`](../audit-compliance-service-status.md) | 2026-12-23 |
| api-gateway | sem especificação própria | `README.md` da raiz e `CLAUDE.md` | — |

A data é a da última verificação completa da seção contra o código. Depois dessas datas, o código só mudou em duas
correções que ajustaram a própria seção no mesmo commit: geospatial (GEO-15, 2026-11-27, remoção de código sem uso) e
reporting (ADR-0013, 2026-11-30, persistência). Em 2026-12-23 a medição de requisições de API (ADR-0016) mudou
ingestion, alert-orchestrator, channels, reporting, tenants-billing e audit-compliance, e cada seção ganhou um parágrafo
sobre ela; isso não refaz a verificação completa das seções de channels e reporting. Em 2026-12-25 o geospatial ganhou
o escopo de tenant nas buscas e o índice `geospatial-events-v2` (GEO-16), com a seção ajustada no mesmo commit, sem
nova verificação completa. Situação conferida com `git log` por serviço em 2026-12-23.

## Estrutura recomendada para uma especificação nova

1. **Visão geral e responsabilidades**: o que o serviço faz e o que está fora do escopo.
2. **Bounded context**: contexto do RFC (`docs/RFC-Arquitetura.md` §4), dados próprios e isolamento.
3. **Modelo de domínio**: agregados, invariantes e o diagrama em `docs/diagrams/entities/<serviço>.mmd`.
4. **Contratos**: rotas `/api/v1/<serviço>` com papel e respostas, e eventos consumidos e publicados com o payload.
5. **Persistência, configuração e observabilidade**: armazenamentos, chaves obrigatórias, métricas, dashboards.
6. **Estado da implementação (verificado em AAAA-MM-DD)**: o que o código faz hoje e as pendências conhecidas, com os
   IDs de `docs/compliance/services-validation.md`.

Os itens 1 a 5 podem descrever o desenho; o item 6 só descreve o que foi conferido no código.
