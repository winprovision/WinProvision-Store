# WinProvision Store

Gerenciador de aplicativos e provisionamento automatizado para Windows (`SetupComplete`, `FirstLogon` e uso interativo), com interface desktop em **Avalonia 12** (`WinProvision.Gui.exe`) e linha de comando **NativeAOT** (`winprovision.exe`).

- **Versão:** `2.0.0` (ainda não publicada)
- **Licença:** [MIT](LICENSE)
- **Plataformas:** Windows 10 (1809+) e Windows 11 (`x64` e `ARM64`)
- **Site oficial:** <https://winprovisionstore.com.br>
- **Repositório:** <https://github.com/winprovision/WinProvision-Store>

## Principais recursos

- **7 provedores integrados:** **WinGet** (CLI e API COM), **Microsoft Store** (`store.exe`), **Chocolatey**, **PowerShell 5.1** (`winps`), **PowerShell 7** (`pwsh`), **Installer Packages** (`installer` — pastas locais/rede e feeds HTTPS) e **Catálogo WinProvision** (`https://cdn.winprovisionstore.com.br/v3/winget/`).
- **Interface gráfica Avalonia 12:** telas para descoberta, atualizações, pacotes instalados, coleções (`.ubundle` e JSON do `winget`), gerenciadores, integridade dos motores, histórico e logs, provisionamento, Microsoft Office, rede LAN, conta GitHub, extensões e configurações, com temas claro/escuro e localização `pt-BR` e `en`.
- **CLI `winprovision` NativeAOT:** comandos rápidos e previsíveis com suporte a `--json`, códigos de saída padronizados, conclusão para PowerShell, elevação controlada e API local opcional para consultar o aplicativo aberto.
- **Provisionamento unificado em 7 etapas e `autounattend.xml`:** geração de perfis declarativos e arquivos de resposta do Windows com suporte a WinPE, instalação automatizada, limpeza de pacotes Appx, ajustes de registro (`Machine` e `User`), `SetupComplete` e `FirstLogon`.
- **Microsoft Office via ODT:** configuração, download offline, exportação de XML, instalação e remoção completa usando o **Microsoft Office Deployment Tool (ODT)** oficial.
- **Pacotes offline em ZIP:** exportação de instaladores a partir de coleções `.ubundle` e instalação em ambientes sem internet com verificação de integridade.
- **Distribuição LAN (protocolo LocalSend v2):** descoberta multicast e transferência local de instaladores entre máquinas da rede (desativada por padrão).
- **Backup e sincronização GitHub opcionais:** autenticação via **GitHub OAuth Device Flow** com tokens protegidos por Windows DPAPI, backup em até 3 Gists secretos e sincronização opcional em repositório privado `winprovision-data`.
- **Extensões integradas:** **Drivers**, **Windows Update**, **Repositórios Git** e **Agent Skills**.
- **Privacidade e segurança:** zero telemetria, verificação obrigatória de SHA-256 para utilitários em `Tools/` e self-update MSI, elevação centralizada via `WinProvision Elevator` e redação automática de segredos em logs (`LogSanitizer`).

## Instalação

O instalador MSI é gerado com **WiX Toolset 5** por meio de `installer/build-msi.ps1` e instala a GUI, a CLI `winprovision.exe` e a pasta `Tools/` em `%ProgramFiles%\WinProvision Store`, registrando automaticamente a CLI no `PATH` do sistema e o protocolo `winprovision://`:

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0
```

Há também o `WinProvision.Store-<versão>-x64-Setup.exe`, com interface própria em português e inglês, que instala o mesmo MSI:

```powershell
pwsh -File installer/build-bundle.ps1 -Version 2.0.0
```

Após a instalação, abra um novo terminal e confirme:

```powershell
winprovision --version
```

Consulte [installer/README.md](installer/README.md) para os testes em Windows Sandbox e [docs/compilacao-e-distribuicao.md](docs/compilacao-e-distribuicao.md) para o fluxo completo de empacotamento e publicação.

## Uso rápido da CLI

```powershell
# Diagnóstico do ambiente, provedores e integridade de Tools/
winprovision doctor

# Buscar, instalar e atualizar pacotes
winprovision search git --source winget
winprovision install Git.Git --source winget --scope machine --silent
winprovision updates
winprovision upgrade --all --silent

# Exportar e importar coleções (.ubundle ou JSON do winget)
winprovision export estacao.ubundle
winprovision import estacao.ubundle --ignore-unavailable

# Pacotes offline e índice para Installer Packages
winprovision pkg-index .\meu-repositorio
winprovision offline export estacao.ubundle estacao-offline.zip
winprovision offline install estacao-offline.zip --yes

# Provisionamento, autounattend.xml e Microsoft Office
winprovision apply samples/workstation-profile.json --phase setup-complete
winprovision unattend generate --preset corporate --out .\autounattend.xml
winprovision office export-xml --product ProPlus2024Volume --lang pt-br --out .\configuration.xml

# Backup, agendamento e distribuição LAN
winprovision schedule enable CheckUpdates --interval 6
winprovision backup local push
winprovision lan peers
```

Para consultar a ajuda de qualquer comando, execute `winprovision <comando> --help` ou leia [docs/cli.md](docs/cli.md).

## Documentação

- **[docs/README.md](docs/README.md)** — Índice geral da documentação técnica.
- **[docs/arquitetura.md](docs/arquitetura.md)** — Camadas, contratos, isolamento modular e fluxo de orquestração.
- **[docs/desempenho-e-recursos.md](docs/desempenho-e-recursos.md)** — Orçamento de CPU, RAM e disco, streaming e modo ocioso.
- **[docs/motores-e-tools.md](docs/motores-e-tools.md)** — Provedores de pacotes, bootstrap automático e utilitários em `Tools/`.
- **[docs/cli.md](docs/cli.md)** — Referência completa de comandos, flags, códigos de saída e formato JSON.
- **[docs/interface-grafica.md](docs/interface-grafica.md)** — Estrutura da interface desktop em Avalonia 12, navegação, temas e localização.
- **[docs/provisionamento-e-unattend.md](docs/provisionamento-e-unattend.md)** — Ciclo `SetupComplete` → `FirstLogon`, perfil declarativo e geração de `autounattend.xml`.
- **[docs/office.md](docs/office.md)** — Instalação, download offline, XML e remoção do Microsoft Office via ODT.
- **[docs/plataforma-e-extensoes.md](docs/plataforma-e-extensoes.md)** — Configurações, DPAPI, logs, notificações, agendador, LAN, backup/sync GitHub e extensões.
- **[docs/installer-packages-e-offline.md](docs/installer-packages-e-offline.md)** — Fontes locais/HTTPS de instaladores `.exe`/`.msi`, assinatura digital e pacotes ZIP offline.
- **[docs/compilacao-e-distribuicao.md](docs/compilacao-e-distribuicao.md)** — Pré-requisitos, compilação NativeAOT, instalador MSI e automação de release.

Documentos de governança e apoio:

- **[AGENTS.md](AGENTS.md)** — Regras de engenharia, estrutura e validação do repositório, para pessoas e agentes de IA.
- **[CHANGELOG.md](CHANGELOG.md)** — Histórico de alterações por versão.
- **[PRIVACY.md](PRIVACY.md)** — Política de privacidade e tratamento de dados locais e de rede.
- **[.github/SECURITY.md](.github/SECURITY.md)** — Política de segurança e relato responsável de vulnerabilidades.
- **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)** — Avisos de copyright e licenças de terceiros.
- **[installer/README.md](installer/README.md)** — Geração do MSI e validação em Windows Sandbox.
- **[samples/README.md](samples/README.md)** — Explicação do perfil de exemplo (`samples/workstation-profile.json`).
- **[Tools/README.md](Tools/README.md)** — Organização, integridade SHA-256 e conformidade de licenças dos binários em `Tools/`.

## Desenvolvimento, testes e auditoria

Pré-requisitos: Windows (`x64` ou `ARM64`), **.NET SDK 10** (conforme `global.json`) e, para publicação **NativeAOT**, Visual Studio com o workload *"Desktop development with C++"*.

```powershell
# Suíte completa de testes (inclui arquitetura e cobertura de localização)
dotnet test WinProvision.Next.slnx

# Auditoria de repositório (arquivos obrigatórios, SHA-256 de Tools/, segredos, workflows e links)
pwsh -File scripts/ci/Check-Repository.ps1

# Publicação NativeAOT da CLI (win-x64)
dotnet publish src/Apps/WinProvision.Cli/WinProvision.Cli.csproj -c Release -r win-x64

# Medição de footprint (startup, CPU, pico de RAM e arquivos órfãos)
pwsh -File scripts/ci/Measure-Footprint.ps1
```

Para validar o ciclo de provisionamento em uma VM descartável como Administrador, utilize `scripts/dev/Test-ProvisioningPhases.ps1`.
