# Documentação do Sentinel

Guia para encontrar cada documento. As regras obrigatórias estão na constituição; o restante descreve o desenho, as
decisões e o estado atual da plataforma.

| Preciso de... | Documento |
| --- | --- |
| Regras obrigatórias de arquitetura, camadas, solution e segurança | [`constitution.md`](constitution.md) |
| Visão geral da arquitetura, bounded contexts e fluxo de alertas | [`RFC-Arquitetura.md`](RFC-Arquitetura.md) |
| Diagramas de arquitetura, sequência, domínio e entidades | [`diagrams/`](diagrams/README.md) |
| Especificação e estado de um serviço | [`services/`](services/README.md) |
| Por que uma decisão foi tomada | [`adr/`](adr/README.md) |
| Achados de conformidade, contrato v1 comum e itens abertos | [`compliance/services-validation.md`](compliance/services-validation.md) |
| Contrato e estado detalhado do audit-compliance | [`audit-compliance-service-status.md`](audit-compliance-service-status.md) |
| Reprocessar mensagens das dead-letters | [`operations/dead-letter-replay.md`](operations/dead-letter-replay.md) |
| Rotacionar segredos (senhas, segredos de cliente, chaves de provedores) | [`operations/secret-rotation.md`](operations/secret-rotation.md) |
| Hooks, subagents e skills do Claude Code | [`claude-code/README.md`](claude-code/README.md) |

Comandos de build, testes e execução local estão no [`README.md`](../README.md) da raiz; o guia técnico condensado
está em [`CLAUDE.md`](../CLAUDE.md).

## Hierarquia entre documentos

1. **Constituição**: prevalece em caso de conflito, salvo exceção aprovada e registrada em ADR.
2. **ADRs**: registram as decisões e as exceções; um ADR posterior pode atualizar ou substituir um anterior.
3. **Estado da implementação** de cada spec e o relatório de conformidade: descrevem o que o código faz hoje.
4. **RFC e seções de desenho** das specs: descrevem a intenção; o que ainda não existe está marcado como previsto.

## Manter a documentação

- Atualize o documento afetado no mesmo PR da mudança de código, contrato ou configuração
  (`.claude/rules/documentation.md`).
- Ao conferir uma seção contra o código, registre a data no título ("verificado em AAAA-MM-DD").
- Não documente como implementado o que só está planejado; marque como previsto ou registre a pendência no relatório de
  conformidade.
