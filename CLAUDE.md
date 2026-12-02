# ArtDash

Sistema white-label multiempresa (multi-tenant) de pedidos, entregas com rastreamento e pagamento
online. Cada empresa (tenant) tem marca própria (logo, cores, fonte) e é identificada pelo host.
Arquitetura e layout derivados do `../artstore-fs` (mesmo autor): na dúvida sobre um padrão, veja
como foi feito lá.

Idioma: fale com o usuário em português. Código, identificadores e comentários em inglês; textos da
interface em pt-BR via `Strings.resx`; README e documentação em pt-BR.

## Estado atual (leia primeiro)

- A solução compila com o .NET 10.0.402 em Debug e Release. Há testes de domínio, aplicação e
  infraestrutura; esta última cobre o modelo SQL Server, a persistência dos agregados e o isolamento
  de gravações por empresa.
- Sem migrations: o banco é criado com `EnsureCreated` (aviso no log). Banco criado antes de uma funcionalidade
  nova: scripts idempotentes em `scripts/sql/` (`001-tracker-integration.sql`, `002-vehicle-routes.sql`,
  `003-customer-terms.sql`, `004-loyalty-programs.sql`, `005-order-schedule.sql`), em ordem.
- Se ainda não houver git: `git init` e commit inicial antes de mudanças grandes.

### Próximos passos

1. `dotnet build ArtDash.sln` e corrigir até zero erros. Corrija na origem; não silencie com
   `#pragma`, `!` ou casts sem entender a causa. Leia os `.sarif` (abaixo) para a lista completa.
2. `dotnet test ArtDash.sln`, todos verdes.
3. Banco: `./scripts/dev-db.ps1` (cria banco e login no SQL Server local). Rodar a app e fazer a
   verificação manual.
4. Com o modelo estável: migration inicial (comando abaixo) e `./scripts/dev-db.ps1 -Reset`.
5. Mercado Pago em sandbox: credenciais de teste em Configurações › Pagamentos; o webhook precisa
   de URL pública (túnel) para receber notificações.

## Comandos

```powershell
./scripts/dev-db.ps1        # banco + login no SQL Server local; -AdminUser sa (login SQL); -Reset recria o banco
dotnet build ArtDash.sln
dotnet test ArtDash.sln
dotnet run --project src/ArtDash.UI --launch-profile https   # https://localhost:7180 | http://localhost:5180
dotnet ef migrations add Initial -p src/ArtDash.Infrastructure -s src/ArtDash.UI -o Persistence/Migrations
```

- Banco dev: instância local do SQL Server 2022 em `localhost,1433` (a mesma do artstore), banco
  `ArtDash_Dev`, login `artdash_dev` / `ArtDash#Dev2026!`, criados por `scripts/dev-db.ps1` (roda
  `docker/mssql/init.sql`). Connection string em `src/ArtDash.UI/appsettings.Development.json`.
  Sem terminal interativo (seu shell): `-Reset -Force` não pede confirmação; com `-AdminUser`, passe
  também `-AdminPassword` (senão o script pede a senha e trava).
- Docker: `Dockerfile` (app em HTTP 8080, `/healthz`) e `docker-compose.yml` com a aplicação e o cloudflared
  (perfil `tunnel`, `CLOUDFLARE_TUNNEL_TOKEN`); sem SQL Server: o banco é externo (`ARTDASH_CONNECTION_STRING`).
  Variáveis no `.env` (`.env.example`).
- Diagnósticos do compilador: todo build (CLI ou Visual Studio) grava
  `obj/Debug/net10.0/<Projeto>.sarif` em cada projeto (`Directory.Build.targets`).
- Logs da app: console e `src/ArtDash.UI/App_Data/logs/artdash-*.log`.
- Dev: API interativa em `/scalar`, saúde em `/healthz`, hub SignalR em `/hubs/realtime`.

## Acessos de teste (seed de `appsettings.Development.json`)

| Empresa | URL | Admin | Motorista | Cliente |
| --- | --- | --- | --- | --- |
| Distribuidora Demo | https://localhost:7180 | `admin@demo.local` / `Admin@12345` | `motorista@demo.local` / `Motorista@123` | `cliente@demo.local` / `Cliente@123` |
| Acme Bebidas | http://acme.localhost:5180 | `admin@acme.local` / `Admin@12345` | `motorista@acme.local` / `Motorista@123` | `cliente@acme.local` / `Cliente@123` |

Seed por empresa (`Infrastructure/Persistence/Seeding/SampleData.cs`): 3 categorias, 9 produtos,
4 veículos (3 com área de cobertura, 1 reserva), 4 clientes (2 B2B faturados), 1 motorista e ~20 pedidos em cinco semanas, incluindo um
título vencido, a fila de hoje e uma rota em andamento com trilha GPS, e 2 programas de pontos (valor gasto e
quantidade de café). "Hoje" é relativo à hora do seed.

## Arquitetura (`src/`)

- `ArtDash.Shared`: contratos (DTOs/requests), enums, constantes. Usado pela UI.Client; não depende de nada.
- `ArtDash.Domain`: entidades e regras (Catalog, Customers, Orders, Deliveries, Payments, Tenants,
  Identity), eventos de domínio. IDs com `Guid.CreateVersion7()`.
- `ArtDash.Application`: mediator próprio (`Common/Messaging`: `ISender`, `ICommand`/`IQuery` e
  handlers, pipeline de logging + FluentValidation). Um arquivo por feature em `Features/<Área>/` com
  query/command, validator e handler juntos. Portas em `Common/Interfaces` (`IApplicationDbContext`,
  `ICurrentUser`, `ISequenceGenerator`, `IPaymentGateway`...).
- `ArtDash.Infrastructure`: EF Core 10 SQL Server (`ApplicationDbContext`, configurations,
  interceptors de auditoria/tenant e de eventos de domínio pós-save), Identity + JWT, multi-tenancy,
  Mercado Pago, rastreador BMS (`Tracking/`: gateway HTTP e `TrackerSyncWorker`), seed.
- `ArtDash.UI`: host ASP.NET Core. Controllers REST finos (enviam command/query via `ISender`; exceções
  viram ProblemDetails no `GlobalExceptionHandler`), hub SignalR, manifest PWA, Serilog.
- `ArtDash.UI.Client`: Razor class library com todos os componentes Blazor (InteractiveServer,
  prerender desligado, MudBlazor 9.11). As telas chamam a própria API REST pelos clientes tipados de
  `Services/Api/Apis.cs`, o mesmo contrato de apps externos. Regras de UI em
  `src/ArtDash.UI.Client/CLAUDE.md` (carregado ao mexer nessa pasta).
- `tests/`: xUnit + Shouldly (`ArtDash.Domain.Tests`, `ArtDash.Application.Tests`). Documentos
  válidos para teste: CPF 529.982.247-25, CNPJ 11.222.333/0001-81.

## Regras transversais

- Tenant pelo host: domínio próprio (match exato), depois subdomínio de `MultiTenancy:RootDomains`
  (= slug), depois `MultiTenancy:DefaultTenant`. Filtros globais do EF isolam por `TenantId` e o
  interceptor carimba tenant e auditoria: não atribua `TenantId` à mão nem use `IgnoreQueryFilters`
  sem motivo explícito.
- Datas em UTC no banco; dia/hora local pela timezone do tenant (`TenantClock`, `TenantTime`). Use o
  `TimeProvider` injetado, nunca `DateTime.Now`.
- Numeração de pedidos/entregas: `ISequenceGenerator.NextAsync(SequenceNames.Order, ct)` (ou
  `SequenceNames.Delivery`); o gerador salva o contexto.
- Perfis: Admin, Manager, Customer, Driver.
- Clientes PJ têm Inscrição Estadual opcional (`Shared/Documents/StateRegistration.cs`: regras do Sintegra por UF,
  validada contra a UF do endereço; "ISENTO" aceito; máscara por UF na tela). Pedido mínimo: o do cliente
  (`Customer.MinimumOrderAmount`; 0 = sem mínimo) ou, se vazio, o da loja; vale para pedidos da loja online
  (`Customer.EnsureMinimumOrder`), não para os lançados pela equipe.
- Rastreador BMS (`Features/Tracking`): credencial por empresa em Configurações › Rastreador (senha só de
  escrita). O worker lê a fila online da BMS e envia `SyncTrackerCommand` por empresa; o estado da frota
  fica em memória (`TrackerFleetCache`, instância única). Veículo ArtDash ↔ BMS pela placa ou por
  `Vehicle.TrackerId`. Com "usar nas entregas", as posições alimentam as rotas em andamento
  (`Delivery.RecordPosition`), como o celular do motorista. Nunca consulte o histórico da BMS em intervalos
  menores que 3 minutos (bloqueio da credencial); a BMS devolve no máximo 1 dia de histórico por consulta. A área
  de um veículo pode ser aprendida do histórico (`SuggestTrackerCoverageQuery` + `Domain/Deliveries/TrailCoverage.cs`:
  paradas de entrega e contorno côncavo), lendo 1 dia por vez a cada 3 minutos por credencial.
- Rotas dos veículos (`Features/Routing`, `Domain/Deliveries/Routing.cs`): cada veículo tem área de cobertura
  (polígono, bairros/cidades, faixas de CEP). `RouteAllocator` põe o pedido na rota mais próxima e, em empate
  (até `TenantRoutingSettings.TieToleranceKm`), no veículo com menos pedidos abertos; reservas e veículos fora de
  serviço não recebem pedidos automáticos e `Order.VehicleAssignedManually` nunca é sobrescrito. Pedido em rota
  segue o veículo da rota (`Delivery.ChangeVehicle` + `Order.FollowRunVehicle`). Um motorista por veículo
  (`Vehicle.DriverId`, sem índice único: a troca atualiza as duas linhas no mesmo save).
- Programas de pontos (`Features/Loyalty`, `Domain/Loyalty`): só o perfil Admin gerencia (controller
  `[Authorize(Roles = Admin)]` e `LoyaltyAccess.EnsureAdmin` em cada handler; Manager não). Regra por valor gasto
  (produtos menos desconto, sem frete) ou por quantidade dos produtos escolhidos, "a cada X ganha N pontos",
  acumulando entre pedidos. A pontuação **não é gravada**: `LoyaltyLedger` soma os pedidos `Delivered` com
  `PlacedAt` dentro da vigência (datas locais do tenant) e os lançamentos manuais (`LoyaltyAdjustment`, débito
  nunca deixa o saldo negativo). Cliente vê só os programas ativos hoje (`GET api/me/loyalty`, `/meus-pontos`).
- Fluxo de pedidos (`Features/Orders`): todo pedido tem entrega prevista (`Order.ScheduledDate`, data local; nula nos
  antigos). A agenda da loja é `Shared/Scheduling/DeliverySchedule.cs` (dias de entrega, antecedência, prazo do cliente
  "N dias antes, até HH:mm"), usada pelo servidor e pelo checkout; o servidor valida a data escolhida. Cliente cancela
  pedido não pago antes de sair até o prazo (`Order.EnsureCustomerCanCancel`); sem prazo ou sem data, só pendente.
  Equipe marca entregue (`MarkOrderDeliveredCommand`, `Order.RecordDelivery`): em rota em andamento conclui a parada,
  em rota planejada tira o pedido (`PlannedRuns`/`Delivery.RemoveStop`; rota vazia é cancelada), como no cancelamento.
  Pedido retroativo (`PlaceOrderRequest.Retroactive`, só equipe): `PlacedAt` = `DeliveredAt` no passado, preço por item,
  produtos inativos aceitos, sem limite de crédito, vencimento contado da entrega, `IsRetroactive`. Contas a receber
  (`ReceivableQueries`): faturados + entregues sem pagamento integral.
- Geocodificação só no servidor (`IGeocoder` → `NominatimGeocoder`, 1 req/s para a app toda, resultado só na
  cidade/UF do endereço e no mínimo nível bairro; `Address.Accuracy` guarda a precisão). `GeocodingWorker`
  preenche posições faltantes e redistribui. Não reintroduza geocodificação no navegador.
- Pagamento antes (online: crédito, débito e PIX via Mercado Pago Checkout Transparente) ou depois
  (na entrega, ou faturado com prazo e limite de crédito para clientes B2B). Segredos do gateway são
  só de escrita na UI.
- Central Package Management: versões só em `Directory.Packages.props` (alinhadas ao artstore-fs);
  csproj sem `Version`.
- Arquivos: siga o `.editorconfig` (UTF-8 com BOM, CRLF, 4 espaços; JSON/YAML com 2). `.sh` em LF.

## Rotas

- Loja: `/`, `/carrinho`, `/checkout`, `/meus-pedidos`, `/meus-pontos`, `/rastreio/{codigo}`; conta: `/entrar`, `/cadastro`.
- Painel: `/admin`, `/admin/pedidos` (`/quadro`, `/novo`), `/admin/entregas` (`/nova`),
  `/admin/rastreamento` (frota do rastreador BMS ao vivo), `/admin/recebiveis`, `/admin/produtos`,
  `/admin/categorias`, `/admin/clientes`, `/admin/veiculos`, `/admin/motoristas`, `/admin/usuarios`,
  `/admin/fidelidade` (`/{id}`: pontuação e lançamentos; só Admin),
  `/admin/configuracoes/loja|pagamentos|rastreador|marca`.
- Motorista (PWA): `/motorista`, `/motorista/entregas/{id}`.

## Verificação manual (depois de compilar)

- Admin: painel com indicadores; quadro de pedidos com a fila de hoje; novo pedido para cliente B2B
  faturado; plano de entrega; rastreamento ao vivo mostrando a rota em andamento.
- Motorista: rota do dia, concluir parada; a posição atualiza no mapa do painel.
- Cliente: loja, carrinho, checkout (na entrega e PIX), acompanhar a entrega.
- Marca: trocar cores/preset em Configurações › Marca e ver o preview; abrir a Acme e conferir que
  os dados das empresas não se misturam.
- Rastreador (precisa de credencial BMS real): Configurações › Rastreador › Testar conexão; Rastreamento
  ao vivo com os veículos; Veículos › Editar › *Gerar pelo rastreador*; rota em andamento com veículo vinculado se movendo pelo rastreador.
- Pontos: como Admin, criar um programa por valor gasto e outro por quantidade de produto (vigência incluindo
  hoje); entregar um pedido e ver a pontuação no programa; *Lançar pontos* (crédito e troca); como cliente, ver
  *Meus pontos* e o selo na vitrine; como Gerente, conferir que o menu e `api/loyalty` são negados.
- Pedidos: em Configurações › Loja, dias de entrega e prazo (ex.: 1 dia antes, 23:59); checkout com a escolha da data
  e o prazo; *Meus pedidos* cancela um pedido confirmado não pago dentro do prazo e recusa fora dele; no quadro, soltar
  em *Entregues hoje* (com e sem rota planejada/em andamento) e no detalhe *Marcar como entregue*, *Alterar data*,
  *Retirar da rota*; *Novo pedido › Já foi entregue* pago e em aberto (aparece em Contas a receber).
- Rotas: Veículos mostra as áreas no mapa; editar a área de um veículo e *Redistribuir pedidos*; planejar rota
  escolhendo o veículo (fila e sequência); *Registrar quebra* do veículo com rota em andamento (vai para o
  reserva com o motorista); *Trocar motorista*; no pedido, *Alterar* veículo, *Ajustar no mapa* e *Como chegar*
  saindo da loja.
