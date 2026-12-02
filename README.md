# ArtDash

Plataforma **white-label** de pedidos e entregas: loja online, painel da empresa (pedidos, cadastros,
contas a receber), planejamento de rotas e **app do motorista** com rastreamento em tempo real.
Cada empresa (tenant) tem a própria marca — nome, logotipos, cores e fonte — e é acessada pelo seu
domínio ou subdomínio.

Arquitetura e organização de componentes herdadas do **artstore-fs** (.NET 10, Blazor Server +
MudBlazor, Clean Architecture), refeitas para o novo domínio.

## Funcionalidades

| Área | O que tem |
| --- | --- |
| Loja | Catálogo por categorias, busca, carrinho, checkout com endereço (CEP via ViaCEP), pagamento antes ou depois, "meus pedidos", página pública de rastreio com o veículo no mapa |
| Pagamento | Mercado Pago Checkout Transparente (PIX com QR Code, cartão de crédito e débito), pagamento na entrega (registrado pelo motorista) e **faturado** (B2B, com prazo, limite de crédito e contas a receber) |
| Pedidos | Quadro kanban em tempo real (SignalR) por data de entrega, lista com filtros, pedido manual pelo atendimento, **pedido retroativo** (entrega já feita, paga ou em aberto), entrega registrada pela equipe, prazo de cancelamento do cliente, histórico de status, pagamentos parciais |
| Fidelidade | **Programas de pontos** configuráveis pelo administrador: pontos por valor gasto ou por quantidade de produtos escolhidos, com vigência, meta/prêmio opcional e lançamentos manuais (bônus e trocas); o cliente vê os programas ativos e a pontuação em *Meus pontos* |
| Relatórios | Vendas por dia, status e canal; clientes e produtos em destaque; recebimentos, saldos e atrasos dos pedidos; desempenho das entregas e motoristas, com período e canal |
| Entregas | Rotas por veículo (área de cobertura, pedidos distribuídos pela rota mais próxima, desempate pelo veículo com menos pedidos), planejamento a partir da fila do veículo com sequência sugerida, quebra de veículo (rotas e pedidos para o reserva ou as rotas mais próximas), motoristas trocando de veículo a qualquer momento, mapa ao vivo, trilha GPS de cada rota |
| Rastreador | Integração com a **BMS Rastreamento**: frota ao vivo com todos os veículos da conta (situação, velocidade, endereço, trilha do dia) e posições do rastreador alimentando as rotas em andamento e o rastreio do cliente |
| Motorista | PWA instalável: rotas do dia, iniciar/encerrar, GPS contínuo com wake lock, navegação (Google Maps/Waze), comprovação de entrega e recebimento na porta |
| Cadastros | Produtos (foto, preço "de", unidade, peso), categorias, clientes (PF/PJ com Inscrição Estadual validada por UF, faturamento, pedido mínimo próprio), veículos, motoristas, usuários |
| Marca | Editor de identidade visual com pré-visualização ao vivo em todo o app; manifest PWA e ícones por empresa |
| Usuários | Perfis Administrador, Gerente, Cliente e Motorista; JWT com refresh token em cookie HttpOnly |

## Arquitetura

```
src/
  ArtDash.Shared          DTOs, enums e constantes compartilhados por servidor e UI
  ArtDash.Domain          Entidades e regras de negócio (Order, Delivery, Tenant...), sem EF Core
  ArtDash.Application     Casos de uso (commands/queries), validadores, portas; mediador próprio
  ArtDash.Infrastructure  EF Core (SQL Server), Identity + JWT, multi-tenancy, Mercado Pago, rastreador BMS, arquivos, seed
  ArtDash.UI.Client       Componentes Blazor (InteractiveServer), páginas, serviços de UI, JS
  ArtDash.UI              Host web: API REST (controllers), hub SignalR, Blazor host, OpenAPI
tests/
  ArtDash.Domain.Tests        Regras dos agregados
  ArtDash.Application.Tests   Validadores e calendário por fuso da loja
  ArtDash.Infrastructure.Tests   Modelo EF, persistência e isolamento de gravações por empresa
```

- **Multi-tenant** por host: domínio cadastrado (`pedidos.empresa.com.br`) ou subdomínio de um domínio raiz
  (`empresa.artdash.com.br`). Filtros globais do EF isolam os dados de cada empresa.
- A UI chama a própria API REST (mesmo contrato usado por apps externos); o token de acesso fica só na memória do circuito.
- Tempo real: hub `/hubs/realtime` (quadro de pedidos, mapa ao vivo, rastreio do cliente).

## Pré-requisitos

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- SQL Server 2022 local em `localhost,1433` (Developer ou Express), com TCP/IP habilitado e autenticação
  mista (SQL Server e Windows), ou outra instância acessível pela rede.

## 1. Banco de dados de desenvolvimento

O banco e o login da aplicação são criados na instância do SQL Server que já roda na máquina:

```powershell
./scripts/dev-db.ps1                            # autenticação do Windows
./scripts/dev-db.ps1 -AdminUser sa              # login SQL de administrador (a senha é pedida)
./scripts/dev-db.ps1 -Server "localhost\SQLEXPRESS"   # outra instância
```

O script é idempotente (pode rodar de novo a qualquer momento) e cria ou atualiza:

| Item | Valor |
| --- | --- |
| Servidor | `localhost,1433` |
| Banco | `ArtDash_Dev` (collation `Latin1_General_100_CI_AI`: buscas sem distinção de acentos) |
| Login da aplicação | `artdash_dev` / `ArtDash#Dev2026!` (db_owner do banco; dbcreator, só em desenvolvimento) |

A connection string de desenvolvimento já está em `src/ArtDash.UI/appsettings.Development.json`.
Para outro banco, login ou senha, passe `-Database`, `-Login` e `-Password` ao script e ajuste a connection
string (ou use `dotnet user-secrets set "ConnectionStrings:DefaultConnection" "..." --project src/ArtDash.UI`).

Recomeçar do zero (apaga todos os dados do `ArtDash_Dev`; pede confirmação, `-Force` pula): `./scripts/dev-db.ps1 -Reset`.

## 2. Rodar a aplicação

```powershell
dotnet run --project src/ArtDash.UI --launch-profile https
```

- App: <https://localhost:7180> (ou <http://localhost:5180>)
- API (documentação interativa, só em desenvolvimento): <https://localhost:7180/scalar>
- Saúde: `/healthz`

Na primeira execução a aplicação cria as tabelas e os **dados de exemplo** das empresas configuradas em
`Seed` (appsettings.Development.json).

### Acessos de teste

| Empresa | Endereço | Perfil | E-mail | Senha |
| --- | --- | --- | --- | --- |
| Distribuidora Demo | <https://localhost:7180> | Administrador | `admin@demo.local` | `Admin@12345` |
| | | Motorista | `motorista@demo.local` | `Motorista@123` |
| | | Cliente | `cliente@demo.local` | `Cliente@123` |
| Acme Bebidas (outra marca) | <http://acme.localhost:5180> | Administrador | `admin@acme.local` | `Admin@12345` |
| | | Motorista | `motorista@acme.local` | `Motorista@123` |
| | | Cliente | `cliente@acme.local` | `Cliente@123` |

> `*.localhost` aponta para a própria máquina no Chrome, Edge e Firefox. Use `http` (porta 5180) para os
> subdomínios: o certificado de desenvolvimento HTTPS cobre só `localhost`. Alternativa: `http://acme.lvh.me:5180`.

### O que vem nos dados de exemplo

Por empresa: 3 categorias, 9 produtos, 4 veículos (três com área de cobertura — oeste e sul desenhadas no mapa,
centro por bairros e faixa de CEP — e um caminhão reserva), 4 clientes (dois B2B faturados com prazo e limite de
crédito), 1 motorista e cerca de 20 pedidos espalhados por cinco semanas — pagos online, recebidos na
entrega, faturados em aberto, **um título vencido**, um cancelado, a fila de hoje (aguardando pagamento,
aguardando confirmação, confirmado, em separação, pronto) e **uma rota em andamento** com trilha GPS: o
pedido da cliente de teste é a próxima parada (veja em *Meus pedidos › Acompanhar entrega* e no
*Rastreamento ao vivo* do painel). Dois programas de pontos: *Clube de pontos* (1 ponto a cada R$ 10,00, meta de
100 pontos) e *Café premiado* (10 pontos a cada 4 pacotes de café, vigência no mês).

A parte "de hoje" é relativa ao momento em que o seed rodou. Para atualizar, recrie o banco
(`./scripts/dev-db.ps1 -Reset`) e rode a aplicação de novo.

### Fluxo de pedidos

- **Data de entrega**: todo pedido tem uma *entrega prevista*. Em *Configurações › Loja › Entregas e cancelamento*
  ficam os dias da semana com entrega e a antecedência mínima; no checkout o cliente escolhe entre os próximos dias
  de entrega. A equipe escolhe qualquer data a partir de hoje e pode alterá-la no pedido. O quadro e o planejamento
  de rotas ordenam por essa data; ao escolher o veículo no planejamento, entram só os pedidos com entrega até a data
  da rota.
- **Cancelamento pelo cliente**: com o prazo ligado (padrão: até 23:59 do dia anterior à entrega), o cliente cancela
  pela loja online qualquer pedido **não pago** que ainda não saiu para entrega, até o prazo. Pedido pago (sem estorno
  automático) ou fora do prazo: só pela loja. Desligado, vale a regra antiga (só enquanto aguardando confirmação).
- **Entrega registrada pela equipe**: Administrador e Gerente marcam *Entregue* no detalhe do pedido ou soltando o
  cartão em *Entregues hoje* no quadro, com data/hora, quem recebeu e o valor recebido na porta. Com o pedido numa
  rota em andamento, a parada é concluída (e a rota, encerrada se for a última); numa rota planejada, o pedido sai
  dela. Cancelar um pedido ou *Retirar da rota* também o tira da rota planejada — rota sem pedidos é cancelada.
- **Pedido retroativo**: em *Novo pedido*, *Já foi entregue* lança uma entrega feita antes de o pedido entrar no
  sistema: data e hora da entrega, quem recebeu, o veículo (opcional), o preço cobrado em cada item (produtos
  inativos são aceitos) e o pagamento — já pago (forma, valor e data) ou em aberto (na entrega ou faturado, com
  vencimento a partir da entrega e sem checar o limite de crédito). Ele conta nos relatórios e nos pontos na data
  da entrega e recebe o selo *Retroativo*.
- **Contas a receber**: além dos faturados, mostra os pedidos entregues sem pagamento integral (o motorista não
  recebeu, retroativo em aberto), sem vencimento, pela data da entrega.

### Programas de pontos

Só o **administrador** gerencia os programas, em *Cadastros › Programas de pontos* (`/admin/fidelidade`); o
gerente não tem acesso (tela, API e regra de negócio). Cada programa define:

- **Como pontuar**: *valor gasto* (ex.: 1 ponto a cada R$ 10,00 em produtos — sem a taxa de entrega, já com
  descontos) ou *quantidade de produtos* (ex.: 10 pontos a cada 4 unidades dos produtos escolhidos, na unidade de
  venda de cada um). O acumulado soma vários pedidos: R$ 55 + R$ 50 com passo de R$ 10 dão 10 pontos.
- **Vigência**: início e fim (opcional) no calendário da empresa. Valem os pedidos **feitos** dentro da vigência
  e **entregues** — cancelados ou ainda não entregues não pontuam. Um programa pode ser pausado.
- **Meta e prêmio** (opcionais): mostram ao cliente quanto falta para o prêmio.

A pontuação não é gravada: é calculada a partir dos pedidos, então alterar a regra, os produtos ou a vigência
recalcula todos os clientes. Na tela do programa ficam a pontuação de cada cliente e os **lançamentos manuais**
(*Lançar pontos*): créditos (bônus, correções) e débitos (troca por prêmio), que nunca deixam o saldo negativo.

O cliente vê os programas ativos hoje, a pontuação, quanto falta para os próximos pontos e para a meta em
*Meus pontos* (`/meus-pontos`, também no menu da conta e num selo da vitrine). API: `api/loyalty` (admin) e
`GET api/me/loyalty` (cliente).

### Relatórios do painel

Administradores e gerentes acessam **Relatórios** em `/admin/relatorios`. O período inclui as datas
inicial e final no fuso da empresa, começa nos últimos 30 dias e pode abranger até 366 dias. O filtro
de canal permite analisar os pedidos feitos na loja ou pelo atendimento.
As seis abas apresentam visão geral, pedidos, clientes, produtos, financeiro e entregas. **Exportar CSV**
baixa todos os indicadores do período e canal aplicados; os rankings mostram os 10 primeiros resultados.

Os indicadores de vendas e os rankings de clientes e produtos desconsideram pedidos cancelados.
Vendas e ticket médio usam o total dos pedidos, incluindo frete e desconto; o ranking de produtos
usa o valor bruto dos itens e preserva o nome e o preço registrados na venda. Clientes novos e
recorrentes são classificados pelo histórico de compras válidas, inclusive fora do período.

Os valores recebidos, em aberto e vencidos referem-se aos pedidos criados no período escolhido,
mesmo quando o pagamento ocorreu em outra data. São uma análise dessa carteira de pedidos; para
cobrança de todos os títulos, use **Contas a receber**. Atrasos consideram o vencimento anterior ao
dia atual da empresa. As entregas são analisadas pela data agendada e não recebem o filtro de canal.
As rotas canceladas aparecem na contagem de rotas, mas suas paradas não entram nos indicadores
de tentativas de entrega.

## Docker e Cloudflare Tunnel

`Dockerfile` (imagem da aplicação, HTTP na porta 8080, healthcheck em `/healthz`) e `docker-compose.yml` com a
aplicação (`artdash`, em <http://localhost:8080>, só no localhost) e o Cloudflare Tunnel (`cloudflared-artdash`,
perfil `tunnel`). O banco é um SQL Server externo, em `ARTDASH_CONNECTION_STRING`; numa instância do próprio
host, use `Server=host.docker.internal,1433;...` (exemplo no `.env.example`).

```powershell
Copy-Item .env.example .env        # connection string, ARTDASH_JWT_SIGNING_KEY, admin, domínio e token do túnel
docker compose up -d --build                        # só a aplicação
docker compose --profile tunnel up -d --build       # aplicação + túnel
docker compose logs -f artdash
```

- `COMPOSE_PROFILES=tunnel` no `.env` faz `docker compose up -d` subir também o túnel.
- A primeira empresa e o administrador vêm de `ARTDASH_TENANT_*` e `ARTDASH_ADMIN_*` (criados só se ainda não
  existirem). Logs e uploads ficam no volume `artdash-appdata`; as chaves de proteção de dados, no banco.

**Cloudflare Tunnel.** No painel Zero Trust › Networks › Tunnels, crie um túnel do tipo *cloudflared*, copie o
token para `CLOUDFLARE_TUNNEL_TOKEN` e, em *Public Hostnames*, aponte o domínio para o serviço `HTTP`
`artdash:8080`. Para várias empresas por subdomínio, use um hostname curinga (`*.seudominio.com.br`) e
`ARTDASH_ROOT_DOMAIN=seudominio.com.br`; para um domínio próprio de uma empresa, cadastre o host dela. Defina
`ARTDASH_PUBLIC_URL` com o endereço público HTTPS (webhook do Mercado Pago). O HTTPS termina na Cloudflare; a
aplicação confia nos `X-Forwarded-*` só da rede do compose (`ARTDASH_NETWORK_SUBNET`), o que mantém o IP real
do cliente nos limites de requisição. Blazor Server e SignalR usam WebSocket, habilitado por padrão na Cloudflare.
O túnel também serve no desenvolvimento: `docker compose up -d --no-deps cloudflared-artdash` sobe só o túnel;
aponte o hostname para `http://host.docker.internal:5180` (a `dotnet run`), útil para receber webhooks do
Mercado Pago em sandbox.

## Migrations

Enquanto não houver migrations, a aplicação cria o schema com `EnsureCreated` (aviso no log). Antes de
publicar, gere a migration inicial:

```powershell
dotnet tool install --global dotnet-ef
dotnet ef migrations add Initial -p src/ArtDash.Infrastructure -s src/ArtDash.UI -o Persistence/Migrations
./scripts/dev-db.ps1 -Reset   # o banco criado por EnsureCreated não tem histórico de migrations
```

Depois disso a aplicação aplica as migrations pendentes ao iniciar. O `dotnet ef` usa a connection string
do appsettings do host (ou a variável `ARTDASH_CONNECTION`).

## Mercado Pago

1. Crie uma aplicação em *Mercado Pago › Suas integrações* e pegue as credenciais de **teste**.
2. No painel: *Configurações › Pagamentos* — Public key, Access token e (opcional) assinatura do webhook.
3. Pague com os [cartões de teste](https://www.mercadopago.com.br/developers/pt/docs/checkout-api/integration-test/test-cards)
   ou PIX de teste.

Sem webhook o pagamento é confirmado pela consulta automática da página de pagamento. Para receber
webhooks em desenvolvimento, exponha a aplicação em HTTPS público (ex.: `devtunnel host -p 7180` ou ngrok),
configure `App:PublicBaseUrl` e cadastre a URL exibida em *Configurações › Pagamentos*.

## Rastreador BMS

Integração com a API da BMS Rastreamento (`https://apiv1.1gps.com.br`, documento "API de Integração BMS
Rastreamento" v1.8). Cada empresa usa a própria credencial.

1. Peça à BMS o usuário, a senha e (se houver) o App ID de acesso à API de integração.
2. No painel: *Configurações › Rastreador* — informe a credencial, use **Testar conexão** e ative a integração.
3. Os veículos do ArtDash são vinculados aos da BMS pela **placa**; quando a placa não bate, informe o
   **ID no rastreador** no cadastro do veículo.

Como funciona:

- Um serviço em segundo plano (`TrackerSyncWorker`) lê a fila online da BMS (`integracao/dados_novos`) no
  intervalo configurado por empresa e, a cada 5 minutos, a última posição de todos os veículos
  (`posicoes/ultimaPosicao`). As mudanças chegam ao navegador pelo hub SignalR (`TrackerUpdated`).
- **Rastreamento ao vivo** (`/admin/rastreamento`): todos os veículos da conta, com filtro por situação (em movimento, parado
  ligado, desligado, sem sinal), busca e a trilha do dia ao selecionar um veículo (histórico
  `posicoes/veiculo`, guardado por 3 minutos, como a BMS exige).
- **Entregas**: com "Usar o rastreador nas entregas" ligado, as posições de um veículo vinculado que está em uma
  rota em andamento são gravadas na rota como as do celular do motorista. O mapa ao vivo, o detalhe da rota e o
  rastreio público do cliente passam a mostrar a posição do rastreador. Só entram posições posteriores ao início
  da rota e mais novas que a última recebida, então celular e rastreador podem funcionar juntos.
- Comportamentos da API confirmados em produção (não estão no PDF): serviços sem parâmetros devem ir com
  corpo vazio (`posicoes/ultimaPosicao` responde 400 a `{}`); a BMS recusa requisições com menos de 2 s de
  intervalo (a aplicação espaça as chamadas por credencial); `dados_novos` responde `status: "VAZIO"` quando não
  há posição nova (é sucesso); a ignição vem no componente "Ignição" da posição.
- A fila online da BMS é consumida por credencial: não use a mesma credencial em outra integração, e com mais de
  uma instância da aplicação deixe `Tracker:WorkerEnabled=true` em apenas uma.
- O documento da BMS não define a unidade do timestamp do histórico; o padrão é milissegundos
  (`Tracker:HistoryTimestampUnit`, use `seconds` se a trilha vier vazia). Datas sem fuso são lidas em
  `Tracker:ProviderTimeZoneId`.

## Rotas dos veículos

Cada veículo tem uma **área de cobertura** em *Cadastros › Veículos › Editar › Rota e área de cobertura*: um
polígono desenhado no mapa (clique marca os pontos, arraste ajusta, clique num ponto remove), uma lista de
bairros/cidades e faixas de CEP (prefixo `045` ou `04000-000 a 04999-999`). Qualquer uma das três vale.

*Gerar pelo rastreador* (veículo vinculado à BMS) desenha a área em volta dos lugares onde o veículo parou para
entregar nos últimos 7 dias completos: paradas de 3 minutos a 3 horas, fora da loja e dos lugares onde ele passa a
noite, sem as viagens isoladas; o contorno acompanha as paradas em vez de cobrir tudo entre elas. A BMS responde
um dia de histórico por consulta e bloqueia quem consulta demais, então o ArtDash lê no máximo um dia a cada 3
minutos por credencial e guarda os dias lidos por 24 horas: os primeiros cliques usam só parte dos dias, e é só
gerar de novo para completar. A área não é salva sozinha: confira no mapa e salve.

- **Distribuição**: o pedido vai para o veículo com a **rota mais próxima** do endereço — dentro da área, bairro,
  cidade ou CEP listado conta como distância zero; fora disso vale a distância até a borda da área ou até as
  paradas que o veículo já tem. Rotas com distâncias parecidas (até a *margem de empate*, 1 km por padrão) empatam
  e o pedido vai para o veículo com **menos pedidos** em aberto. Acontece quando o pedido é feito, quando o
  endereço é localizado no mapa e em *Distribuir pedidos* (planejamento) / *Redistribuir pedidos* (veículos).
  Veículos reserva e fora de serviço não recebem pedidos automaticamente; a escolha manual (no pedido ou ao
  planejar a rota) nunca é sobrescrita.
- **Planejamento** (`/admin/entregas/nova`): escolher o veículo traz o motorista dele e a fila (os pedidos da
  rota) já na sequência sugerida (vizinho mais próximo + 2-opt a partir da loja, em linha reta).
- **Quebra**: *Veículos › ⋮ › Registrar quebra / transferir* (ou *Trocar › Registrar quebra do veículo* na rota).
  As rotas do veículo (em andamento ou planejadas) vão inteiras para um substituto — reservas primeiro, depois as
  rotas mais próximas —, e o motorista vai junto se o substituto estiver sem motorista; as rotas planejadas podem
  ser desfeitas e os pedidos distribuídos. Os pedidos da fila vão um a um (sugestão: a rota mais próxima). O
  veículo fica fora de serviço até *Voltar ao serviço*.
- **Motoristas**: um motorista dirige um veículo por vez. *Trocar motorista* (veículo) ou *Mover* (motorista):
  quem estava no veículo de destino troca de lugar com ele, e as rotas abertas dos dois veículos acompanham os
  novos motoristas. Iniciar uma rota também vincula o motorista ao veículo.
- **Rastreamento** (`/admin/rastreamento`): cada veículo aparece como *motorista · nome (ou tipo e
  modelo) · placa*, e as áreas podem ser mostradas no mapa.

## Localização dos endereços

A posição no mapa vem da geocodificação no servidor (OpenStreetMap Nominatim): busca estruturada (rua e número,
cidade, UF), depois texto sem e com o bairro, a rua sem número, a rua com grafia parecida (os Correios e o
OpenStreetMap às vezes escrevem o nome diferente, como "Arno Hoeschl" × "Arno Hoeschel": vale só um nome quase
igual, ou parecido e no mesmo CEP), o bairro e o CEP. Um resultado só vale se estiver
**na cidade e UF do endereço** e for pelo menos de nível bairro; a precisão fica gravada (número exato, rua,
bairro aproximado ou ajustada à mão) e as telas avisam quando a posição é aproximada.

- O formulário de endereço localiza sozinho quando o endereço fica completo, esquece o pin quando rua, número,
  bairro, cidade ou UF mudam e permite **ajustar no mapa** (o mais confiável). No pedido: *Ajustar no mapa* e
  *Localizar de novo*.
- Um serviço em segundo plano (`GeocodingWorker`) preenche, a cada minuto e por empresa, a posição de pedidos
  abertos, clientes e da loja que ainda não têm — e põe os pedidos localizados na rota mais próxima. Ele envia
  ao Nominatim só o endereço (sem nome nem telefone), no máximo uma requisição por segundo para a aplicação
  inteira (regra do servidor público). Para volume alto, aponte `Geocoding:NominatimBaseUrl` para um Nominatim
  próprio ou serviço compatível; `Geocoding:WorkerEnabled=false` desliga o preenchimento automático.
- **Como chegar** abre o Google Maps com origem: no painel, a loja (ou a posição do veículo, com o pedido em rota);
  no celular do motorista, a localização do aparelho. O destino é a coordenada ou, sem ela, o endereço sem o
  complemento. O app do motorista também abre as próximas paradas, em ordem, numa única rota.

Banco criado antes destas funcionalidades: rode `scripts/sql/002-vehicle-routes.sql` (idempotente; o
`001-tracker-integration.sql` vem antes). Inscrição Estadual e pedido mínimo por cliente:
`scripts/sql/003-customer-terms.sql`; programas de pontos: `scripts/sql/004-loyalty-programs.sql`; data de
entrega, prazo de cancelamento e pedidos retroativos: `scripts/sql/005-order-schedule.sql` (todos idempotentes,
nessa ordem).

## Testes

```powershell
dotnet test
```

Os testes usam xUnit v3 com a variante `xunit.v3.mtp-off`, que mantém o executor VSTest e a
compatibilidade com `dotnet test`, o adaptador do Visual Studio e `coverlet.collector`. Para gerar
relatórios de cobertura:

```powershell
dotnet test ArtDash.sln --collect:"XPlat Code Coverage" --results-directory artifacts/test-results
```

Para gerar os arquivos de publicação:

```powershell
dotnet publish src/ArtDash.UI -c Release -o artifacts/publish
```

## Configuração (appsettings)

| Seção | Uso |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | SQL Server |
| `Jwt` | Emissor, audiência, chave (≥ 32 caracteres) e validade dos tokens |
| `MultiTenancy` | `DefaultTenant` (fallback, só dev) e `RootDomains` (subdomínio = slug da empresa) |
| `Storage` | Pasta dos uploads (logos, fotos) e caminho público |
| `App:PublicBaseUrl` | Endereço HTTPS público (URLs de webhook) |
| `Api:BaseUrl` | Endereço interno pelo qual os circuitos Blazor chamam a API (loopback) |
| `Seed` | Empresas, administradores e dados de exemplo criados ao iniciar |
| `Tracker` | Rastreador BMS: worker ligado/desligado, endereço da API, timeout, unidade do timestamp do histórico e fuso das datas da BMS |
| `Geocoding` | Localização dos endereços (Nominatim): ligado/desligado, worker, endereço do serviço, User-Agent, e-mail de contato opcional, intervalo mínimo entre requisições e chamadas por empresa a cada rodada |
| `ForwardedHeaders` | Atrás de proxy reverso (IP real do cliente, esquema e host) |
| `Features:ApiReference` | Publica OpenAPI + Scalar fora de desenvolvimento |

Em produção, informe os segredos por variáveis de ambiente (`ConnectionStrings__DefaultConnection`,
`Jwt__SigningKey`), mantenha `Seed:Enabled=false` (ou só com a empresa inicial) e `MultiTenancy:DefaultTenant` vazio.
