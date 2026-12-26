# 5. Orquestração de Alertas

O módulo de **Orquestração de Alertas** é responsável por avaliar riscos atualizados, aplicar regras de disparo, gerenciar escalonamento e quorum, e disparar alertas para os canais apropriados, garantindo auditoria e rastreabilidade de eventos críticos.

## 5.1 Regras de Disparo

As **regras de disparo** definem quando e como um alerta deve ser emitido com base nos dados de risco e eventos recebidos.

**Fontes de entrada:**

- `EventoClimaticoDetectado` (Ingestion Service)
- `RegiaoIntersectada` (Geospatial Service)
- `RiscoAtualizado` (Risk Scoring Service)
- Configurações do **Risk Catalog** e limites por tenant

**Fluxo:**

1. Recebe `RiscoAtualizado` do **Risk Scoring Service**.
2. Avalia contra limites e políticas configuradas:
   - Tipos de risco (incêndio, inundação, terremoto, etc.)
   - Intensidade mínima para disparo
   - Horários ou janelas específicas

3. Registra abertura de **Janela de Alerta** (`JanelaAlertaAberta`) no banco de dados de sagas (PostgreSQL / MongoDB) para rastreabilidade.
4. Caso regras atendidas, dispara comando `DispararAlerta` para o **Channels Service**.

**Exemplo de lógica simplificada:**

```csharp
if (riskScore >= threshold && alertWindowOpen)
{
    DispararAlerta();
}
```

---

## 5.2 Escalonamento e Quorum

Para garantir confiabilidade e minimizar falsos positivos, o **Orquestrador de Alertas** implementa:

### 5.2.1 Escalonamento

- Alertas podem ser escalonados em múltiplos níveis:
  - **Nível 1:** Notificação inicial para autoridades locais (SMS / WhatsApp)
  - **Nível 2:** Ativação de sirenes IoT
  - **Nível 3:** Comunicação para dashboards de defesa civil e relatórios agregados

- Escalonamento pode ser configurado por **tipo de risco**, **localização** e **tenant**.

### 5.2.2 Quorum

- Alguns alertas críticos exigem **confirmação de múltiplas fontes** antes do disparo:
  - Ex.: incêndio detectado por **sensor + satélite** ou **sensor + ML model**

- Implementação:
  - Contabiliza eventos recebidos (`EventoClimaticoDetectado`, `RegiaoIntersectada`)
  - Aguarda `quorum` mínimo antes de emitir `DispararAlerta`
  - Evita disparos duplicados ou falsos positivos

**Fluxo resumido do quorum:**

```mermaid
sequenceDiagram
    participant AO as Alert Orchestrator
    participant RS as Risk Scoring
    participant GS as Geospatial
    RS->>AO: RiscoAtualizado
    GS->>AO: RegiaoIntersectada
    AO->>AO: VerificaQuorum
    alt quorum atingido
        AO->>Channels: DispararAlerta
    else
        AO->>AO: Aguarda eventos adicionais
    end
```

---

## 5.3 Integração com Outros Serviços

| Serviço                     | Papel na Orquestração                                                                  |
| --------------------------- | -------------------------------------------------------------------------------------- |
| **Ingestion Service**       | Fornece eventos normalizados (`EventoClimaticoDetectado`)                              |
| **Geospatial Service**      | Define regiões afetadas (`RegiaoIntersectada`)                                         |
| **Risk Scoring Service**    | Calcula risco atualizado (`RiscoAtualizado`)                                           |
| **Channels Service**        | Recebe comando `DispararAlerta` e envia notificações (SMS / Push / WhatsApp / Sirenes) |
| **Compliance / Audit**      | Armazena eventos de alerta (`AlertaDisparado`) para auditoria                          |
| **Reporting / Read Models** | Consolida alertas e métricas para dashboards e KPIs                                    |

---

## 5.4 Eventos e Comandos Relevantes

**Comandos:**

- `DispararAlerta` → AO → Channels
- `ConfirmarRecebimentoAlerta` → Channels → AO

**Eventos:**

- `JanelaAlertaAberta` → inicia contagem do tempo de alerta
- `AlertaDisparado` → registrado para auditoria
- `AlertaEntregue` / `AlertaConfirmado` → tracking e métricas de sucesso

---

## 5.5 Estado da implementação (verificado em 2026-12-23)

As seções anteriores descrevem o desenho. Esta descreve o que o código em `services/alert-orchestrator` faz hoje.

**Auditoria (ADR-0019, 2026-12-23).** A confirmação de uma janela publica `AlertConfirmed` (`alert.confirm`) em `audit-events` (`Kafka:Topics:Audit`), pelo outbox com PostgreSQL e direto no Kafka sem ele, com o `sub` do token como ator. O tenant é o da janela quando é UUID; senão, o registro é da plataforma e o valor vai em `Metadata.WindowTenantId`.

**API.** Base `/api/v1/alert-orchestrator`, com papel `AlertOrchestrator.Read` nas consultas e `AlertOrchestrator.Write` na confirmação (ADR-0002), contrato comum de `docs/compliance/services-validation.md` §4.2. Cada janela devolve também `confirmedAt` e `escalationLevel`:

- `GET /alert-windows/{id}`: uma janela de alerta.
- `GET /alert-windows?region=&status=&page=&pageSize=`: janelas filtradas por região e/ou status (ao menos um dos dois), da mais recente para a mais antiga, só dos tenants da identidade.
- `POST /alert-windows/{id}/confirmations`: confirma o recebimento de uma janela disparada de um dos tenants da identidade e devolve a janela (`200`). Repetir a confirmação devolve a mesma janela com a primeira data. Janela inexistente ou de outro tenant: `404 ALERT_WINDOW_NOT_FOUND`; janela não disparada: `409 ALERT_WINDOW_NOT_TRIGGERED`.

As rotas antigas `/api/alert-windows/*` foram removidas em 2026-12-23, antes do sunset anunciado de 2027-01-23 (ADR-0007), e respondem 404.

**Entrada.**

| Tópico | Evento | Tratamento |
|---|---|---|
| `risk-updated` | `RiskUpdatedEvent { EventId, Region, RiskType, RiskScore, TenantId, Timestamp, Metadata }`, publicado pelo risk-evaluation (`Region` é o `regionCode` do catálogo) | exige o tenant (sem ele, vai para o DLQ), confere no tenants-billing se ele está ativo, compara o score com o limiar do tipo de risco e abre ou alimenta a janela de alerta da região |

Cada evento é processado uma vez, com a reserva atômica `alert-orchestrator:idempotency:v2:{eventId}` no Redis. O consumidor segue o ADR-0003, com DLQ em `alert-orchestrator-dead-letter`.

**Regras.** Os limiares, a duração da janela, o quorum (mínimo de sinais, fontes distintas, exigência de sensor e de satélite) e os intervalos de escalonamento são fixos no código, por tipo de risco (`InMemoryConfigurationPort`: flood, wildfire, earthquake, landslide, storm, heatwave, os tipos climáticos que o ingestion publica, em minúsculas — rainfall, windgust e pressurechange com a regra de storm, temperatureanomaly e humidityanomaly com a de heatwave, AO-15 — e um padrão de limiar 0,75). Um `risk-updated` com score abaixo de 80% do limiar é descartado com log em `Information`. Com o piso do risk-evaluation (RE-20), uma avaliação High (0,75) alcança todas as regras menos wildfire (0,8), que pede Critical. Ainda não vêm do risk-catalog nem variam por tenant. Como todo sinal vem de `risk-updated` e conta como `SENSOR`, nenhuma regra exige satélite nem fontes distintas: o quorum é o número mínimo de sinais de risco na janela (ADR-0008). Uma janela disparada não recebe mais sinais: o sinal seguinte abre uma janela nova, que precisa do quorum de novo. O `DistributedAlertCooldownService` (15 min por `(região, tipo de risco, tenant)`, no Redis) está registrado, mas nenhum handler o chama, então não há cooldown entre disparos (verificado em 2026-12-26). O estado `Closed` existe no agregado, mas nada chama `Close`.

**Workers.** `AlertEscalationWorker` sobe o nível das janelas disparadas e ainda não confirmadas, conforme o tempo desde o disparo, e republica o `TriggerAlertCommand` com o novo nível; `AlertWindowExpirationWorker` expira as janelas vencidas.

**Confirmação de recebimento.** `POST /alert-windows/{id}/confirmations` envia o `ConfirmAlertReceiptCommand` com o escopo de tenant da identidade e o `sub` do token como autor. A primeira confirmação de uma janela disparada grava `ConfirmedAt`, publica `AlertConfirmed` em `alert-orchestrator-events` e interrompe o escalonamento; as seguintes não mudam nada (AO-14, resolvido em 2026-11-27). Se a publicação falhar depois de gravar, a resposta é erro, a janela fica confirmada e o evento não é republicado, como nos demais eventos do serviço.

**Saída.**

| Tópico | Conteúdo |
|---|---|
| `alert-orchestrator-events` | `AlertWindowOpened`, `AlertTriggered`, `AlertConfirmed`, `AlertEscalated`, `AlertClosed`, `AlertWindowExpired` |
| `alert-commands` | `TriggerAlertCommand` (disparo e cada escalonamento), com o `TenantId` da janela; consumido pelo channels |
| `reporting-events` (`Kafka:Topics:Reporting`) | `AlertTriggered` a cada janela disparada (`Severity` `HIGH`, `Channel` `none`, `EventId` `alert-triggered:{janela}`); janela sem tenant não gera evento (ADR-0010) |
| `tenant-usage-events` (`Kafka:Topics:TenantUsage`) | `TenantUsageEvent` com `AlertsTriggered: 1` a cada janela disparada, `EventId` derivado da janela; escalonamentos não contam de novo. Janela sem tenant em forma de GUID não gera uso (ADR-0009). Também `ApiRequests` das requisições à API, somado por tenant a cada minuto (ADR-0016, abaixo) |

**Requisições de API (ADR-0016, 2026-12-23).** Cada requisição de usuário bem-sucedida (status abaixo de 400) a `/api/v1/alert-orchestrator` conta para o tenant que ela autorizou (`TenantAccessEvaluator`); sem tenant autorizado, conta para o único tenant do token, e uma requisição que autorizou dois tenants ou veio de token de serviço não conta. `ApiRequestMeter` soma por tenant e publica um `TenantUsageEvent` só com `ApiRequests` em `tenant-usage-events` a cada `ApiRequestMetering:FlushIntervalSeconds` (60), sem outbox: uma queda perde até um intervalo.

**Persistência.** PostgreSQL `alert_orchestrator` (`alert_windows`, `alert_signals`, `outbox_messages`; migrations EF Core, seção do `2-schema.sql`) e Redis (idempotência). Com `Database:UsePostgreSql` / `Cache:UseRedis` desligados, os repositórios ficam em memória.

**Integração (ADR-0008, X-24).** O caminho risk-evaluation → `risk-updated` → janela → `alert-commands` → channels está ligado. O consumidor de `region-intersected`, que nenhum serviço publicava desde o ADR-0008, foi removido em 2026-12-23, antes do sunset anunciado de 2027-01-31 (ADR-0012); janelas sem tenant abertas por ele continuam legíveis pelo escopo de plataforma. `alert-orchestrator-events` é um tópico de saída, sem consumidor interno por decisão (ADR-0012). `TriggeredAlertReporter` publica o uso e o `AlertTriggered` do reporting.

**Transactional outbox (ADR-0014, 2026-12-23).** Com `Database:UsePostgreSql=true`, como no compose, os quatro ports de publicação gravam cada mensagem em `outbox_messages`, no mesmo `DbContext` da janela: os handlers e os workers publicam antes de salvar, e o `SaveChanges` grava janela e mensagens juntas ou nada. `OutboxRelayHostedService` envia as pendentes em lotes (`FOR UPDATE SKIP LOCKED`), na ordem de criação, com a chave e o `traceparent` originais, a cada `Outbox:IntervalSeconds` (padrão 5); uma falha de envio deixa a mensagem e as seguintes para a próxima passada, e as enviadas são apagadas depois de `Outbox:RetentionDays` (padrão 7). Uma queda entre o envio e o commit reenvia a mensagem, e os consumidores deduplicam pelo id do evento. Com PostgreSQL desligado (testes e execução local), os ports publicam direto no Kafka, sem essa garantia.
