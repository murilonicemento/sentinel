# Especificações dos serviços

Cada serviço tem uma especificação com o desenho do bounded context e uma seção **Estado da implementação**, que
descreve o que o código faz hoje. Quando o desenho e o estado divergem, vale o estado da implementação.

| Serviço | Especificação | Estado da implementação | Última verificação declarada |
| --- | --- | --- | --- |
| ingestion | [Ingestion.md](Ingestion.md) | §11 | 2026-10-29 |
| risk-catalog | [Risk-Catalog.md](Risk-Catalog.md) | §10 | 2026-10-29 |
| geospatial | [Geospatial.md](Geospatial.md) | §11 | 2026-11-04 |
| risk-evaluation | [Risk-Evaluation.md](Risk-Evaluation.md) | §15 | 2026-10-29 |
| alert-orchestrator | [Alert-Orchestrator.md](Alert-Orchestrator.md) | §5.5 | 2026-10-29 |
| channels | [Channels-Service.md](Channels-Service.md) | "Estado da implementação" | 2026-11-04 |
| reporting | [Reporting.md](Reporting.md) | §6.12 | 2026-10-29 |
| tenants-billing | [Tenants-Billing.md](Tenants-Billing.md) | §15 | 2026-11-02 |
| audit-compliance | [Compliance-Audit.md](Compliance-Audit.md) | §21, com detalhes em [`../audit-compliance-service-status.md`](../audit-compliance-service-status.md) | sem data |
| api-gateway | sem especificação própria | `README.md` da raiz e `CLAUDE.md` | — |

Quando a seção traz uma data de verificação anterior à última mudança que ela própria descreve, essa data é a da
verificação completa original, não a da última atualização pontual. As seções de ingestion, risk-evaluation,
alert-orchestrator e reporting têm data de 2026-10-29, mas descrevem mudanças de 2026-11-01 e 2026-11-02 (ADRs 0008 a
0012), e devem ser revalidadas por inteiro. Rotas, tópicos, chaves de configuração e códigos de erro citados em todas as specs
foram conferidos por script em 2026-11-04.

## Estrutura recomendada para uma especificação nova

1. **Visão geral e responsabilidades**: o que o serviço faz e o que está fora do escopo.
2. **Bounded context**: contexto do RFC (`docs/RFC-Arquitetura.md` §4), dados próprios e isolamento.
3. **Modelo de domínio**: agregados, invariantes e o diagrama em `docs/diagrams/entities/<serviço>.mmd`.
4. **Contratos**: rotas `/api/v1/<serviço>` com papel e respostas, e eventos consumidos e publicados com o payload.
5. **Persistência, configuração e observabilidade**: armazenamentos, chaves obrigatórias, métricas, dashboards.
6. **Estado da implementação (verificado em AAAA-MM-DD)**: o que o código faz hoje e as pendências conhecidas, com os
   IDs de `docs/compliance/services-validation.md`.

Os itens 1 a 5 podem descrever o desenho; o item 6 só descreve o que foi conferido no código.
