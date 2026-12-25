# **Ingestion Service**

## **1. Visão Geral**

O **Ingestion Service** é responsável pela ingestão e processamento de eventos naturais provenientes de múltiplas fontes externas, incluindo APIs meteorológicas, dispositivos IoT, satélites e entradas via crowdsourcing.

O serviço atua como a porta de entrada do ecossistema, garantindo que todos os dados recebidos sejam:

- validados,
- padronizados,
- deduplicados,
- rastreáveis,
- e disponibilizados em tempo quase real.

Além do processamento, o serviço também mantém um modelo de leitura otimizado em **MongoDB**, seguindo o padrão **CQRS**, permitindo consultas rápidas para monitoramento operacional.

---

## **2. Responsabilidades**

O Ingestion Service é responsável por:

- Integrar-se com fontes externas (APIs REST, MQTT/AMQP, Webhooks)
- Coletar e armazenar dados brutos
- Validar a integridade e consistência dos dados recebidos
- Normalizar os dados para um formato padrão (**EventoClimaticoDTO**)
- Realizar deduplicação de eventos utilizando Redis com TTL configurável
- Publicar eventos normalizados no Kafka, pelo outbox transacional
- Persistir o payload original para fins de auditoria e reprocessamento
- Atualizar o **Read Model** no MongoDB
- Expor consultas otimizadas para consumo por dashboards e serviços downstream

---

## **3. Modelo de Domínio**

### **Agregados**

| Agregado          | Descrição                                            |
| ----------------- | ---------------------------------------------------- |
| **FonteDeDados**  | Representa a origem de um evento (API, sensor, etc.) |
| **Coleta**        | Representa um evento bruto coletado                  |
| **AmostraSensor** | Representa uma leitura individual de sensor          |

### **Objetos**

| Objeto                 | Descrição                                                   |
| ---------------------- | ----------------------------------------------------------- |
| **EventoClimaticoDTO** | Estrutura padronizada utilizada para distribuição e leitura |

**Campos principais do DTO:**

- `eventoId`
- `tipoEvento`
- `coordenadas`
- `intensidade`
- `coletadoEm`

**Observação:**
O **EventoClimaticoDTO** não faz parte do domínio. Ele pertence à camada de aplicação e também é utilizado como modelo de leitura no MongoDB.

---

## **4. Fluxo de Processamento**

O fluxo de dados segue as seguintes etapas:

1. **Ingestão**
   Recebimento ou coleta de dados a partir de fontes externas.

2. **Validação**
   Verificação da estrutura e integridade do payload.

3. **Deduplicação**
   Verificação de eventos já processados utilizando Redis.

4. **Normalização**
   Conversão do payload para o formato padrão (**EventoClimaticoDTO**), incluindo cálculo de intensidade.

5. **Publicação**
   Envio do evento normalizado para o barramento de mensageria.

6. **Atualização do Read Model**
   Persistência do evento normalizado no MongoDB.

7. **Auditoria**
   Armazenamento do payload original e metadados para rastreabilidade e reprocessamento.

---

## **5. Arquitetura e Tecnologias**

| Componente           | Tecnologia                |
| -------------------- | ------------------------- |
| Mensageria           | Kafka                     |
| Cache / Deduplicação | Redis                     |
| Read Model           | MongoDB                   |
| Armazenamento bruto  | S3 ou MinIO               |
| Banco relacional     | PostgreSQL                |
| Plataforma           | .NET 9 / C#               |
| Arquitetura          | Clean Architecture + CQRS |

---

## **6. Padrão CQRS**

### **Commands**

- `RegistrarColetaSensor`
- `RegistrarEventoNatural`

### **Events**

- `EventoClimaticoDetectado`
- `EventoNormalizado` (publicado no barramento)

### **Queries (MongoDB)**

#### **ObterUltimosEventosColetados**

Retorna os eventos mais recentes com:

- ordenação por `collectedAt DESC`
- limite configurável (padrão: 50)
- leitura otimizada via índices no MongoDB

#### **ObterEstatisticasDeColeta**

Fornece métricas agregadas:

- total de eventos
- distribuição por tipo
- intensidade mínima, máxima e média
- filtros opcionais por intervalo de datas

Implementado via **Aggregation Pipeline** do MongoDB.

---

## **7. Estrutura do Projeto**

```
services/ingestion/
├─ src/
│  ├─ Ingestion.Domain/
│  ├─ Ingestion.Application/
│  │   ├─ Commands/
│  │   ├─ Events/
│  │   └─ Queries/
│  ├─ Ingestion.Infrastructure.Write/   # PostgreSQL (Dapper), outbox, Kafka, Redis, MinIO, polling
│  ├─ Ingestion.Infrastructure.Read/    # MongoDB (read model)
│  └─ Ingestion.Api/
├─ tests/
│  ├─ Ingestion.UnitTests/
│  └─ Ingestion.IntegrationTests/
└─ Dockerfile
```

---

## **8. Observabilidade**

O serviço possui suporte a monitoramento e rastreamento através de:

### **Métricas**

- volume de eventos processados
- eventos deduplicados
- latência média de processamento
- tamanho médio dos payloads

### **Logs**

- logs estruturados utilizando Serilog

### **Tracing**

- rastreamento distribuído com OpenTelemetry

### **Visualização**

- dashboards em Grafana

---

## **9. Considerações de Negócio**

- A deduplicação evita geração de alertas redundantes para o mesmo evento
- A normalização permite interoperabilidade com múltiplos serviços downstream
- O uso de MongoDB como Read Model garante baixa latência nas consultas
- A arquitetura suporta multi-tenancy para isolamento por cidade ou organização
- A persistência dos dados brutos possibilita auditoria e reprocessamento

---

## **10. Polling de fontes externas**

Decisão em `docs/adr/ADR-0005-external-polling-and-region-identity.md`. O `SensorPollingHostedService` consulta cada fonte ligada (`Polling:<Fonte>:Enabled`) no próprio intervalo e entrega cada leitura à fonte de dados indicada na assinatura do tenant.

| Fonte | Provedor | Chave | Tipo de medição da fonte de dados | Unidade |
|---|---|---|---|---|
| Earthquake | USGS FDSN (`earthquake.usgs.gov`), raio da assinatura | não | Earthquake | Mw |
| Fire | NASA FIRMS, VIIRS S-NPP NRT, caixa da assinatura | map key | Fire | MW (FRP) |
| Flood | NOAA CDO GHCND `PRCP`, estação da assinatura | token | Rainfall | mm |
| Landslide | NOAA CDO GHCND `PRCP` acumulado na janela | token | Rainfall | mm |
| TemperatureAnomaly | NOAA CDO GHCND `TAVG`/`TMAX`/`TMIN` | token | Temperature | C |
| HumidityAnomaly | NOAA CDO GHCND `RHAV` (nem toda estação tem) | token | Humidity | % |
| WindGust / Rainfall / PressureChange | Stormglass v2 `weather/point`, só horas passadas | API key | WindSpeed / Rainfall / Pressure | m/s / mm / hPa |

O FIRMS entrega a potência radiativa (FRP) em MW, e o limiar de incêndio do domínio (`> 100`) se aplica a ela: só incêndios grandes geram evento (decisão de 2026-10-29, ING-22).

Para ligar uma fonte:

1. Cadastre a fonte de dados do tenant (`POST /api/v1/ingestion/data-sources`) com o tipo de medição da tabela e a permissão do evento esperado (ex.: `Disaster`/`Earthquake`).
2. Acrescente a assinatura em `platform/config/ingestion-polling.json` (`Polling:<Fonte>:Subscriptions`). O arquivo não é segredo.
3. No `platform/.env`, ligue a fonte (`POLLING_<FONTE>_ENABLED=true`) e informe a chave do provedor.

Uma fonte ligada com configuração inválida impede o serviço de subir, com a chave nomeada. Leituras rejeitadas pela fonte de dados (unidade, permissão) aparecem na métrica `ingestion_polling_readings_total{result="rejected"}` e no alerta "Leituras de polling rejeitadas" (ADR-0006).

---

## **11. Estado da implementação (verificado em 2026-12-23)**

**Auditoria (ADR-0019, 2026-12-23).** O registro de uma fonte de dados grava `DataSourceRegistered` (`data-source.create`, tenant da fonte) no outbox, na mesma transação da fonte e das permissões, para `audit-events`. Do endpoint só o host é gravado, porque a URL de um provedor pode levar a chave.

**API.** Base `/api/v1/ingestion`, contrato comum de `docs/compliance/services-validation.md` §4.2 e autenticação JWT (ADR-0002). O `tenantId` do corpo precisa estar nas claims `tenant_id`; se não estiver, a resposta é 403 `TENANT_ACCESS_DENIED`.

| Rota | Papel | Resultado |
|---|---|---|
| `GET /detected-events` | Read | eventos detectados, paginados, só dos tenants da identidade |
| `GET /detected-events/statistics` | Read | totais, distribuição por tipo e intensidade, com filtro de datas |
| `POST /data-sources` | Write | cadastra uma fonte de dados com suas permissões de evento; o primeiro cadastro de um tenant copia o tenant do tenants-billing para a tabela local `tenant` (ING-24) |
| `POST /sensor-collections` | Write | registra uma coleta; o domínio (climático ou desastre) vem do tipo de medição da fonte |
| `POST /climatic-collections`, `POST /disaster-collections` | Write | registra uma coleta de domínio fixo |

As três rotas de coleta respondem 429 `QUOTA_EXCEEDED` quando os eventos do tenant estão no hard limit do plano (ADR-0015).

As rotas antigas `/api/ingestion/*` foram removidas em 2026-12-23, antes do sunset anunciado de 2027-01-23 (ADR-0007), e respondem 404, junto com as consultas à coleção `events`, que nada gravava (ING-10).

**Fluxo de uma coleta.**

1. Carrega a fonte de dados do tenant, que precisa estar ativo na tabela local `tenant`, com as 2 coletas mais recentes (regra de frequência, ING-23). O status do tenant no tenants-billing é consultado no cadastro da fonte de dados, não a cada coleta: um tenant que o ingestion ainda não conhece é lido de `GET /api/v1/tenants-billing/tenants/{id}` e, se estiver ativo, gravado na tabela local na mesma transação da fonte de dados (404 no tenants-billing → `TENANT_NOT_FOUND`; inativo, sem resposta ou desativado na tabela local → `TENANT_INACTIVE`, ING-24).
   Em seguida consulta a quota do tenant (`GET /api/v1/tenants-billing/tenants/{id}/quota`, guardada 30 s por tenant e por instância). Com `events.status` em `HardLimit`, a coleta é recusada antes de qualquer gravação; no polling, o resto das leituras da assinatura é descartado (`result="quota_exceeded"`). Se o tenants-billing não responder, a coleta é aceita (ADR-0015).
2. Valida as unidades e, só nos envios HTTP, a frequência da fonte (ADR-0005).
3. Reserva a chave de deduplicação no Redis.
4. Grava o payload bruto no MinIO (`raw/{collectionId}.json`, bucket `sentinel-ingestion-service`).
5. Para cada amostra: valida a coordenada no geospatial, deriva o tipo de evento e confere a permissão da fonte. Grava o evento no read model (MongoDB) e prepara a linha do outbox.
6. Grava a coleta, as amostras e o outbox numa única transação. O `OutboxHostedService` publica depois.

O read model é gravado antes da transação. Se ela falhar, o evento aparece na leitura antes de ser publicado; a nova tentativa da mesma coleta usa os mesmos ids e completa a gravação.

**Mensageria.** O outbox publica `SensorEventDetected { CollectionId, EventType, Intensity, Latitude, Longitude, CollectedAt, EventId, TenantId }` em `climatic-event-detected` ou `disaster-event-detected`. `TenantId` entrou em 2026-11-01 (ADR-0008); linhas do outbox gravadas antes saem sem ele. O geospatial e o risk-evaluation consomem esses dois tópicos. O tópico `sensor-event-detected`, que o ingestion nunca publicou, foi removido em 2026-12-23, antes do sunset anunciado de 2027-01-31 (ADR-0012).

Cada coleta que publica eventos grava também, na mesma transação, uma linha do outbox para `tenant-usage-events`: `TenantUsageEvent { TenantId, EventsConsumed, AlertsTriggered: 0, ApiRequests: 0, ChannelUsage: 0, EventId }`, com `EventsConsumed` igual ao número de eventos da coleta e `EventId` derivado da chave da coleta, então uma coleta repetida conta uma vez no tenants-billing (ADR-0009, 2026-11-02).

**Requisições de API (ADR-0016, 2026-12-23).** Cada requisição de usuário bem-sucedida (status abaixo de 400) a `/api/v1/ingestion` conta para o tenant que ela autorizou (`TenantAccessEvaluator`); sem tenant autorizado, conta para o único tenant do token, e uma requisição que autorizou dois tenants ou veio de token de serviço não conta. `ApiRequestMeter` soma por tenant e publica um `TenantUsageEvent` só com `ApiRequests` em `tenant-usage-events` a cada `ApiRequestMetering:FlushIntervalSeconds` (60), sem outbox: uma queda perde até um intervalo.

**Persistência.** PostgreSQL `ingestion` (`tenant`, `data_source`, `event_type_permission`, `data_collection`, `sensor_sample`, `outbox`; esquema escrito à mão na seção `ingestion` do `2-schema.sql`), MongoDB (`climaticEvents` e `disasterEvents`, gravadas pelo fluxo e lidas pelo v1; `events` só atende as rotas antigas e nada grava nela), Redis (deduplicação) e MinIO (payload bruto).

**Chamadas a outros serviços.** tenants-billing (`GET /api/v1/tenants-billing/tenants/{id}`, no cadastro da fonte de dados, e `GET /api/v1/tenants-billing/tenants/{id}/quota`, a cada coleta, com cache de 30 s) e geospatial (`POST /api/v1/geospatial/operations/contains-point`, X-25).
