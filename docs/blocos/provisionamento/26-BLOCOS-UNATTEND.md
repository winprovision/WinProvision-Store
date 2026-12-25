# Blocos — Gerador de Arquivo de Resposta (`autounattend.xml`) Zero-Touch

Referências obrigatórias:
- **Referência visual (aprovada):** `C:\Users\Gabriel\Documents\Imagens\Schneegans\` (`01` a `06`).
- **Referência técnica (MIT License, C#):** `C:\Users\Gabriel\Documents\GitHub\unattend-generator\` (`Main.cs`, `modifier/`, `resource/`, `Validation.cs`).
- **Documentação oficial da Microsoft:** Windows Unattend Reference (`windowsPE`, `specialize`, `oobeSystem`), Windows Setup (`LabConfig`, `BypassNRO`), DiskPart / UEFI GPT & MBR, `DISM` e `FirstLogonCommands`.

Objetivo: criar um gerador modular, testado e confiável de `autounattend.xml` (com suporte opcional a `notautounattend.xml` e `unattend.iso`) integrado ao fluxo **zero-touch** do WinProvision.Next (WinPE → OOBE → `FirstLogon` → WinProvision).

Regras gerais:
- Seguir integralmente `CLAUDE.md` (compatibilidade **NativeAOT**, JSON source-generated, zero reflection dinâmica, i18n via chaves de localização, isolamento modular).
- **Não** expor nomes internos de backend na UI (sem badge `Schneegans Core`).
- O repositório `unattend-generator` é **MIT License**: manter aviso de atribuição/licença caso trechos ou tabelas sejam reaproveitados/adaptados.
- **Prioridade máxima: confiabilidade do XML.** Como testar em VM é demorado, **toda** geração de XML deve ser coberta por testes unitários rigorosos (estrutura, namespaces, atributos, escaping e regras da Microsoft).
- Commit individual por bloco no formato `[BLOCO-XX]` após `dotnet test WinProvision.Next.slnx`.

---

## [BLOCO-254] Módulo `Provisioning.Unattend` — Modelo declarativo, catálogo e presets

**Escopo:**
- Novo projeto: `src/Extensions/Provisioning/Provisioning.Unattend/` (adicionado à `WinProvision.Next.slnx`, com `<IsAotCompatible>true</IsAotCompatible>`)
- Modelos imutáveis/declarativos:
  - `UnattendPlan.cs` (agregando seções: `General`, `DiskAndPe`, `AccountsAndNetwork`, `Appearance`, `System`, `AppsAndScripts`, `OutputOptions`)
  - `UnattendPresets.cs` (*Padrão*, *Limpo / Privacidade*, *Corporativo / TI*, *VM / Testes*)
  - `UnattendCatalogs.cs` (idiomas/teclados/fusos comuns, edições Windows com chaves genéricas KMS/GVLK opcionais, catálogo de bloatware baseado em `unattend-generator/resource/`)
  - `UnattendValidationResult.cs` (lista de erros bloqueantes e avisos não bloqueantes)

**Requisitos:**
1. Inspecionar `C:\Users\Gabriel\Documents\GitHub\unattend-generator\Main.cs` e `modifier/` antes de modelar, garantindo paridade conceitual sem acoplamento desnecessário.
2. Zero dependência de Avalonia/GUI e zero dependência de `WinProvision.Cli`.
3. Todas as opções com padrões seguros (ex.: arquitetura `amd64`, GPT/UEFI, `Windows RE` dedicada, `BypassNRO` / requisitos Win11 configuráveis, **senhas nunca logadas**).

---

## [BLOCO-255] Motor gerador de `autounattend.xml` e validação rigorosa (spec Microsoft)

**Escopo:**
- `UnattendXmlBuilder.cs`
- `UnattendPasswordEncoder.cs`
- `UnattendWinPeScriptBuilder.cs`
- `UnattendFirstLogonBuilder.cs` (integração zero-touch com WinProvision)
- `UnattendValidator.cs`

**Requisitos críticos (documentação Microsoft + Schneegans):**
1. **Ordem e namespaces oficiais:**
   - Raiz `<unattend xmlns="urn:schemas-microsoft-com:unattend">` com `xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State"`.
   - Passes na ordem esperada: `windowsPE`, `specialize`, `oobeSystem` (com `processorArchitecture` correto: `amd64`, `x86` ou `arm64`).
   - Serialização em **UTF-8** com escaping XML válido (usar `System.Xml.Linq` ou `XmlWriter`, nunca concatenação de string).
2. **Codificação de senhas (`PlainText=false`):**
   - Conforme documentação da Microsoft, ao usar Base64 em `<Password>` / `<AdministratorPassword>`, o texto deve ser concatenado com o sufixo exato (`"Password"` / `"AdministratorPassword"`) antes de codificar em **UTF-16LE (Unicode)** → Base64.
   - Validar isso explicitamente em teste unitário contra exemplos oficiais.
3. **WinPE & Disco (evitar falhas de `windowsPE`):**
   - Modo **Interativo** (não força particionamento), **Script automático (`.cmd`)** (gerado no estilo Schneegans: `diskpart` + `DISM` + `bcdboot`, com flags `Exigir disco sem partições`, `Somente SATA/NVMe/SCSI`, `Somente disco fixo`, `Compact OS`, `Pausar antes de particionar/reiniciar`) e **Script `.cmd` próprio**.
   - **GPT (UEFI):** ordem segura `EFI (FAT32)` → `MSR` → `Windows (NTFS)` → `Recovery (WinRE, opcional)`.
   - **MBR (Legacy/BIOS):** `System Reserved` → `Windows`.
   - Suporte a `LabConfig` (`BypassTPMCheck`, `BypassSecureBootCheck`, `BypassRAMCheck`) e `BypassNRO` quando ativados.
4. **Scripts por estágio e integração WinProvision:**
   - Estágios: `System`, `DefaultUser`, `FirstLogon`, `UserOnce` (PowerShell `.ps1` ou `.cmd`).
   - `UnattendFirstLogonBuilder`: gera o snippet de `FirstLogon` que localiza e executa o bootstrap/orquestrador do WinProvision com log persistente e `ExecutionPolicy Bypass -Scope Process`.
5. **Validador (`UnattendValidator`):**
   - Detecta erros antes da exportação (ex.: conta local sem nome, nome de computador inválido > 15 chars ou com caracteres proibidos, índice de disco negativo, script vazio onde obrigatório, conflito GPT/MBR).

---

## [BLOCO-256] Importação de XML, exportação `unattend.iso` e suíte de testes

**Escopo:**
- `UnattendXmlImporter.cs` (parse seguro de `autounattend.xml` com `DtdProcessing.Prohibit` / `XmlResolver = null` contra XXE)
- `UnattendIsoWriter.cs` (geração opcional de ISO contendo `autounattend.xml` ou `notautounattend.xml`, usando biblioteca leve compatível com AOT ou implementação isolada/documentada caso dependa de ferramenta externa)
- Novo projeto de testes: `tests/Provisioning.Unattend.Tests/` (ou dentro do projeto de testes apropriado da solução)

**Requisitos de teste (obrigatórios):**
1. **Golden / snapshot tests** do XML gerado para cada preset (*Padrão*, *Limpo*, *VM/Testes*) e para `amd64` / `x86` / `arm64`.
2. **Testes de validade XML** (re-parse limpo com `XDocument.Parse`, namespaces corretos, ausência de caracteres inválidos).
3. **Testes de senha Base64** (UTF-16LE + sufixo oficial da Microsoft).
4. **Testes de DiskPart/WinPE** (GPT com/sem WinRE, MBR, modo compacto, flags de segurança).
5. **Testes do `UnattendValidator`** (rejeita nome de PC > 15 chars, disco inválido, conta vazia, etc.).
6. **Testes do `FirstLogon` WinProvision** e escaping de aspas/caracteres especiais em scripts.

---

## [BLOCO-257] Comandos na CLI (`WinProvision.Cli`)

**Escopo:**
- `src/WinProvision.Cli/Commands/UnattendCommands.cs`
- Registro em `CliComposition.cs` / roteamento da CLI

**Comandos:**
- `unattend presets` — lista predefinições disponíveis (suporta `--json`).
- `unattend generate --preset <nome> --out <caminho>` — gera `autounattend.xml` (ou `notautounattend.xml` com `--not-autounattend`).
- `unattend validate <arquivo.xml>` — valida um arquivo existente com saída clara (suporta `--json`).

---

## [BLOCO-258] GUI — Shell da página, Resumo, Prévia e abas 1 a 3

**Escopo:**
- `src/WinProvision.Gui/Features/Unattend/` (`UnattendPageView.axaml`/`.cs`, `UnattendViewModel.cs`, views por aba e modal de prévia XML)
- Navegação no menu lateral da GUI
- Chaves de localização (pt-BR e demais idiomas do projeto)

**Requisitos (referência: `01`, `02`, `03`):**
1. **Cabeçalho:** botão voltar, título `Arquivo de resposta (autounattend.xml)` (**sem** badge `Schneegans Core`) e botões `Importar XML` e `Prévia XML`.
2. **Barra de abas:** `1. Geral`, `2. Disco e PE`, `3. Contas e Rede`, `4. Aparência`, `5. Sistema`, `6. Apps e Scripts` + seletor `Predefinição` à direita.
3. **Painel direito fixo "Resumo do arquivo"** (idêntico em todas as abas): badge `XML válido` / erros, resumo dinâmico, checkbox `Usar nome notautounattend.xml` (que altera o botão azul entre `Baixar autounattend.xml` e `Baixar notautounattend.xml`) e botão `Gerar unattend.iso`.
4. **Aba 1. Geral:** idioma, teclado, fuso, arquitetura (`64 bits (x64)` / `32 bits` / `ARM64`), edição do Windows, nome do computador, chave opcional e toggles de Setup (ignorar requisitos Win11, sem internet, ocultar janelas PS, `$OEM$`).
5. **Aba 2. Disco e PE:** modo Windows PE (`Interativo`, `Script automático (.cmd)`, `Script .cmd próprio`), opções Compact/8.3/pausas, layout de disco (`Automático`, `GPT (UEFI)`, `MBR`), índice, EFI, WinRE, filtros de segurança e paginação.
6. **Aba 3. Contas e Rede:** lista/modal de contas locais (exemplo genérico `Admin`, nunca nome fixo de usuário), conta Microsoft/interativa, ofuscar senhas Base64, expiração/bloqueio; Wi-Fi (placeholder `Nome da rede Wi-Fi`); drivers de VM e isolamento de núcleo.

---

## [BLOCO-259] GUI — Abas 4 a 6 e botão "Inserir WinProvision"

**Escopo:**
- Views das abas `4. Aparência`, `5. Sistema`, `6. Apps e Scripts` em `src/WinProvision.Gui/Features/Unattend/`
- Chaves de localização

**Requisitos (referência: `04`, `05`, `06`):**
1. **Aba 4. Aparência:** Explorador de Arquivos (arquivos ocultos, extensões, Este Computador, menu clássico, Finalizar tarefa), Menu Iniciar/Barra de tarefas (busca, ícones, fixados, widgets, alinhamento, Bing) e Personalização (tema, efeitos visuais, ícones).
2. **Aba 5. Sistema:** Privacidade expressa (`Desativar todas`, `Ativar todas`, `Escolher no Setup`), Ajustes do sistema com filtro (`Todos`, `Segurança`, `Update e Edge`, `Desempenho`) e Teclado/Acessibilidade (Lock Keys e Sticky Keys).
3. **Aba 6. Apps e Scripts:**
   - Grade filtrável de bloatware com botões `Recomendados` e `Limpar`.
   - Editor de scripts por estágio (`System`, `DefaultUser`, `FirstLogon`, `UserOnce`) com seletor de tipo (`PowerShell (.ps1)` / `.cmd`) e botão **`Inserir WinProvision`** que preenche o comando de pós-instalação zero-touch no estágio `FirstLogon`.
   - Toggle `Reiniciar Explorador de Arquivos após scripts`.
   - Seção **Avançado** (política AppLocker e componentes XML extras).

---

## [BLOCO-260] Validação final e acabamento

**Requisitos:**
1. Confirmar ausência de `Schneegans Core`, `Gabriel`, `Escritorio_5G` ou caminhos fixos de usuário na UI/código.
2. Rodar `dotnet test WinProvision.Next.slnx --no-restore --verbosity minimal` (com `WinProvision.Gui` fechado) e garantir 100% de aprovação.
3. Revisar compatibilidade NativeAOT do módulo `Provisioning.Unattend` e `WinProvision.Cli`.
4. Confirmar que todos os commits `[BLOCO-254]` a `[BLOCO-260]` estão limpos e registrados.
