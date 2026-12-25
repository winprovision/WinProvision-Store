# Blocos — Refatoração da UI da Página Office

Referência visual (aprovada): `C:\Users\Gabriel\Documents\Imagens\office\`
- `01-office-tela-principal.jpg`
- `02-office-opcoes-idiomas-versao.jpg`
- `03-office-opcoes-atualizacoes-comportamento.jpg`
- `04-office-opcoes-licenciamento-odt.jpg`
- `05-office-previa-xml.jpg`

Objetivo: reduzir o excesso de informações da página Office em `src/WinProvision.Gui/Features/Office/`, mantendo a tela principal limpa (seleção de apps, configuração essencial e painel "Neste computador") e movendo configurações avançadas e prévia do XML para modais próprios.

Regras gerais:
- Seguir integralmente `CLAUDE.md` (i18n via chaves de localização, compatibilidade NativeAOT, commit por bloco em formato `[BLOCO-XX]` após `dotnet test WinProvision.Next.slnx`).
- **Não** expor detalhes internos de backend na UI (ex.: remover `(GetHelpCmd)` e badges técnicos como `PerpetualVL2024`).
- Os erros de grafia presentes nas imagens geradas pelo Gemini (ex.: *Eilencioso*, *Irspulalo*) devem ser ignorados — usar sempre os textos corretos em pt-BR via recursos de localização.

---

## [BLOCO-250] Tela principal do Office mais limpa e painel "Neste computador"

**Escopo:**
- `src/WinProvision.Gui/Features/Office/OfficePageView.axaml` (e `.axaml.cs`)
- `src/WinProvision.Gui/Features/Office/OfficeViewModel.cs`
- Arquivos de localização (pt-BR / demais idiomas usados pelo projeto)

**Requisitos:**
1. **Cabeçalho:** botão voltar, título `Office`, badge de status do ODT (`ODT pronto` ou status equivalente) e à direita apenas `Prévia XML` e o botão primário `Instalar selecionados (N)`.
   - **Não** duplicar o botão `Opções avançadas` no cabeçalho.
2. **Grade de aplicativos:** cards grandes com ícone, nome e checkbox/seleção (Word, Excel, PowerPoint, OneNote, Outlook, OneDrive), além de botões `Selecionar todos` e `Limpar`.
3. **Produtos adicionais (Opcional):** linha abaixo da grade com `Visio Professional 2024` e `Project Professional 2024` (apenas subtítulo `Opcional`, **sem** badges técnicos como `PerpetualVL2024`).
4. **Card "Configuração da instalação":** apenas o essencial:
   - `Produto`
   - `Canal de atualização`
   - `Arquitetura` (`64 bits (x64)` / `32 bits (x86)`)
   - `Idioma principal`
   - `Nível de exibição`
   - Toggle `Atualizações automáticas`
   - Rodapé: texto `Idiomas adicionais, versão, migração e licenciamento` + **único** botão `Opções avançadas` (abre o modal do `BLOCO-251`).
5. **Painel direito "Neste computador":**
   - Lista dos apps com badge `Instalado` / `Não instalado` e contador (`X de Y instalados`) + botão de atualizar inventário.
   - Seção **Manutenção** no rodapé: checkbox `Limpeza completa` (**sem** `(GetHelpCmd)`) e botão `Remover Office`.
6. Garantir que a lógica existente de `OfficeInventory`, `OfficeInstaller`, `OfficeUninstaller` e `OdtProvisioner` continue intacta e desacoplada da UI.

---

## [BLOCO-251] Modal de "Opções avançadas do Office" em 3 abas

**Escopo:**
- Novo componente/view modal em `src/WinProvision.Gui/Features/Office/` (ex.: `OfficeAdvancedOptionsDialog.axaml` / `.cs` ou reutilizando/refatorando `OfficeOptionsView.axaml`)
- `src/WinProvision.Gui/Features/Office/OfficeViewModel.cs`
- Chaves de localização

**Requisitos:**
1. Modal com título `Opções avançadas do Office`, 3 abas e rodapé com `Restaurar padrões`, `Cancelar` e `Aplicar alterações`.
2. **Aba 1 — Idiomas e versão (`02`):**
   - **Idiomas adicionais:** checkboxes em grade 2 colunas, com **todos os nomes em português** (`Inglês (Estados Unidos)`, `Espanhol`, `Francês`, `Alemão`, `Italiano` — e demais já suportados pelo projeto).
   - **Versão e migração:**
     - **Campo único `Versão`:** deve ser um `ComboBox` **não digitável** (apenas seleção), com padrão **`Última versão`** e opções válidas suportadas pelo projeto (não permitir texto livre para evitar erros de digitação).
     - Toggle `Migrar de 32 para 64 bits`.
3. **Aba 2 — Atualizações e comportamento (`03`):**
   - **Atualizações:** apenas `Caminho das atualizações (opcional)`. (**Remover** qualquer campo duplicado de `Versão alvo`).
   - **Comportamento da instalação:** toggles para `Remover versões antigas (MSI)`, `Fechar aplicativos em execução` e `Fixar ícones na barra de tarefas`.
4. **Aba 3 — Licenciamento e ODT (`04`):**
   - **Licenciamento e ativação:** campo `Chave do produto (opcional)`, toggle `Ativar automaticamente` e toggle `Licenciamento de computador compartilhado`. **Ambos os toggles devem iniciar desligados por padrão.**
   - **Office Deployment Tool (ODT):** status, caminho real dinâmico do `setup.exe` (sem caminho fixo de usuário) e botões `Abrir pasta` e `Atualizar ODT`.
5. Garantir que `Cancelar` descarte alterações não aplicadas e `Aplicar alterações` atualize o `OfficeDeploymentPlan` usado na instalação e na prévia XML.

---

## [BLOCO-252] Modal de Prévia do `configuration.xml` e validação final

**Escopo:**
- Novo modal (ex.: `OfficeXmlPreviewDialog.axaml` / `.cs`) em `src/WinProvision.Gui/Features/Office/`
- `OfficePageView.axaml` / `OfficeViewModel.cs`

**Requisitos:**
1. Aberto pelo botão `Prévia XML` no cabeçalho da tela do Office.
2. Título `Prévia do configuration.xml` com badge de validação (`Válido para ODT`).
3. Área de visualização somente leitura com fonte monoespaçada exibindo o **XML real** gerado pelo `OfficeConfigurationBuilder` (incluindo `PinIconsToTaskbar` explícito conforme `BLOCO-247`).
4. Rodapé com botões `Copiar XML`, `Fechar` e `Exportar XML` (usando o seletor de arquivos do Avalonia).
5. **Verificação final:**
   - Confirmar que não restam referências a `GetHelpCmd`, `PerpetualVL` ou campo duplicado de versão na UI do Office.
   - Rodar `dotnet test WinProvision.Next.slnx --no-restore --verbosity minimal` (garantir que o app não esteja aberto travando DLLs) e corrigir qualquer falha.
   - Commits individuais no formato `[BLOCO-250]`, `[BLOCO-251]` e `[BLOCO-252]`.
