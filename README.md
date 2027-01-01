# WinProvision Store

Instale, atualize e configure aplicativos no Windows em um só lugar — pela interface gráfica ou pela linha de comando, sem telemetria.

[![CI](https://github.com/winprovision/WinProvision-Store/actions/workflows/ci.yml/badge.svg)](https://github.com/winprovision/WinProvision-Store/actions/workflows/ci.yml)
[![Licença MIT](https://img.shields.io/badge/licen%C3%A7a-MIT-blue.svg)](LICENSE)
![Windows 10/11 x64](https://img.shields.io/badge/Windows-10%20(1809%2B)%20%7C%2011%20(x64)-0078D6.svg)

[Site oficial](https://winprovisionstore.com.br) · [Documentação](docs/README.md) · [Referência da CLI](docs/uso/cli/referencia-cli.md) · [Privacidade](PRIVACY.md)

---

## Interface

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/discover-dark.png">
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/screenshots/discover-light.png">
  <img alt="Tela Descobrir pacotes do WinProvision Store" src="docs/assets/screenshots/discover-dark.png" width="100%">
</picture>

<details>
<summary>Ver mais telas da interface (Atualizações, Provisionamento, Office e Pacotes instalados)</summary>

| Atualizações de software | Provisionamento |
| --- | --- |
| ![Atualizações de software](docs/assets/screenshots/updates-dark.png) | ![Provisionamento](docs/assets/screenshots/provisioning-dark.png) |

| Microsoft Office (ODT) | Pacotes instalados |
| --- | --- |
| ![Microsoft Office](docs/assets/screenshots/office-dark.png) | ![Pacotes instalados](docs/assets/screenshots/installed-dark.png) |

</details>

---

## O que ele faz

- **Várias fontes em uma só tela:** busca, instala, atualiza e remove programas do WinGet, Microsoft Store, Chocolatey, PowerShell (5.1 e 7), fontes próprias de instaladores (`.exe`/`.msi`) e do catálogo WinProvision.
- **Atualizações sob controle:** atualiza tudo de uma vez, ignora versões que você prefere pular, limpa sobras após desinstalar e agenda verificações pelo Agendador de Tarefas do Windows, sem manter processos rodando em segundo plano.
- **Listas e pacotes sem internet:** exporta sua seleção de aplicativos (`.ubundle` ou JSON do `winget`) para replicar em outro PC ou monta um `.zip` autossuficiente para instalar em máquinas offline.
- **Formatação e provisionamento prontos:** cria coleções de aplicativos e perfis com tema, papel de parede e ajustes do sistema, além de gerar o `autounattend.xml` para instalar o Windows de forma automatizada.
- **Mídia WinPE própria:** gera pendrive ou ISO que instala o Windows 10 (22H2) ou Windows 11 (`x64`) em computadores UEFI, sem intervenção ou com as escolhas feitas na tela do WinPE.
- **Microsoft Office oficial:** configura, baixa para uso offline, instala e remove o Microsoft Office usando o Office Deployment Tool (ODT) da Microsoft.
- **Rede local e backup opcionais:** compartilha instaladores entre computadores na mesma rede e faz backup de perfis e listas localmente ou na sua conta do GitHub, com credenciais protegidas pelo Windows.
- **Privacidade e transparência:** zero telemetria, conferência de integridade (SHA-256) das ferramentas embutidas e interface em português e inglês, com temas claro e escuro.

---

## Instalação

**Requisitos:** Windows 10 (1809 ou superior) ou Windows 11 (`x64`).

Baixe o instalador na página de [Releases no GitHub](https://github.com/winprovision/WinProvision-Store/releases/latest). Os arquivos ainda não têm assinatura digital, então o Windows pode avisar que o editor é desconhecido; confira o SHA-256 pelo arquivo `.sha256` publicado ao lado de cada instalador.

Há duas opções de instalador:

- **Instalador assistido (`Setup.exe`):** interface guiada em português e inglês; instala em `%ProgramFiles%\WinProvision Store`, cria o atalho no Menu Iniciar e permite marcar o ícone na Área de Trabalho e a inclusão do comando `winprovision` no `PATH`.
- **Pacote MSI (`WinProvision.Store-<versão>-x64.msi`):** indicado para instalação silenciosa ou implantação corporativa (`msiexec /i WinProvision.Store-<versão>-x64.msi /qn /norestart`).

Para gerar o instalador a partir do código-fonte:

```powershell
pwsh -File installer/build-bundle.ps1 -Version 2.0.0
```

Se quiser apenas o MSI, execute `pwsh -File installer/build-msi.ps1 -Version 2.0.0`. O guia de validação em Windows Sandbox está em [installer/README.md](installer/README.md).

Depois de instalar, abra um novo terminal e confirme:

```powershell
winprovision --version
```

---

## Exemplos rápidos da CLI

A linha de comando `winprovision` mostra resultados em colunas alinhadas no terminal (e aceita `--json` em quase todos os comandos para uso em scripts).

### Verificar e aplicar atualizações

```powershell
winprovision updates
```

```text
→ Verificando atualizações em todos os provedores...
7zip.7zip  7-Zip  24.08 → 24.09    winget
Git.Git    Git    2.47.0 → 2.47.1  winget
Resumo: 2 pacotes · Exit code: 0
```

```powershell
winprovision upgrade --all --silent
```

```text
→ Verificando atualizações em todos os provedores...
  2 pacotes elegíveis · 0 bloqueados por política
[1/2] 7zip.7zip  24.08 → 24.09   [OK]
[2/2] Git.Git    2.47.0 → 2.47.1 [OK]
Resumo: 2 atualizados, 0 falhas · Exit code: 0
```

### Outros comandos úteis

```powershell
# Diagnóstico do ambiente, provedores e integridade de Tools/
winprovision doctor

# Buscar e instalar um aplicativo
winprovision search "7-zip" --source winget
winprovision install Git.Git --source winget --scope machine --silent

# Exportar lista de pacotes e gerar instalador offline
winprovision export estacao.ubundle
winprovision offline export estacao.ubundle estacao-offline.zip
winprovision offline install estacao-offline.zip --yes

# Provisionamento, autounattend.xml e Microsoft Office
winprovision apply samples/workstation-profile.json --dry-run
winprovision unattend generate --preset default --language pt-BR --out .\unattend
winprovision office export-xml --product ProPlus2024Volume --lang pt-br --out .\office.xml
```

Execute `winprovision <comando> --help` para ver as opções de qualquer comando ou consulte a referência completa em [docs/uso/cli/referencia-cli.md](docs/uso/cli/referencia-cli.md).

---

## Compilar e contribuir

**Pré-requisitos:** Windows `x64`, **.NET SDK 10** (versão definida em [global.json](global.json)) e, para publicação NativeAOT, Visual Studio com o workload *"Desktop development with C++"*.

```powershell
# Executar toda a suíte de testes (incluindo arquitetura e traduções)
dotnet test WinProvision.Next.slnx

# Validar estrutura do repositório, hashes de Tools/, workflows e links
pwsh -File scripts/ci/Check-Repository.ps1
```

### Documentação e governança

- **[docs/README.md](docs/README.md)** — Índice completo da documentação ([uso](docs/uso/README.md) e [desenvolvimento](docs/desenvolvimento/README.md)).
- **[docs/uso/primeiros-passos/instalacao-e-atualizacao.md](docs/uso/primeiros-passos/instalacao-e-atualizacao.md)**, **[docs/uso/primeiros-passos/interface-e-navegacao.md](docs/uso/primeiros-passos/interface-e-navegacao.md)** e **[docs/uso/cli/referencia-cli.md](docs/uso/cli/referencia-cli.md)** — Primeiros passos, interface Avalonia 12 e linha de comando.
- **[docs/uso/provisionamento/perfis-de-provisionamento.md](docs/uso/provisionamento/perfis-de-provisionamento.md)**, **[docs/uso/provisionamento/microsoft-office.md](docs/uso/provisionamento/microsoft-office.md)**, **[docs/uso/pacotes/pacotes-offline.md](docs/uso/pacotes/pacotes-offline.md)** e **[docs/uso/README.md](docs/uso/README.md)** — Provisionamento, Office, pacotes offline, backup, LAN e extensões.
- **[docs/desenvolvimento/arquitetura.md](docs/desenvolvimento/arquitetura.md)**, **[docs/desenvolvimento/desempenho-e-recursos.md](docs/desenvolvimento/desempenho-e-recursos.md)**, **[docs/desenvolvimento/pacotes/motores-e-tools.md](docs/desenvolvimento/pacotes/motores-e-tools.md)** e **[docs/desenvolvimento/compilacao-e-distribuicao.md](docs/desenvolvimento/compilacao-e-distribuicao.md)** — Arquitetura, desempenho, provedores, build NativeAOT, MSI/Burn e release.
- **[.github/CONTRIBUTING.md](.github/CONTRIBUTING.md)** e **[AGENTS.md](AGENTS.md)** — Como contribuir e regras de engenharia do repositório.
- **[CHANGELOG.md](CHANGELOG.md)** · **[PRIVACY.md](PRIVACY.md)** · **[.github/SECURITY.md](.github/SECURITY.md)** · **[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)** · **[samples/README.md](samples/README.md)** · **[Tools/README.md](Tools/README.md)**

Distribuído sob a licença [MIT](LICENSE).
