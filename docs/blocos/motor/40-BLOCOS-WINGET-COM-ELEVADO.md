# BLOCOS 381–386 — Instalação pela API COM do WinGet em processo elevado

Status: **implementado (BLOCOS 382–385); validação em VM pendente (BLOCO-386).**

Mudanças em relação ao plano abaixo:

- O escopo cresceu para paridade com o UniGetUI e o app antigo: a API COM também atende busca, instalados e
  atualizações (`WinGet.ComCatalog`), e operações sem elevação, no próprio processo.
- Modo **Padrão** (Gerenciadores → WinGet → API COM do WinGet): API COM primeiro, WinGet CLI em caso de falha.
  `Desativado` usa só a CLI. A CLI também obedece a `WINPROVISION_WINGET_COM=disabled`; ela não lê a escolha da tela.
- Com `pinget` ou executável personalizado, a COM não é usada (regra do UniGetUI).
- BLOCO-434: a busca passou a usar a CLI primeiro, com a COM de reserva. A COM lê a versão de cada resultado no
  manifesto (338 resultados: 31 s, contra 0,8 s na CLI).
- Detalhes, versões, fontes e download continuam pela CLI do WinGet.
- Verificado em NativeAOT (win-x64, CLI publicada): consultas; instalar, atualizar e desinstalar sem elevação;
  instalar e desinstalar em escopo de máquina pelo Elevator. **Não verificado:** cancelamento, atualização elevada,
  uso pela interface, `SYSTEM` e ARM64.

## Objetivo

Quando um pacote da fonte `winget` exigir administrador, instalar, atualizar e desinstalar pela API COM do
WinGet (`Microsoft.Management.Deployment`) dentro de um processo elevado pelo WinProvision Elevator, com progresso
e resultado estruturados. Hoje o Elevator eleva `winget.exe`/`pinget.exe` e o resultado vem do texto e do código
de saída.

## Referência (app antigo, MIT)

Em `WinProvision-Store/src/WinProvision.PackageManagement`:

| Arquivo | O que aproveitar |
| --- | --- |
| `ElevatedComProtocol.cs` | Pedido validado em Base64, marcador de pronto, linhas de progresso e resultado |
| `WinGetService.Elevation.cs` | Sondagem do protocolo, UAC recusado como resultado final, regra de fallback |
| `InProcessWinGetFactory.cs` | Carga das DLLs `InProcCom` por caminho absoluto com SHA-256, CLSIDs permitidos |
| `WinProvision.PackageManagement.csproj` | `ComInterop` e `InProcCom` 1.29.380, `CsWinRT` 2.3.1 e propriedades de NativeAOT |

Não portar o `WinGetService` inteiro nem o disjuntor de estratégias do `WinGetFactoryHelper`.

## Desenho

```text
WinGet.Orchestrator  ──escolhe o transporte──►  WinGet.Installer      (CLI, como hoje)
                     └───────────────────────►  WinGet.ComInstaller   (novo)
                                                    │ IElevationService (Core)
                                                    ▼
                          Elevator ► winprovision.exe --internal-winget-com <pedido>
                                                    │
                                       WinGet.Interop (ativação in-proc + projeção COM)
```

- `WinGet.ComInstaller` referencia só `Contracts`, `Core` e `WinGet.Interop`. Ele não conhece o `WinGet.Installer`.
- O processo elevado é o próprio `winprovision.exe`, com um verbo interno que não aparece na ajuda.
- Se o processo atual já for administrador ou `SYSTEM` (`SetupComplete`), chama o COM direto, sem processo filho.

## Quando usar COM

Todas as condições precisam valer; senão, segue pela CLI como hoje.

1. Fonte `winget` (a `msstore` continua como está).
2. A operação precisa de elevação, ou o processo já é elevado.
3. Sem opções que só a CLI cumpre: argumentos extras, `--override`, `--purge` e ignorar hash.

## Regra de segurança do fallback

A CLI só é tentada se o instalador **comprovadamente não começou** (falha de ativação, conexão ou busca do pacote).
Depois de entregue ao COM, qualquer falha, resposta ausente ou resposta duplicada é resultado final. UAC recusado e
bloqueio por política também são finais. Isso evita executar um instalador duas vezes.

## Blocos

### BLOCO-381 — Prova de viabilidade em NativeAOT
Publicar um executável mínimo em NativeAOT que carregue as DLLs `InProcCom` elevado, conecte ao catálogo `winget`
e instale um pacote pequeno.
**Pronto quando:** funciona em win-x64 como administrador e como `SYSTEM` numa VM, e há medição de tamanho e pico
de RAM. **Se falhar, os demais blocos não começam.**

### BLOCO-382 — Binários e interop
- `Tools/winget-com/{win-x64,win-arm64}` com `tool.json`, pinos em `ToolPins.cs` e `THIRD-PARTY-NOTICES.md`.
- `ComInterop` e `CsWinRT` em `Directory.Packages.props`; ativação em `WinGet.Interop`.
**Pronto quando:** DLL ausente ou adulterada é recusada em teste.

### BLOCO-383 — `WinGet.ComInstaller` e contrato do worker
- Instalar, atualizar e desinstalar, convertendo progresso para `OperationProgress` e erros para `OperationErrorCode`.
- Protocolo versionado com `JsonSerializerContext`, limite de tamanho e validação do ID e dos caminhos.
**Pronto quando:** testes cobrem pedido inválido, resposta duplicada, truncada e sem marcador de pronto.

### BLOCO-384 — Worker elevado
- Verbo `--internal-winget-com` na CLI, que exige processo administrador.
- Cancelamento precisa chegar ao processo elevado; encerrar só o lado sem elevação não basta.
**Pronto quando:** progresso e resultado atravessam o Elevator e o cancelamento encerra a operação.

### BLOCO-385 — Orquestrador e composição
- `WinGetOrchestrator` decide o transporte, reaproveitando `WinGetTransportSelector`.
- Ligar em `CliComposition` e `GuiComposition`; a GUI localiza o `winprovision.exe` instalado ao lado dela.
- Ajuste para forçar `com`, `cli` ou `auto` (padrão `auto`), para diagnóstico.
**Pronto quando:** os testes das regras de transporte e fallback passam e a arquitetura não acusa fronteira.

### BLOCO-386 — Empacotamento e validação
- MSI e publish levam `Tools/winget-com`.
- Roteiro em VM: usuário padrão com UAC, UAC recusado, administrador, `SetupComplete` e ARM64 se houver máquina.
- Remover `WinRtActivator` e `winget-interop` se nada mais os usar.

Cada bloco termina com `dotnet test WinProvision.Next.slnx` e commit próprio, conforme o `CLAUDE.md`.

## Riscos

| Risco | Tratamento |
| --- | --- |
| Projeção COM falhar em NativeAOT | BLOCO-381 antes de qualquer outra coisa |
| Tamanho do instalador e orçamento de RAM no worker | Medir no BLOCO-381 e decidir com o número |
| Worker elevado trocado em pasta gravável pelo usuário | Só usar COM com o executável em local protegido (instalação por máquina) |
| DLLs fixas ficarem atrás do WinGet do sistema | Atualizar versão e pinos juntos |

## Fora do escopo

COM para operações sem elevação, para listagem ou pesquisa, e para `msstore`.
