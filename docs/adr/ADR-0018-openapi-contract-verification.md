# ADR-0018: Exemplos no OpenAPI e contrato HTTP verificado nos testes

- **Status:** Aceito em 2026-12-23
- **Data:** 2026-12-23
- **Responsável pela decisão:** Murilo (`murilonicemento`)
- **Relacionados:** ADR-0007 (versionamento e depreciação), ADR-0017 (bibliotecas compartilhadas)

## Contexto

`.claude/rules/api-design.md` exige exemplo de requisição e resposta em todo endpoint, validação do OpenAPI no CI e
checagem automática de compatibilidade de contrato. Até aqui nenhum serviço tinha exemplos, e o CI fazia só build,
format e testes. O documento OpenAPI de cada serviço só era publicado em Development (`/openapi/v1.json`), e nada
impedia que uma mudança removesse uma rota ou um campo de resposta sem alguém perceber.

Ao gerar os documentos, apareceu também um erro já existente: channels serializa enums como texto nos controllers
(`JsonStringEnumConverter` nas opções do MVC), mas o .NET 9 monta os schemas do OpenAPI a partir das opções JSON de
minimal APIs, que não tinham o conversor. O contrato publicado dizia `integer` onde a API escreve `"Sms"`.

## Decisões

1. **Exemplos gerados, com escritos à mão onde importa.** `OpenApiExamples.AddSentinelExamples(serviceName,
   ApiProblems.DefaultCodeFor)`, em `libs/src/Sentinel.Http.AspNetCore`, completa o documento de cada API:
   - corpo com `[OpenApiRequestExample<T>]` (ou `.WithMetadata(new OpenApiRequestExampleAttribute<T>())` em minimal
     APIs) usa o exemplo escrito à mão, serializado com as opções JSON do endpoint;
   - resposta Problem Details recebe o formato da plataforma: `type` como o `ApiProblems.TypeFor` de cada serviço,
     `code` padrão do serviço para o status (ou o de `[OpenApiProblemCode]`), `traceId` e erros por campo no 400;
   - os demais corpos são gerados do schema (formatos uuid, date-time, date, uri e email, enums, mínimos), com o
     envelope `ResponseBaseDTO` coerente com o status documentado.

   Os exemplos à mão cobrem os corpos principais de criação e alteração de cada serviço (16 endpoints), em
   `Api/OpenApi/RequestExamples.cs`. São objetos dos próprios DTOs, então uma mudança de DTO quebra a compilação ou o
   teste, não o exemplo em silêncio.
2. **Contrato versionado em `docs/openapi/<serviço>.v1.json`.** O documento completo de cada serviço (rotas v1 e as
   depreciadas) fica no repositório, sem a lista `servers`, que depende do host.
3. **Verificação num teste de integração por serviço.** `OpenApiContractTests`, em cada
   `tests/<Serviço>.IntegrationTests/OpenApi`, gera o documento pela `WebApplicationFactory` e chama
   `OpenApiContract.Verify` (`libs/src/Sentinel.OpenApi.Testing`). O teste falha quando:
   - o documento não é OpenAPI válido (leitura com `Microsoft.OpenApi.Readers`);
   - uma operação `/api/v1` não documenta status de sucesso ou não tem exemplo em algum corpo;
   - um exemplo não segue o schema (campo obrigatório ausente, tipo estrutural errado, valor fora do enum);
   - uma rota fora de `/api/v1` não está marcada como depreciada (ADR-0007);
   - o documento difere do arquivo versionado. A mensagem separa mudança compatível (só atualizar o arquivo) de
     mudança incompatível: operação, status de sucesso, parâmetro ou corpo removidos, campo de resposta removido,
     parâmetro ou campo de requisição que passou a ser obrigatório, tipo alterado, valor de enum que deixou de ser
     aceito na requisição.

   O teste roda no job de testes do CI, como os demais; o workflow não muda. Depois de uma mudança aprovada, o
   arquivo é regenerado com `SENTINEL_UPDATE_OPENAPI=1 dotnet test <projeto> --filter
   "FullyQualifiedName~OpenApi.OpenApiContractTests"` e entra no mesmo PR.
4. **Opções JSON de minimal APIs iguais às do MVC.** channels, alert-orchestrator e audit-compliance registram o
   `JsonStringEnumConverter` também em `ConfigureHttpJsonOptions`, para o schema mostrar o formato que a API usa.
5. **Libs `.Testing`.** `Sentinel.OpenApi.Testing` só é referenciada por projetos de teste (de serviços ou de
   `libs/tests`). O hook `validate-architecture` não distingue esse sufixo; a regra fica documentada aqui e no
   ADR-0017.

## Alternativas consideradas

- **Todos os exemplos à mão.** Rejeitada: cerca de 85 endpoints v1 com exemplo escrito e mantido à mão, para um ganho
  pequeno nas respostas, que já têm schema completo.
- **Só exemplos gerados.** Rejeitada: nos corpos de criação o valor gerado (`"string"`, `1`) não mostra o que a API
  aceita, como unidades, tipos de fonte e códigos de região.
- **oasdiff no workflow.** Rejeitada por ora: detecta mais casos, mas acrescenta uma ferramenta externa ao CI e muda
  `.github/workflows/ci.yml`. A comparação feita no teste cobre as quebras mais comuns e pode ser trocada depois.

## Consequências

- Todo endpoint documentado tem exemplo, e o Scalar passa a mostrá-los.
- Uma mudança de contrato aparece no diff de `docs/openapi/*.json` e falha o teste até o arquivo ser atualizado, o
  que obriga a revisão a olhar o contrato.
- O teste não impede uma quebra aprovada às cegas: quem regenera o arquivo pode aceitar uma quebra. A mensagem do teste
  e o diff do arquivo deixam isso visível na revisão.
- Valores primitivos de exemplo não são conferidos contra o tipo do schema, porque o leitor do Microsoft.OpenApi
  converte o exemplo para o tipo declarado ao ler.
- Endpoints sem `[ProducesResponseType]`/`.Produces` aparecem com um 200 sem corpo e passam na regra; documentar os
  status continua sendo responsabilidade de quem cria o endpoint (skill `create-api-endpoint`).
- O documento é obtido pelo provedor interno do .NET 9 (`IDocumentProvider`), por reflexão. Uma atualização do pacote
  que mude esse tipo falha no teste com mensagem clara. No .NET 10 há uma API pública para isso.
- O api-gateway não tem contrato próprio além de health e `/metrics` e fica fora da verificação.
