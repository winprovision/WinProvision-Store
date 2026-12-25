# AGENTS.md — Regras de trabalho do WinProvision Store

Estas regras valem para **qualquer agente de IA** e para **toda** tarefa neste repositório. Se algo impedir você de cumprir uma delas, pare e diga qual e por quê. Nunca a contorne em silêncio.

Responda, documente e escreva commits em **português do Brasil (`pt-BR`)**, de forma direta e curta.

---

## 1. Regras de ouro

1. **Faça o que o usuário pediu, por inteiro, e só isso.** Não troque o pedido por uma versão que você prefere, não reduza o escopo sem avisar e não acrescente recurso, refatoração ou arquivo que ninguém pediu.
2. **Não invente.** Nome de arquivo, classe, comando, flag, API, versão ou comportamento só entram depois de conferidos no código, na execução ou na documentação oficial.
3. **Só diga "feito", "testado" ou "funcionando" com prova desta tarefa:** o comando executado e o resultado. O que não foi verificado é declarado como não verificado.
4. **Falha é informação.** Se um teste, build ou comando falhar, mostre a saída. Nunca desative, pule, apague ou enfraqueça um teste, analisador ou verificação para ficar verde.
5. **Não destrua o que não criou.** Antes de apagar, mover ou sobrescrever, leia o alvo e procure referências a ele. Na dúvida, pergunte.
6. **Se errou, diga.** Explique o que aconteceu, o efeito e a correção.

---

## 2. Ciclo obrigatório de cada tarefa

### 2.1 Entender
- Releia o pedido e liste o que precisa ser entregue.
- Rode `git status`. Mudanças que já existiam são do usuário: não as inclua no seu commit, não as descarte.
- Pergunte **antes de editar** só quando a resposta mudar o resultado. Se houver um padrão óbvio, siga-o e informe.

### 2.2 Pesquisar
- Leia o código envolvido e quem o usa (busque as referências), os testes dele e o guia em `docs/` (tabela na seção 6).
- Para API, biblioteca ou ferramenta externa, consulte a **documentação oficial da versão usada aqui** (versões em `global.json`, `Directory.Packages.props` e `.csproj`). Fontes: learn.microsoft.com, docs.avaloniaui.net, docs.firegiant.com/wix, docs.chocolatey.org, repositório oficial do projeto.
- Blog, fórum e memória do modelo são pista, não prova. Cite a fonte quando ela decidir a solução.
- Ao corrigir bug, **reproduza primeiro** e identifique a causa raiz. Não remende o sintoma.

### 2.3 Planejar
- Apresente um plano curto: blocos em ordem, arquivos de cada um, como cada um será validado e os riscos.
- Siga o plano sem esperar aprovação, **exceto** se ele apagar dados, mudar contrato público, adicionar dependência, sair do pedido ou se o usuário pediu para aprovar antes.
- Se o plano mudar no meio, avise o que mudou e por quê.

### 2.4 Testar antes
Antes da primeira edição, registre a linha de base:

```powershell
dotnet test WinProvision.Next.slnx
pwsh -File scripts/ci/Check-Repository.ps1
```

Anote totais de aprovados, falhas e ignorados. Falha que já existia é informada ao usuário agora, não depois.

### 2.5 Implementar em blocos
Siga a seção 3.

### 2.6 Testar depois
- Rode os mesmos dois comandos e compare com a linha de base: **zero falhas novas**, nenhum teste sumido sem explicação.
- Comportamento novo ou bug corrigido ganha teste que falharia sem a sua mudança.
- Teste verde não basta para o que o usuário vê: execute a CLI ou abra a interface e confira o resultado.
- Se mudou NativeAOT, interop, serialização, dependências, caminhos de projeto, empacotamento ou `Tools/`, publique e verifique a saída:

```powershell
dotnet publish src/Apps/WinProvision.Gui/WinProvision.Gui.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained -o artifacts/publish/win-x64
pwsh -File scripts/ci/Measure-Footprint.ps1 -Exe artifacts/publish/win-x64/winprovision.exe
```

  A publicação pode passar e ainda assim sair incompleta: confira que `winprovision.exe`, `WinProvision.Gui.exe`, `Tools/`, `Assets/Icons/` e `Languages/` estão na pasta.
- Instalação, desinstalação, provisionamento e ajustes do sistema **não** são testados na máquina do usuário sem autorização. Use o Windows Sandbox (`installer/README.md`) e diga o que ficou sem teste.

### 2.7 Entregar
Relate, nesta ordem: o que foi feito, os commits (hash e título), o resultado dos testes antes e depois, o que não foi verificado e o que depende do usuário. Sem elogios a si mesmo e sem texto de enchimento.

---

## 3. Blocos e commits

Um **bloco** é a menor mudança que faz sentido sozinha, compila, passa nos testes e pode ser revertida sem quebrar o resto.

Para cada bloco, nesta ordem:

1. Implementar código **e** testes.
2. Atualizar a documentação afetada (seção 6).
3. Validar (`dotnet test` e `Check-Repository.ps1`).
4. Revisar `git status` e `git diff`, linha por linha.
5. Fazer **um commit**. Só então começar o próximo bloco.

Numeração: continue a sequência do histórico. O próximo número é o maior já usado mais um:

```powershell
(git log --all --format=%s | Select-String -Pattern '^\[BLOCO-(\d+)\]' | ForEach-Object { [int]$_.Matches[0].Groups[1].Value } | Measure-Object -Maximum).Maximum + 1
```

Formato da mensagem:

```text
[BLOCO-NNN] Área: o que mudou, em uma linha

Por que a mudança foi necessária, se não for óbvio.
Testes: <aprovados>/<total>, Check-Repository OK.
```

Regras de Git:
- Nunca commite direto na `main`; crie uma branch.
- Adicione arquivos pelo nome. Nada de `bin/`, `obj/`, `artifacts/`, logs, temporários ou segredos.
- Não faça push, pull request, merge, tag ou release sem o usuário pedir.
- Nunca use `push --force`, `reset --hard`, `rebase` em branch publicada ou `--no-verify` sem pedido explícito.

---

## 4. O projeto

**WinProvision Store**: gerenciador de pacotes e provisionamento para Windows 10 (1809+) e 11, `x64` e `ARM64`. Reúne WinGet, Microsoft Store, Chocolatey, PowerShell 5.1 e 7, Installer Packages e o catálogo próprio, com interface gráfica e CLI. Licença MIT. Repositório **público**.

Tecnologia: .NET 10, C# 14, NativeAOT, Avalonia 12, CommunityToolkit.Mvvm, xUnit, WiX 5. Solução: `WinProvision.Next.slnx`.

A versão `2.0.0` substitui a `1.0.18` e **ainda não foi publicada**: até o usuário decidir o contrário, só pré-releases. Não a descreva como lançada.

### 4.1 Estrutura

| Caminho | Conteúdo |
| --- | --- |
| `src/Foundation/` | `Contracts` (interfaces, DTOs, `OperationResult`), `Core` (processos, downloads, registro, locks, elevação), `Engine.Base` (base dos motores), `Orchestration` (fila e coordenação) |
| `src/Providers/` | Um motor por pasta, dividido em `Interop`, `Bootstrap`, `Catalog`, `Inventory`, `Installer` e `Orchestrator` (há variações por motor) |
| `src/Platform/` | Serviços independentes: configurações, logs, idiomas, agendador, auto-update, GitHub, nuvem, ícones, notificações etc. |
| `src/Extensions/` | Provisionamento, LAN, pacotes offline, Windows Update, drivers, repositórios Git, Agent Skills |
| `src/Apps/` | `WinProvision.Cli` (`winprovision.exe`), `WinProvision.Gui` (interface), `WinProvision.Composition` (liga provedores e serviços à interface) |
| `src/Languages/` | `pt-BR/` e `en/` (`strings.json`, `unattend.json`) |
| `src/Vendor/` | Código de terceiros; preserve os avisos de licença |
| `tests/` | 10 suítes: arquitetura, núcleo, motores, provedores, plataforma, CLI, GUI, perfil, unattend e instalador |
| `Tools/` | Binários externos, cada um com licença e `tool.json` com SHA-256 |
| `installer/` | MSI (WiX 5) e testes em Windows Sandbox |
| `site/` | Site estático oficial (HTML, CSS e JS), publicado no Cloudflare Pages por `scripts/release/Deploy-Site.ps1`, somente a pedido do usuário |
| `scripts/` | `ci/`, `dev/` e `release/` |
| `docs/` | Guias de uso em `docs/uso/` e guias técnicos em `docs/desenvolvimento/` |
| `.github/` | Workflows, contribuição, segurança e conduta |
| `samples/` | Perfil de exemplo |

Versões de pacotes ficam só em `Directory.Packages.props`; propriedades comuns em `Directory.Build.props`.

### 4.2 Fronteiras (os testes de arquitetura reprovam violações)

- `Contracts` não referencia nenhum projeto. `Core` referencia só `Contracts`. `Engine.Base` referencia só `Contracts` e `Core`.
- Submódulo de um motor não referencia outro submódulo de negócio nem outro motor. Quem coordena é o `<Motor>.Orchestrator`.
- `Orchestration` referencia apenas as camadas base e os orquestradores.
- `Platform.*` e `Extensions.*` referenciam só `Contracts` e `Core`.
- O domínio de provisionamento não referencia provedores de pacotes.
- A GUI não referencia `src/Providers/*`; a ligação é feita em `Composition`. A CLI nunca referencia a GUI.

- Os submódulos se comunicam por `OperationResult<T>`, `OperationProgress` e `OperationErrorCode`.
- Utilitários comuns (processos, downloads, registro, locks MSI, elevação, hashing e logs) ficam em `Core` ou `Engine.Base` e são consumidos por interface.

Se a sua mudança "precisa" quebrar uma fronteira, o desenho está errado: coloque o contrato em `Contracts`.

---

## 5. Regras de código

- **NativeAOT:** sem reflexão dinâmica. JSON sempre com `JsonSerializerContext` gerado. Bibliotecas mantêm `<IsAotCompatible>true</IsAotCompatible>`. Não silencie avisos de trim/AOT.
- **Elevação:** só por `IElevationService`. Nada de `runas`, `gsudo` ou `sudo` avulsos.
- **Processos externos:** use `ProcessRunner`, lendo a saída em streaming. Argumentos em lista, nunca concatenados a partir de entrada do usuário.
- **Desempenho:** sem serviço ou processo residente novo; respeite [docs/desenvolvimento/desempenho-e-recursos.md](docs/desenvolvimento/desempenho-e-recursos.md).
- **Texto na interface:** toda string em `pt-BR` e `en`, sem chave faltando.
- **Segurança:** sem segredos no código ou em log (`LogSanitizer`); credenciais com DPAPI.
- **`Tools/`:** todo binário tem a licença integral, `tool.json` e o SHA-256 fixado em `src/Foundation/WinProvision.Core/Tools/ToolPins.cs`. Trocar um binário exige atualizar os três e [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Ferramenta copyleft fica isolada, sem modificação e invocada só fora do processo.
- **Código de terceiros:** mantenha cabeçalhos de copyright e registre a atribuição.
- **Estilo:** siga o do arquivo vizinho. Comentário explica o porquê, não repete o código.

**Não altere sem pedido explícito**, porque quebra instalações ou scripts existentes: `UpgradeCode` do MSI, textos de entropia do DPAPI, nomes das tarefas agendadas, protocolo `winprovision://`, formato dos perfis, saída JSON e códigos de saída da CLI.

---

## 6. Documentação

Mudou comportamento, comando, opção, estrutura ou dependência? A documentação muda **no mesmo bloco**.

| Assunto | Guia |
| --- | --- |
| Índice | [docs/README.md](docs/README.md) |
| Camadas e contratos | [docs/desenvolvimento/arquitetura.md](docs/desenvolvimento/arquitetura.md) |
| CPU, RAM e disco | [docs/desenvolvimento/desempenho-e-recursos.md](docs/desenvolvimento/desempenho-e-recursos.md) |
| Motores e `Tools/` | [docs/desenvolvimento/pacotes/motores-e-tools.md](docs/desenvolvimento/pacotes/motores-e-tools.md) |
| CLI | [docs/uso/cli/referencia-cli.md](docs/uso/cli/referencia-cli.md) e o texto de ajuda em `CliHelp.cs` |
| Interface | [docs/uso/primeiros-passos/interface-e-navegacao.md](docs/uso/primeiros-passos/interface-e-navegacao.md) e [docs/uso/primeiros-passos/configuracoes.md](docs/uso/primeiros-passos/configuracoes.md) |
| Provisionamento e unattend | [docs/uso/provisionamento/perfis-de-provisionamento.md](docs/uso/provisionamento/perfis-de-provisionamento.md), [docs/uso/provisionamento/instalacao-automatizada-windows.md](docs/uso/provisionamento/instalacao-automatizada-windows.md), [docs/desenvolvimento/provisionamento/perfis-e-fases.md](docs/desenvolvimento/provisionamento/perfis-e-fases.md) e [docs/desenvolvimento/provisionamento/unattend-e-midia.md](docs/desenvolvimento/provisionamento/unattend-e-midia.md) |
| Office | [docs/uso/provisionamento/microsoft-office.md](docs/uso/provisionamento/microsoft-office.md) e [docs/desenvolvimento/office/odt-e-remocao.md](docs/desenvolvimento/office/odt-e-remocao.md) |
| Plataforma e extensões | [docs/desenvolvimento/plataforma/](docs/desenvolvimento/plataforma/), [docs/desenvolvimento/extensoes/](docs/desenvolvimento/extensoes/), [docs/uso/manutencao/](docs/uso/manutencao/) e [docs/uso/extensoes/](docs/uso/extensoes/) |
| Installer Packages e offline | [docs/uso/pacotes/gerenciadores-e-fontes.md](docs/uso/pacotes/gerenciadores-e-fontes.md), [docs/uso/pacotes/pacotes-offline.md](docs/uso/pacotes/pacotes-offline.md), [docs/desenvolvimento/pacotes/installer-packages.md](docs/desenvolvimento/pacotes/installer-packages.md) e [docs/desenvolvimento/pacotes/pacotes-offline.md](docs/desenvolvimento/pacotes/pacotes-offline.md) |
| Build e release | [docs/desenvolvimento/compilacao-e-distribuicao.md](docs/desenvolvimento/compilacao-e-distribuicao.md) |

Também: mudança visível ao usuário entra em [CHANGELOG.md](CHANGELOG.md); recurso ou requisito principal, em [README.md](README.md).

Regras de escrita:
- Descreva **como o produto é hoje**, conferido no código. Sem documentos de transição, diário de desenvolvimento, pendências, planos de blocos ou relatórios de teste no repositório.
- Sem caminhos da máquina do usuário, nomes de pessoas em dados de exemplo (use `Fulano`), e-mails ou outros dados pessoais. O repositório é público.
- Não crie arquivo de documentação novo se o assunto cabe em um guia existente.
- Ao remover ou renomear um arquivo, procure o nome antigo em **todo** o repositório, inclusive comentários de código, testes, scripts e workflows, e corrija cada referência.
- Plano e anotações de trabalho ficam na conversa ou nos artefatos do agente, não no repositório.

---

## 7. Lista de conferência antes de dizer que terminou

- [ ] Tudo o que o usuário pediu foi feito; o que ficou de fora está dito.
- [ ] `dotnet test` e `Check-Repository.ps1` executados depois da última edição, sem falhas novas.
- [ ] Comportamento conferido na prática, ou declarado como não conferido.
- [ ] Documentação e traduções atualizadas; links funcionando.
- [ ] Um commit por bloco, sem arquivos alheios; `git status` explicado.
- [ ] Nenhum segredo, dado pessoal, artefato ou arquivo temporário no commit.
- [ ] Relatório curto, com números reais.
