# Motores e Tools

O **WinProvision Store** integra **7 motores de pacotes**, um sistema unificado de diagnóstico e reparo, desinstalação inteligente por tecnologia e um conjunto isolado de utilitários nativos em `Tools/` com verificação criptográfica obrigatória.

## Motores de Pacotes Integrados

### 1. WinGet

O provedor **WinGet** adota uma arquitetura de transporte híbrido para equilibrar latência, compatibilidade e confiabilidade:

- **Busca**: prioriza execução via CLI com reserva COM para baixa latência e ampla cobertura de resultados.
- **Listagem de instalados, atualizações e mutações**: opera em modo **COM-first** no perfil padrão, usando `WinGet.ComCatalog` e `WinGet.ComInstaller` (in-process quando o processo já está elevado, ou via worker elevado acionado pelo `WinProvision Elevator`). Se a operação comprovadamente não iniciou após **30 s**, realiza fallback seguro para a CLI.
- **Vida dos objetos COM**: chamadas demoradas passam por `WinGetComSession.HoldAsync`, porque a projeção do pacote ComInterop não segura o objeto e, no processo elevado, uma coleta de memória durante a chamada causaria violação de acesso.
- **Execução como `NT AUTHORITY\SYSTEM` (`SetupComplete`)**: utiliza o cliente portátil `pinget` (`Tools/pinget`), que dispensa o registro MSIX de usuário exigido pelo `winget.exe` tradicional.
- **Bootstrap direto**: instala o App Installer e suas dependências oficiais via WinRT com verificação de SHA-256 e fallback automático para PowerShell quando necessário.
- **Segurança de atualização**: verifica mudanças de host do instalador entre versões e oferece opções dedicadas em **Gerenciadores → WinGet**:
  - Forçar pasta de instalação nas atualizações.
  - Baixar manifesto completo quando necessário.
  - Limite de tentativas para atualizações travadas (integrado ao `StuckUpgradeStore`).

### 2. Microsoft Store (`msstore`)

O provedor **Microsoft Store** gerencia aplicativos da Store e pacotes MSIX/Appx:

- **Operações via `store.exe`** com resolução de *Product IDs*. Se o `store.exe` faltar, instalar ou atualizar tenta restaurá-lo com `wsreset -i` antes (só em sessão de usuário), e espera até cerca de 10 minutos a versão baixada ser registrada. Se a Store se atualizar durante `store install` e encerrar o `store.exe`, o pedido é repetido até duas vezes.
- **Índice local (`InstalledAppxIndex`)**: mapeamento rápido de pacotes AppModel/Appx instalados para cruzar estados sem enumerações custosas.
- **Vigilância de travamento (`StoreStallWatch`)**: cancela automaticamente operações que permaneçam repetindo um estágio de espera sem progresso real após o tempo limite configurado.
- **Desinstalação nativa**: remoção direta pela API WinRT `PackageManager.RemovePackageAsync`.

### 3. Chocolatey (`choco`)

- Combina a CLI `choco.exe` para instalação, atualização e remoção com o cliente leve **`NuGetLiteClient`** para consultas e listagem rápida de metadados do repositório.
- **Bootstrap resiliente**: obtém o instalador com requisição única e trata explicitamente respostas **HTTP 429** (limite de taxa), evitando tentativas redundantes em sequência.

### 4. PowerShell 5.1 (`winps`) e PowerShell 7 (`pwsh`)

- Dois provedores independentes para gerenciar módulos da **PowerShell Gallery**.
- Consultas ao catálogo utilizam o **`NuGetLiteClient`** diretamente sobre a API NuGet v2/v3, sem abrir sessões PowerShell pesadas apenas para pesquisar pacotes.
- Bootstrap dedicado com verificação de SHA-256 tanto para dependências quanto para o instalador do motor quando ausente.

### 5. Installer Packages (`installer`)

Provedor voltado a instaladores diretos (`.exe`, `.msi`, `.msix`) publicados em feeds locais, de rede ou HTTP/HTTPS, com suporte a recibos de instalação e verificação de pacotes instalados. Para detalhes técnicos, consulte [Installer Packages](installer-packages.md) e [Pacotes Offline](pacotes-offline.md).

### 6. Catálogo WinProvision (`WinProvisionCatalog`)

Cliente HTTPS estático e verificável para `https://cdn.winprovisionstore.com.br/v3/winget/`:

- **Cadeia assinada**: valida a assinatura **ECDSA P-256** do `root.json` (`root.json.sig`) e impõe controle **anti-retrocesso** pelo campo `sequence`.
- **Integridade ponta a ponta**: confere **SHA-256** e tamanho de cada elo da cadeia com streaming e limites rígidos de buffer.
- **Seleção determinística**: escolhe o instalador correto por arquitetura (`x64`/`arm64`), escopo (máquina/usuário) e idioma.
- **Cache em disco limitado**: armazena metadados validados localmente para acelerar consultas repetidas.
- **Prioridade no provisionamento**: utilizado prioritariamente nas fases `SetupComplete` e `FirstLogon`, com fallback automático e seguro para o provedor **WinGet** caso o pacote não esteja no catálogo ou não esteja acessível.

## Saúde, Diagnóstico e Reparo

O serviço `Platform.ManagerHealth` centraliza a verificação de prontidão do ambiente e dos motores, exposto na CLI pelos comandos `doctor`, `health` e `bootstrap`:

- **`doctor`**: audita a instalação dos motores, acesso aos diretórios de estado, integridade SHA-256 das ferramentas em `Tools/` e conectividade essencial (com saída legível ou `--json`).
- **`health`**: reporta o status individual de cada provedor habilitado e possíveis ações de reparo.
- **`bootstrap`**: provisiona ou repara automaticamente os motores suportados (WinGet, Chocolatey, PowerShell Gallery / PowerShell 7) usando fluxos idempotentes e verificação criptográfica.

## Desinstalação Inteligente e Limpeza de Sobras

Para pacotes registrados no *Add/Remove Programs* (ARP) do registro do Windows, o planejamento e a execução ocorrem sem invocar `cmd.exe /c` (`LocalUninstallPlanner` e `LocalUninstaller` em `WinProvision.Core`):

- **Estratégias específicas por tecnologia**:
  - **MSI** (`msiexec`) — incluindo espera determinística no mutex `Global\_MSIExecute` em caso de erro 1618, "já removido" nos códigos `1605` e `1614` e detecção de códigos de reinicialização (`3010`, `1641`).
  - **Inno Setup** — execução silenciosa dedicada (`/SILENT` / `/VERYSILENT`).
  - **NSIS** e **InstallShield** — acompanhamento de conclusão após o instalador se copiar para `%TEMP%` e retornar o processo pai antes do término real (`RemovalTimeout` de 2 minutos).
  - **Wise** e **Squirrel** — tratamento de argumentos específicos de remoção.
  - **Steam** — acionamento do cliente e sondagem periódica até a remoção do registro.
  - **`QuietUninstallString`** — aproveita a linha silenciosa oficial registrada pelo próprio aplicativo quando disponível.
- **Elevação só pelo `WinProvision Elevator`**: programas registrados para todos os usuários já começam elevados. Nos demais, o manifesto do desinstalador (`UninstallerElevation`) decide: se ele pede administrador, o desinstalador registrado é iniciado direto pelo Elevator, sem passar pelo WinGet. A entrada também é reconhecida quando o nome registrado traz a versão no fim, como em `LocalSend version 1.17.0`. Se ainda assim o Windows recusar o desinstalador com o erro `740`, ele é repetido uma vez pelo Elevator. O código `999` do Elevator (UAC negado ou sem resposta) é relatado como permissão não concedida, sem nova tentativa. Desinstalador que recusa administrador (`0x8A150056`) roda de novo sem elevação, uma única vez.
- **Confirmação real pelo registro**: uma desinstalação só é considerada concluída quando a entrada ARP correspondente deixa de existir no registro do Windows. O inverso também vale: se o desinstalador acusa falha, mas a entrada saiu do registro, o resultado é sucesso.
- **Cancelamento com estado real**: ao cancelar, o `LocalUninstaller` confere o registro antes de responder. O `ProcessRunner` lança `ProcessStillRunningException` quando o Windows recusa encerrar o processo ou quando ele roda pelo `WinProvision Elevator`, porque encerrar o elevador não prova que o programa elevado parou.
- **Instalador ocupado**: em qualquer tecnologia, o código `1618` é repetido uma vez após a espera; se persistir, o resultado é `InstallerLocked`, com mensagem própria.
- **Repetição segura**: desinstalar o que já saiu é sucesso quando o ID é conhecido (estava na lista de instalados, foi removido pelo mesmo processo ou existe no catálogo ou na fonte). ID desconhecido continua `PackageNotFound` ou a falha original do motor. Um programa que só existe no registro (`ARP\...`) não tem catálogo: depois de removido, só o mesmo processo o reconhece. Apps Win32 da Microsoft Store continuam recusados, porque não têm pacote MSIX para conferir.
- **Limpeza seletiva de sobras (`Platform.Leftovers`)**: captura um instantâneo antes da remoção (pastas de instalação, dados em `AppData`/`ProgramData`, atalhos, serviços e tarefas agendadas), identifica resíduos após a desinstalação e permite removê-los de forma seletiva. Regras de remoção em [Limpeza de sobras](../plataforma/icones-e-interface.md#limpeza-de-sobras-platformleftovers).

## Pasta `Tools/`

Utilitários nativos e bibliotecas auxiliares de terceiros residem em `Tools/<ferramenta>/<rid>/`, acompanhados do respectivo manifesto `tool.json`, `LICENSE*` e `NOTICE*`.

### Inventário de Ferramentas

| Ferramenta | Binário | Versão | Licença | Modo de invocação | Arquiteturas | Finalidade |
| --- | --- | --- | --- | --- | --- | --- |
| `7zip-extra` | `7zr.exe` | `24.09` | Public Domain / BSD / LGPL-2.1 | `out-of-process` | `win-x64` | Extração leve de pacotes `.7z` e arquivos comprimidos sem bibliotecas nativas em processo. |
| `aria2` | `aria2c.exe` | `1.37.0` | GPL-2.0-or-later | `out-of-process` | `win-x64` | Gerenciador de downloads multi-conexão resiliente. |
| `gsudo` | `WinProvision Elevator.exe` | `2.6.1.2` | MIT | `out-of-process` | `win-x64` | Elevação UAC segura com cache de sessão controlada (baseado em `https://github.com/gerardog/gsudo`). |
| `pinget` | `pinget.exe` | `0.15.0` | MIT | `out-of-process` | `win-x64`, `win-arm64` | Cliente WinGet portátil em Rust sem dependência de registro MSIX de usuário (usado em `NT AUTHORITY\SYSTEM` no `SetupComplete`). |
| `winget-com` | `Microsoft.Management.Deployment.InProc.dll` e `WindowsPackageManager.dll` | `1.29.380` | MIT | `pinvoke-mit` | `win-x64`, `win-arm64` | Motor COM em processo do WinGet carregado no contexto elevado. |
| `winget-interop` | `winrtact.dll` | `1.29.380` | MIT | `pinvoke-mit` | `win-x64`, `win-arm64` | Runtime assinado pela Microsoft para ativação COM manual do WinGet. |

### Verificação de Integridade, Empacotamento e Licenciamento

- **Fixação dupla de SHA-256**: cada binário possui seu hash registrado em `Tools/<ferramenta>/tool.json` **e** compilado diretamente no executável em `WinProvision.Core/Tools/ToolPins.cs`. Alterar um arquivo no disco e editar apenas o `tool.json` não burla a validação.
- **Modos de invocação**:
  - `out-of-process`: executados como processos filhos isolados via `ProcessRunner` com argumentos parametrizados.
  - `pinvoke-mit`: bibliotecas sob licença MIT carregadas diretamente apenas para ativação COM do WinGet.
- **Empacotamento por RID**: no `publish`, o MSBuild copia exclusivamente os manifestos `tool.json`, arquivos `LICENSE*`/`NOTICE*` e os binários correspondentes ao `RuntimeIdentifier` alvo (`win-x64`), evitando incluir binários de outra arquitetura. A publicação conjunta da interface desktop posiciona `winprovision.exe`, `Tools/` e `Assets/Icons/` ao lado de `WinProvision.Gui.exe`.
- **Conformidade MIT + GPL-2.0 (`aria2c.exe`)**: o `aria2c.exe` (GPL-2.0-or-later) é distribuído como **agregação isolada**, invocado exclusivamente fora de processo pela linha de comando e nunca vinculado estaticamente ou dinamicamente ao código MIT do **WinProvision Store**.

## Referências

- [Documentação de Tools/](../../../Tools/README.md)
- [Avisos e Licenças de Terceiros](../../../THIRD-PARTY-NOTICES.md)
- [Installer Packages](installer-packages.md)
- [Pacotes Offline](pacotes-offline.md)
- [Arquitetura](../arquitetura.md)
