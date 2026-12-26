# **Geospatial Service**

## **1. Visão Geral**

O **Geospatial Service** é responsável pelo processamento, validação e disponibilização de dados geoespaciais utilizados pelos demais serviços da plataforma.

Seu objetivo é centralizar operações relacionadas à localização, garantindo consistência, precisão e reuso das regras espaciais em todo o ecossistema.

O serviço atua como um componente especializado, oferecendo suporte para análises baseadas em:

- localização geográfica
- área de impacto
- relações espaciais entre entidades

---

## **2. Contexto**

Diversos domínios do sistema dependem de informações geoespaciais para tomada de decisão, incluindo:

- avaliação de risco com base em localização
- detecção de eventos em regiões específicas
- análise de interseção e sobreposição de áreas
- correlação espacial entre eventos e critérios de severidade

A ausência de um serviço dedicado levaria à duplicação de lógica, aumento de acoplamento e inconsistência nos cálculos espaciais.

---

## **3. Objetivo e Escopo**

O Geospatial Service foi projetado como um microsserviço especializado em operações geográficas, com foco em:

- isolamento de responsabilidades
- alta precisão nos cálculos
- performance em operações intensivas
- reutilização por múltiplos serviços

---

## **4. Responsabilidades**

O serviço é responsável por:

- Validar e normalizar dados geoespaciais
- Executar cálculos espaciais
- Expor endpoints para consultas geográficas
- Suportar regras de negócio baseadas em localização
- Garantir consistência nos resultados entre diferentes consumidores

---

## **5. Funcionalidades Principais**

### **5.1 Processamento Geoespacial**

- Manipulação de coordenadas geográficas (latitude e longitude)
- Suporte a diferentes representações:
  - pontos
  - polígonos
  - regiões geográficas

- Conversão e validação de formatos geoespaciais

---

### **5.2 Consultas Espaciais**

- Verificação de pertencimento de ponto em área
- Detecção de interseção entre regiões
- Identificação de sobreposição parcial ou total
- Cálculo de distância entre coordenadas
- Consulta por raio (eventos dentro de uma área circular)

---

### **5.3 Integração com Domínio de Risco**

- Fornecimento de dados espaciais para avaliação de risco
- Aplicação de critérios de severidade baseados em localização
- Suporte ao **Risk Catalog Service** em decisões espaciais

---

## **6. Arquitetura**

### **Características**

- Microsserviço independente
- Comunicação via HTTP/REST
- Stateless
- Foco em operações computacionalmente intensivas isoladas do domínio principal

### **Fluxo de Processamento**

1. Serviço consumidor envia dados ou critérios geoespaciais
2. O Geospatial Service valida os dados recebidos
3. Executa os cálculos espaciais necessários
4. Retorna o resultado ao serviço solicitante

---

## **7. Integrações**

### **Serviços Consumidores**

- Ingestion Service
- Risk Catalog Service
- Outros serviços que dependam de análises geográficas

### **Responsabilidade sobre Dados**

- Não atua como fonte de verdade de eventos
- Funciona como serviço de apoio computacional
- Persistência limitada a cenários de otimização (cache ou pré-processamento)

---

## **8. Persistência e Performance**

- Utilização de bancos com suporte a operações geoespaciais, quando necessário
- Uso de cache para consultas recorrentes
- Estratégias para evitar recomputação de cálculos já realizados
- Possibilidade de pré-processamento de áreas complexas

---

## **9. Considerações Técnicas**

- Validação rigorosa de coordenadas inválidas ou fora de padrão
- Controle de precisão numérica em cálculos espaciais
- Tratamento explícito de casos de borda:
  - pontos em limites de polígonos
  - sobreposições parciais

- Design orientado à extensibilidade para novos tipos de consultas

---

## **10. Benefícios**

- Centralização da lógica geoespacial
- Redução de acoplamento entre serviços
- Consistência nos cálculos e resultados
- Facilidade de manutenção e evolução
- Base sólida para análises avançadas de risco geográfico

---

## **11. Estado da implementação (verificado em 2026-11-04)**

Estado verificado em 2026-11-04 no código de `services/geospatial` (rotas, tópicos e persistência).

**API.** Base `/api/v1/geospatial`, papel `Geospatial.Read` em todas as operações (ADR-0002), contrato comum de `docs/compliance/services-validation.md` §4.2. As operações (`/operations/*`) são cálculos sobre a entrada e não dependem de tenant; as buscas (`/events/*`) são filtradas por tenant (abaixo):

| Rota | Operação |
|---|---|
| `POST /operations/contains-point` | ponto dentro do polígono |
| `POST /operations/within-radius` | ponto dentro do raio de um centro |
| `POST /operations/intersects` | interseção de dois polígonos |
| `POST /operations/distance` | distância entre dois pontos |
| `POST /operations/evaluate-batch` | lote das operações acima |
| `POST /events/search-by-radius` | eventos indexados dentro de um raio (paginado) |
| `POST /events/search-by-polygon` | eventos indexados dentro de um polígono (paginado) |

**Tenant nas buscas (GEO-16).** Um usuário vê só os eventos dos tenants da claim `tenant_id`; com `tenantId` no corpo, só desse tenant, que precisa estar na claim (senão 403 `TENANT_ACCESS_DENIED`, sem consultar o índice). Um token sem tenant também recebe 403. Um principal de serviço (`sentinel_principal=service`) vê todos os eventos, ou os do `tenantId` pedido. Os registros de operações HTTP não têm tenant e aparecem só para principais de serviço. Cada item da resposta traz `tenantId`.

As rotas antigas `/api/geospatial/*` foram removidas em 2026-12-23, antes do sunset anunciado de 2027-01-23 (ADR-0007), e respondem 404. Ingestion e risk-catalog chamam as rotas v1 (`/operations/*`) desde 2026-11-01 e só leem o envelope v1 (X-25).

**Mensageria.**

| Tópico | Papel | Conteúdo |
|---|---|---|
| `disaster-event-detected`, `climatic-event-detected` (`KafkaConsumerOptions:Topics`) | consumido | `SensorEventDetected` do outbox do ingestion; cada evento com coordenadas válidas é indexado em `geospatial-events-v2` com `OperationType` `sensor-event-detected` e o `TenantId` do evento (ADR-0012). O tópico `sensor-event-detected`, que ninguém publicava, e a opção `KafkaConsumerOptions:TopicName` que o lia foram removidos em 2026-12-23, antes do sunset anunciado de 2027-01-31 (ADR-0012) |
| `geospatial-dead-letter` | publicado | mensagens inválidas ou que esgotaram as tentativas (ADR-0003) |

O geospatial não publica em `region-intersected`, tópico removido em 2026-12-23, antes do sunset anunciado de 2027-01-31 (ADR-0012). Até 2026-11-01, cada `intersects` HTTP verdadeiro publicava um `GeospatialOperationEvent` nesse tópico, mas uma interseção pedida por HTTP é um cálculo, não uma detecção (ADR-0008). A operação continua indexada, sem tenant.

**Persistência.** Elasticsearch, índice `geospatial-events-v2` (`Elasticsearch:DefaultIndex`; operações executadas e eventos consumidos). É dado derivado: o serviço não é fonte de verdade de eventos. O serviço cria o índice na primeira escrita ou busca, com o mapeamento explícito (`mainPoint` como `geo_point`, `tenantId` como `keyword`); se o índice existir com outro mapeamento, as operações falham e o consumidor pausa em vez de mandar para a dead-letter (`GeospatialIndexMappingException`, transitória). O índice anterior, `geospatial-events`, foi criado com mapeamento dinâmico (por isso as buscas geográficas respondiam 500) e seus documentos não têm tenant: não é lido nem migrado, e pode ser apagado (`DELETE /geospatial-events`) quando não for mais preciso para inspeção.

**Chamadores.** ingestion e risk-catalog, com token de serviço obtido por client credentials no Keycloak; o papel `Geospatial.Read` é concedido à conta de serviço de cada um (ADR-0020).
