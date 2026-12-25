# WinProvision Store

Gerenciador de aplicativos e provisionamento automatizado para Windows (`SetupComplete`, `FirstLogon` e uso interativo), com interface em Avalonia e linha de comando (`winprovision`), licenciado sob **MIT**.

Repositório oficial: <https://github.com/winprovision/WinProvision-Store>. A versão 2.0.0 ainda não foi publicada; o instalador MSI é gerado por [installer/build-msi.ps1](installer/README.md).

## Documentação da Arquitetura e Implantação

Para manter a documentação organizada, direta e fácil de navegar, o planejamento está dividido em módulos curtos:

- **[CLAUDE.md](CLAUDE.md)** — Regras de execução, isolamento modular e política obrigatória de commits por bloco.
- **[docs/arquitetura/01-VISAO-E-BENCHMARK.md](docs/arquitetura/01-VISAO-E-BENCHMARK.md)** — Premissas, comparação com os melhores projetos do GitHub (`UniGetUI`, `winget-cli`, `pinget`, `Scoop`) e política de reuso MIT.
- **[docs/arquitetura/02-ARQUITETURA-MODULAR.md](docs/arquitetura/02-ARQUITETURA-MODULAR.md)** — Estrutura de camadas, isolamento de submódulos especialistas e contratos de erro/progresso.
- **[docs/arquitetura/03-RECURSOS-E-PREVISIBILIDADE.md](docs/arquitetura/03-RECURSOS-E-PREVISIBILIDADE.md)** — Engenharia de baixo consumo (CPU, RAM, SSD), previsibilidade e NativeAOT.
- **[docs/arquitetura/04-MOTORES-BOOTSTRAP-E-TOOLS.md](docs/arquitetura/04-MOTORES-BOOTSTRAP-E-TOOLS.md)** — Verificação/provisionamento automático de motores (`WinGet`, `Store.exe`, `Chocolatey`) e padrão da pasta `Tools/`.
- **[docs/arquitetura/05-ESPECIFICACAO-CLI.md](docs/arquitetura/05-ESPECIFICACAO-CLI.md)** — Especificação da CLI consonante com `winget.exe` e `store.exe`.
- **[docs/planos/06-PLANO-DE-IMPLANTACAO-BLOCOS.md](docs/planos/06-PLANO-DE-IMPLANTACAO-BLOCOS.md)** — Plano inicial de implantação (`BLOCO-01` a `BLOCO-14`).
- **[docs/blocos/motor/07-BLOCOS-REFINAMENTO.md](docs/blocos/motor/07-BLOCOS-REFINAMENTO.md)** — Blocos especialistas de correção, COM/APIs do Windows, elevação e hardening (`BLOCO-15` a `BLOCO-19`).
- **[docs/blocos/plataforma/08-BLOCOS-PLATAFORMA.md](docs/blocos/plataforma/08-BLOCOS-PLATAFORMA.md)** — Módulos de plataforma (`BLOCO-20` a `BLOCO-25`): Configurações/DPAPI, Logs, Notificações, Agendador/EcoQoS, Auto-Atualização e Backup GitHub Gist.
- **[docs/blocos/plataforma/09-BLOCOS-LAN-E-ICONS.md](docs/blocos/plataforma/09-BLOCOS-LAN-E-ICONS.md)** — Distribuição LAN LocalSend v2 e catálogo Microsoft Fluent Icons (`BLOCO-26` a `BLOCO-28`).
- **[docs/blocos/motor/10-BLOCO-FECHAMENTO-MOTOR.md](docs/blocos/motor/10-BLOCO-FECHAMENTO-MOTOR.md)** — Fechamento do motor, auditoria NativeAOT, footprint e empacotamento (`BLOCO-29` e `BLOCO-30`).
- **[docs/blocos/interface/11-BLOCOS-GUI-AVALONIA.md](docs/blocos/interface/11-BLOCOS-GUI-AVALONIA.md)** — Interface gráfica Avalonia 12 estilo UniGetUI (`BLOCO-31` a `BLOCO-36`).
- **[docs/README.md](docs/README.md)** — Índice completo de toda a documentação em `docs/` (`01` a `39`).
- **[Tools/README.md](Tools/README.md)** & **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)** — Organização de binários de terceiros e conformidade de licenças.

## Perfis, testes e medições

- **[samples/workstation-profile.json](samples/workstation-profile.json)** — Perfil de exemplo documentado em [samples/README.md](samples/README.md) (tweaks `Machine`/`User` e limpeza Appx).
- **[scripts/dev/Test-ProvisioningPhases.ps1](scripts/dev/Test-ProvisioningPhases.ps1)** — Harness do ciclo `doctor` → `SetupComplete` → `FirstLogon`. Sem `-Live` só faz verificações estáticas. Com `-Live` altera o sistema: use somente em uma VM descartável como Administrador.
- **[scripts/ci/Measure-Footprint.ps1](scripts/ci/Measure-Footprint.ps1)** — Mede startup, CPU, pico de RAM (limite 25 MB) e arquivos órfãos do binário NativeAOT.

Publicação NativeAOT (x64):

```powershell
dotnet publish src/Apps/WinProvision.Cli/WinProvision.Cli.csproj -c Release -r win-x64
```

O link NativeAOT exige o Visual Studio com o workload "Desktop development with C++". Se o `vswhere.exe` não estiver no PATH, inclua `C:\Program Files (x86)\Microsoft Visual Studio\Installer`.
