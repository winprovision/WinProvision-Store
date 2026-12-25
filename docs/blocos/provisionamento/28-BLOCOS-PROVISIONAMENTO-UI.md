# Blocos — Interface de Provisionamento (`WinProvision.Gui`)

Referência visual (aprovada): `C:\Users\Gabriel\Documents\Imagens\Provisionamento\`
- `01-provisionamento-perfis-gist.jpg`
- `02-provisionamento-aparencia-papel-parede.jpg`
- `03-provisionamento-configuracoes-gerais.jpg`
- `04-provisionamento-aplicativos.jpg`
- `05-provisionamento-historico.jpg`

Backend já implementado: `src/Extensions/Provisioning/Provisioning.Profile/` (`BLOCO-261` a `BLOCO-264`).

Regras gerais:
- Seguir integralmente `CLAUDE.md` (i18n via chaves de localização, compatibilidade NativeAOT, commit por bloco em formato `[BLOCO-XX]` após `dotnet test WinProvision.Next.slnx`).
- **Não** expor `GSudo` ou detalhes internos de backend na UI (usar `Elevação automática`).
- Conectar diretamente no backend `Provisioning.Profile` sem duplicar lógica na ViewModel.

---

## [BLOCO-265] Shell da página "Provisionamento", Resumo e aba 1 (Perfis e Gist)

**Escopo:**
- `src/WinProvision.Gui/Features/Provisioning/` (`ProvisioningPageView.axaml`/`.cs`, `ProvisioningViewModel.cs`, views por aba)
- Navegação no menu lateral da GUI
- Chaves de localização (pt-BR e demais idiomas)

**Requisitos (referência: `01`):**
1. **Cabeçalho:** botão voltar, título `Provisionamento`, seletor do perfil ativo (`Perfil: ...`) e botões `Importar JSON` e `Vincular Gist`.
2. **Barra de abas:** `1. Perfis e Gist`, `2. Aparência e Papel de parede`, `3. Configurações gerais`, `4. Aplicativos`, `5. Histórico`.
3. **Painel direito fixo "Resumo do perfil"** (idêntico em todas as abas):
   - Badge de status (ex.: `Gist sincronizado` / `Local`).
   - Fluxo visual: `WinPE → OOBE → FirstLogon → Gist`.
   - Linhas de resumo dinâmicas (`Papel de parede + Tema`, `Configurações do perfil`, `X pacotes selecionados`, `Elevação automática` — **sem** `GSudo`).
   - Botões: `Copiar comando FirstLogon`, **`Aplicar neste PC`** (chama `ProvisioningRunner`) e `Exportar JSON / Gist`.
4. **Aba 1. Perfis e Gist:**
   - Lista de perfis com botão `+ Novo perfil`, `Editar` / `Selecionar`.
   - Card **Sincronização GitHub Gist e FirstLogon**: URL do Gist, botão `Atualizar Gist`, comando automático de `FirstLogon` (`winprovision apply ...`), `Copiar comando` e `Enviar para autounattend.xml`.

---

## [BLOCO-266] Aba 2 (Aparência e Papel de parede) com Canvas ao vivo

**Escopo:**
- View da aba `2. Aparência e Papel de parede` e componente de Canvas (`DesktopPreviewCanvas.axaml`/`.cs`)

**Requisitos (referência: `02`):**
1. Seletor de modo: **`Único`** | **`Slideshow (múltiplos)`**.
2. Quando em **Slideshow**: miniaturas das imagens, botão `+ Adicionar imagem` (seletor de arquivo local ou ref remota), campo `Intervalo (min)` e toggle `Embaralhar`.
3. Seletor de `Ajuste` (`Preencher`, `Ajustar`, `Esticar`, `Lado a lado`, `Centralizar`, `Estender`).
4. Toggle **`Bloquear mudança do papel de parede`** com subtítulo `Reversível pelo app` (vinculado a `LockChanges` / `WallpaperLockPolicy`).
5. **Canvas de pré-visualização** (monitor simulado):
   - Exibe o wallpaper atual ao vivo com **setas `<` / `>`** e indicador `1 / N` quando houver múltiplos.
   - Simula a **barra de tarefas** e reage imediatamente ao **Tema (Claro / Escuro)** e à **Cor de destaque** selecionados.
6. Card **Tema, cores e barra de tarefas**: toggles `Tema do sistema` (`Escuro`/`Claro`), `Tema dos apps` (`Escuro`/`Claro`), paleta de `Cor de destaque` e `Efeitos de transparência (Mica)`.

---

## [BLOCO-267] Abas 3 (Configurações gerais), 4 (Aplicativos) e 5 (Histórico)

**Escopo:**
- Views das abas 3, 4 e 5 em `src/WinProvision.Gui/Features/Provisioning/`

**Requisitos (referências: `03`, `04`, `05`):**
1. **Aba 3. Configurações gerais:**
   - Nota discreta: *"Ajustes de OOBE, telemetria e menu clássico ficam no autounattend.xml."*
   - Manter apenas os toggles já suportados/planejados no perfil e seção **Recursos avançados** com badge **`Em breve`** (desabilitados, sem prometer função inexistente).
2. **Aba 4. Aplicativos:**
   - Título `Pacotes do perfil` (sem `(WinGet)` fixo), campo de filtro, contador `N selecionados` e botão `+ Adicionar pacote`.
   - Cards com toggle e badge de provedor (**`WinGet`**, **`Chocolatey`**, **`Store`**).
   - Seção **Módulos vinculados** (Office ODT e Scripts pós-instalação — **sem** `(via GSudo)`).
3. **Aba 5. Histórico:**
   - Lista de execuções recentes (lendo de `provisioning.log` / histórico local) com filtros `Todos`, `Concluídos`, `Com alertas` e `Exportar logs`.
   - Painel `Log da execução selecionada` com `Copiar log` e `Reexecutar perfil` (**sem** `+ GSudo`).

---

## [BLOCO-268] Validação final da interface de Provisionamento

**Requisitos:**
1. Confirmar ausência de `GSudo` em toda a UI de `Provisioning`.
2. Verificar que o Canvas reage corretamente à troca de tema claro/escuro, cor de destaque e navegação de slides.
3. Verificar que o botão `Aplicar neste PC` executa o `ProvisioningRunner` com feedback claro e atualiza a aba `5. Histórico`.
4. Rodar `dotnet test WinProvision.Next.slnx --no-restore --verbosity minimal` (com o app fechado) e confirmar commits `[BLOCO-265]` a `[BLOCO-268]`.
