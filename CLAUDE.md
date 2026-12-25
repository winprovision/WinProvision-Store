# CLAUDE.md — Guia Técnico de Engenharia do WinProvision Store

Guia de referência para manutenção e evolução do **WinProvision Store** (versão `2.0.0`, licença **MIT**).

**Idioma obrigatório:** toda comunicação e documentação técnica deve ser escrita em **Português do Brasil (`pt-BR`)**.

---

## 1. Mapa da documentação

Antes de alterar um módulo, consulte o documento correspondente:

- **[docs/README.md](docs/README.md)** — Índice geral da documentação técnica.
- **[docs/arquitetura.md](docs/arquitetura.md)** — Camadas, isolamento modular, contratos e orquestração.
- **[docs/desempenho-e-recursos.md](docs/desempenho-e-recursos.md)** — Orçamento de CPU, RAM e disco, streaming e modo ocioso.
- **[docs/motores-e-tools.md](docs/motores-e-tools.md)** — Provedores de pacotes, bootstrap e pasta `Tools/`.
- **[docs/cli.md](docs/cli.md)** — Especificação de comandos, flags, códigos de saída e JSON.
- **[docs/interface-grafica.md](docs/interface-grafica.md)** — Arquitetura Avalonia 12, navegação, temas e localização.
- **[docs/provisionamento-e-unattend.md](docs/provisionamento-e-unattend.md)** — Provisionamento em 7 etapas, `SetupComplete`/`FirstLogon` e `autounattend.xml`.
- **[docs/office.md](docs/office.md)** — Integração com o Microsoft Office Deployment Tool (ODT).
- **[docs/plataforma-e-extensoes.md](docs/plataforma-e-extensoes.md)** — Plataforma, DPAPI, logs, notificações, agendador, LAN, backup/sync GitHub e extensões.
- **[docs/installer-packages-e-offline.md](docs/installer-packages-e-offline.md)** — Installer Packages e pacotes ZIP offline.
- **[docs/compilacao-e-distribuicao.md](docs/compilacao-e-distribuicao.md)** — Build, NativeAOT, MSI e release.

---

## 2. Estrutura do repositório

- `src/Foundation/` — Contratos e núcleo compartilhado: `WinProvision.Contracts`, `WinProvision.Core`, `WinProvision.Engine.Base` e `WinProvision.Orchestration`.
- `src/Providers/` — Provedores isolados: `WinGet`, `MicrosoftStore`, `Chocolatey`, `PowerShell`, `PowerShell7`, `InstallerPackages` e `WinProvisionCatalog`.
- `src/Platform/` — Módulos transversais: `Platform.Settings`, `Platform.Logs`, `Platform.Notifications`, `Platform.Scheduler`, `Platform.AutoUpdate`, `Platform.GitHubAuth`, `Platform.CloudBackup`, `Platform.CloudSync`, `Platform.Icons`, `Platform.InstallOptions`, `Platform.Leftovers`, `Platform.Localization` e `Platform.ManagerHealth`.
- `src/Extensions/` — Recursos opcionais e especializados: `Provisioning`, `Lan`, `Extensions.OfflinePackage`, `Extensions.Drivers`, `Extensions.WindowsUpdate`, `Extensions.GitRepositories` e `Extensions.AgentSkills`.
- `src/Apps/` — Aplicativos e composição: `WinProvision.Cli` (`winprovision.exe`), `WinProvision.Gui` (`WinProvision.Gui.exe`) e `WinProvision.Composition`.
- `src/Languages/` — Arquivos de tradução `pt-BR` e `en`.
- `src/Vendor/` — Pacotes de código de terceiros preservando integralmente seus avisos de licença.
- `tests/` — Suítes de teste: `WinProvision.Architecture.Tests`, `WinProvision.Core.Tests`, `WinProvision.Engine.Tests`, `WinProvision.Providers.Tests`, `WinProvision.Platform.Tests`, `WinProvision.Cli.Tests`, `WinProvision.Gui.Tests`, `Provisioning.Profile.Tests` e `Provisioning.Unattend.Tests`.
- `Tools/` — Binários externos isolados com `LICENSE`/`LICENSE.txt` e `tool.json` com SHA-256.
- `site/` — Site estático oficial, publicado no Cloudflare Pages por `scripts/release/Deploy-Site.ps1`.
- `installer/` — Projeto WiX Toolset 5 (`build-msi.ps1`) e modelos do Windows Sandbox.
- `scripts/` — Scripts de CI (`ci/`), desenvolvimento (`dev/`) e empacotamento/release (`release/`).

---

## 3. Regras inegociáveis de engenharia

1. **Isolamento modular absoluto:**
   - Submódulos especialistas (ex.: `WinGet.Catalog`, `WinGet.Installer`, `WinGet.Bootstrap`) cuidam apenas da própria responsabilidade e nunca conhecem ou referenciam outros submódulos ou provedores.
   - Apenas o `<Motor>.Orchestrator` coordena seus submódulos usando `OperationResult<T>`, `OperationProgress` e `OperationErrorCode`.
   - Utilitários comuns (processos, downloads, registro, locks MSI, elevação, hashing e logs) residem em `WinProvision.Core` ou `WinProvision.Engine.Base` e são consumidos via interface.
   - As fronteiras entre projetos e camadas são fiscalizadas automaticamente por `WinProvision.Architecture.Tests` (deve passar com 0 falhas).
2. **Compatibilidade NativeAOT e baixo consumo:**
   - Evite reflexão dinâmica. Use sempre `JsonSerializerContext` source-generated para serialização JSON e mantenha `<IsAotCompatible>true</IsAotCompatible>` nas bibliotecas.
   - Preserve os limites de CPU, RAM e disco sem processos residentes desnecessários.
3. **Streaming em `ProcessRunner`:**
   - Consuma `stdout` e `stderr` de processos externos linha a linha em streaming, sem acumular grandes saídas em memória.
4. **Elevação centralizada:**
   - Toda operação privilegiada deve passar exclusivamente por `IElevationService` (`WinProvision Elevator`). Não adicione chamadas diretas de elevação em outros módulos.
5. **Integridade SHA-256 de `Tools/`:**
   - Todo binário em `Tools/<nome>/` deve ter `LICENSE`/`LICENSE.txt` integral, manifesto `tool.json` e hash SHA-256 correspondente fixado em `src/Foundation/WinProvision.Core/Tools/ToolPins.cs`.
   - Ferramentas sob licença copyleft permanecem isoladas, não modificadas e invocadas exclusivamente fora de processo.
6. **Localização completa (`en` e `pt-BR`):**
   - Toda string visível ao usuário na interface deve existir em `pt-BR` e `en` sem chaves ausentes, validadas pelos testes automatizados de localização.
7. **Licenças e atribuições:**
   - Preserve os cabeçalhos de copyright nos arquivos adaptados e mantenha [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) completo e atualizado com licenças, URLs e avisos legais.
8. **Segurança e dados locais:**
   - Nunca registre tokens, senhas ou chaves privadas no código ou em logs; utilize `LogSanitizer` e Windows DPAPI para credenciais opcionais.

---

## 4. Validação obrigatória

Execute antes de concluir qualquer alteração:

```powershell
dotnet test WinProvision.Next.slnx
pwsh -File scripts/ci/Check-Repository.ps1
```

Quando alterar interoperabilidade, NativeAOT, empacotamento ou distribuição, valide também a publicação descrita em [docs/compilacao-e-distribuicao.md](docs/compilacao-e-distribuicao.md) e, se aplicável, `scripts/ci/Measure-Footprint.ps1`.

---

## 5. Boas práticas de commits

1. Revise `git status` e `git diff` antes de commitar para impedir a entrada de artefatos (`bin/`, `obj/`, `.vs/`), arquivos temporários ou segredos.
2. Escreva mensagens claras e descritivas em `pt-BR`, resumindo o escopo alterado, os testes executados e eventuais atualizações em `Tools/` ou `THIRD-PARTY-NOTICES.md`.
3. Mantenha cada commit focado em uma mudança coesa e validada pelos testes.
