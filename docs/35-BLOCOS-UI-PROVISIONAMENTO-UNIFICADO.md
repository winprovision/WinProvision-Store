# BLOCOS 310–315 — Interface Unificada de Provisionamento (`autounattend.xml` + Perfil v2)

> **Referência visual aprovada (6 telas):** `C:\Users\Gabriel\Documents\Imagens\Provisionamento\`
> - `01-provisionamento-inicio.jpg` — Etapa 1: Início
> - `02-provisionamento-instalacao.jpg` — Etapa 2: Instalação (`autounattend.xml`)
> - `03-provisionamento-personalizacao.jpg` — Etapa 3: Personalização (Canvas ao vivo)
> - `04-provisionamento-sistema.jpg` — Etapa 4: Sistema (Geral e Avançado)
> - `05-provisionamento-software.jpg` — Etapa 5: Software (Aplicativos e Microsoft Office)
> - `06-provisionamento-gerar-e-aplicar.jpg` — Etapa 6: Gerar e Aplicar (Finalização e Histórico)
>
> **Regra arquitetural:** os backends **permanecem separados e intactos** (`Provisioning.Profile` v2, `Provisioning.Unattend` e `Platform.CloudSync`). Unificamos **apenas a experiência na GUI** em uma única jornada de 6 etapas, estilo *Microsoft Dev Home / Windows 11 Settings*.

## Regras obrigatórias

- **Zero Gist na UI de Provisionamento:** remover *"1. Perfis e Gist"*, *"Vincular Gist"*, *"URL do Gist"*, *"Criar Gist"*, *"Exportar JSON / Gist"* e avisos sobre Gist. (Não remover o módulo de backup Gist do backend se usado em Configurações/Conta.)
- **Zero jargão interno:** não exibir nomes de bibliotecas, chaves de registro, tokens ou URLs internas na UI.
- **NativeAOT e fronteiras:** manter `<IsAotCompatible>true</IsAotCompatible>`, zero reflexão dinâmica e `WinProvision.Architecture.Tests` verde.
- **Localização:** todas as novas strings em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json`.
- **Sync automático:** toda edição no perfil continua chamando `Edited()` -> `Persist()` -> `CloudSyncService.NotifyChanged()`.
- **Git:** um commit por bloco no formato `[BLOCO-XX]` após validar os testes.

---

## BLOCO-310 — Shell unificado, cabeçalho compacto e stepper de 6 etapas

**Objetivo:** substituir as abas antigas e unificar a navegação de `Provisionamento` + `Arquivo de resposta` no cabeçalho e rodapé do fluxo.

- Cabeçalho fixo compacto:
  - Título **Provisionamento** + `ComboBox` seletor do perfil ativo.
  - Badge discreto de nuvem ligado ao `CloudSyncService`: `● Sincronizado` / `Sincronizando…` / `Aguardando conexão` / `Erro ao sincronizar` (sem mencionar Gist).
- Stepper horizontal estilo WinUI 3 (linha azul sutil na etapa ativa e check nas anteriores):
  `1. Início` → `2. Instalação` → `3. Personalização` → `4. Sistema` → `5. Software` → `6. Gerar e Aplicar`
- Rodapé fixo de navegação: `← Voltar` à esquerda e `Próximo: <Etapa> →` (botão primário azul) à direita (escondendo *Voltar* na etapa 1 e *Próximo* na etapa 6).
- Unificar a entrada de navegação lateral: `Provisionamento` passa a ser o ponto único (remover ou redirecionar a entrada separada de *Arquivo de resposta*, mantendo o código/ViewModel do `Unattend` reutilizável e modular).
- Remover todos os controles e textos de Gist da área de Provisionamento.
- **Commit:** `[BLOCO-310] Shell unificado de Provisionamento com stepper de 6 etapas sem Gist`.

---

## BLOCO-311 — Etapa 1 (`Início`) e Etapa 2 (`Instalação` / `autounattend.xml`)

**Objetivo:** implementar fielmente `01-provisionamento-inicio.jpg` e `02-provisionamento-instalacao.jpg`.

- **Etapa 1 — Início:**
  - Faixa discreta de ciclo: `ISO oficial → autounattend.xml → FirstLogon → Perfil aplicado`.
  - Coluna esquerda: cabeçalho *Perfis de provisionamento* com botões `+ Novo perfil` e `Importar JSON`, e lista de cards com tag *Padrão*, borda azul no selecionado, mini-chips (ex.: *Tema escuro*, *N apps*, *Office*, *Papel de parede*) e botão `Selecionar` / `✓ Selecionado`.
  - Coluna direita:
    - Card **Sincronização automática** (status real do `CloudSyncService`, subtítulo *"Perfis, wallpapers e Office salvos na sua nuvem privada"* e botão `Sincronizar agora`).
    - Card compacto **Resumo do perfil** (Personalização, Sistema, Aplicativos + Office).
- **Etapa 2 — Instalação (`autounattend.xml`):**
  - Subtítulo: *"Configurações aplicadas antes do primeiro login (autounattend.xml)"*.
  - Grade 2×2 limpa sobre o `UnattendPlan` existente:
    1. **Idioma e região** (Idioma, Teclado, Fuso horário).
    2. **Disco e instalação** (Modo de particionamento: *Perguntar* / *Automático*, *Pular requisitos do Windows 11*, *Pular telas do OOBE*).
    3. **Conta local e Rede** (Nome da conta local, *Logon automático inicial*, Rede).
    4. **Limpeza inicial** (*Remover aplicativos recomendados (bloatware)*, *Desativar Widgets na instalação*).
  - **Expansor discreto** *"Opções avançadas do autounattend.xml"* preservando acesso aos recursos já existentes do `Provisioning.Unattend` (presets `Padrão`/`Limpo`/`Corporativo`/`VM`, guest tools de VM, scripts extras e configurações detalhadas de conta/disco) sem poluir os 4 cards principais.
- **Commit:** `[BLOCO-311] Etapas Início e Instalação no Provisionamento unificado`.

---

## BLOCO-312 — Etapa 3 (`Personalização` com Canvas ao vivo)

**Objetivo:** implementar fielmente `03-provisionamento-personalizacao.jpg`.

- Grid equilibrado de 2 colunas:
  - **Coluna esquerda:**
    - Card **Tema**: seletor segmentado *Claro / Escuro / Sistema*, paleta circular de *Cor de destaque* e toggle *Transparência*.
    - Card **Papel de parede**: galeria horizontal compacta com miniaturas OEM do R2 (borda azul + check no selecionado), botão `Escolher imagem`, dropdown *Ajuste* (*Preencher*, *Ajustar*, *Estender*, *Lado a lado*, *Centralizar*, *Span*) e toggle *Bloquear alteração*.
    - Card **Barra de tarefas**: dropdown *Alinhamento* (*Esquerda* / *Centro*), dropdown *Pesquisa* (*Ocultar* / *Ícone* / *Caixa* / *Ícone e rótulo*), toggles *Visão de Tarefas*, *Widgets*, *Segundos no relógio* e *Ocultar automaticamente*.
  - **Coluna direita (destaque alinhado):** card **Prévia da área de trabalho** com o `DesktopPreviewCanvas` refletindo todas as escolhas ao vivo (wallpaper, tema, cor de destaque e barra de tarefas).
- **Commit:** `[BLOCO-312] Etapa Personalização com galeria OEM e Canvas ao vivo`.

---

## BLOCO-313 — Etapa 4 (`Sistema`: Geral e Recursos avançados)

**Objetivo:** implementar fielmente `04-provisionamento-sistema.jpg` ligado ao schema v2 (`system.explorer`, `system.power`, `system.dns`, `system.longPaths`, `system.powerShellExecutionPolicy`, `system.terminal`, `system.environmentVariables`, `system.fileAssociations`, `system.networkDrives`).

- Linha superior em 2 colunas:
  - Card **Explorador e Energia**: toggles *Mostrar extensões de arquivo*, *Mostrar arquivos ocultos* (mantendo `ShowSuperHidden = 0`), *Abrir em Este Computador* e dropdown *Plano de energia*.
  - Card **Rede e Sistema**: dropdown *DNS padrão* (exibindo campos Primário/Secundário apenas em *Personalizado*), toggle *Ativar caminhos longos* e toggle *Permitir scripts PowerShell (RemoteSigned)*.
- Card inferior **Recursos avançados** com 4 linhas expansíveis limpas (`Expander` estilo Windows 11 Settings), mostrando resumo discreto à direita:
  - *Perfil do Windows Terminal* (ex.: `PowerShell, Cascadia Code`)
  - *Variáveis de ambiente personalizadas* (ex.: `2 variáveis`)
  - *Associações de arquivo padrão* (ex.: `Configurado` / `Não configurado`)
  - *Mapeamento de unidades de rede* (ex.: `1 unidade`)
- **Commit:** `[BLOCO-313] Etapa Sistema com cards limpos e Recursos avançados expansíveis`.

---

## BLOCO-314 — Etapa 5 (`Software` + `Office`) e Etapa 6 (`Gerar e Aplicar`)

**Objetivo:** implementar fielmente `05-provisionamento-software.jpg` e `06-provisionamento-gerar-e-aplicar.jpg`.

- **Etapa 5 — Software:**
  - Card **Aplicativos**: campo de busca + botões `+ Adicionar aplicativo` e `Importar coleção`; lista limpa com ícone, nome, chip discreto do provedor (*WinGet* / *Chocolatey* / *Store*) e toggle liga/desliga.
  - Card **Microsoft Office** (ligado à seção **`software.office`** do schema v2):
    - Toggle *Incluir instalação do Office no provisionamento*.
    - Seletor segmentado (uma fonte por vez): `Usar configuração salva (configuration.xml)` | `Configurar aqui`.
    - Modo `configuration.xml`: seletor/status do arquivo referenciado (com SHA-256).
    - Modo `Configurar aqui`: dropdowns *Produto*, *Canal*, *Idioma*, *Arquitetura* e chips selecionáveis dos apps incluídos (Word, Excel, PowerPoint, Outlook, OneNote, Access, Publisher).
- **Etapa 6 — Gerar e Aplicar:**
  - Card **Tudo pronto para provisionar**:
    - Checklist horizontal com ícones verdes: *Instalação (autounattend.xml)*, *Personalização*, *Sistema*, *N aplicativos (+ Office)*, *Nuvem sincronizada* (refletindo estado real).
    - Dois botões principais lado a lado:
      1. Botão azul de destaque: **Aplicar neste PC agora**
      2. Botão secundário forte: **Exportar autounattend.xml** (subtítulo: *"Inclui instalação automática do WinProvision e este perfil"*) — já injeta `UnattendFirstLogonBuilder.InsertWinProvision` sem o usuário precisar "enviar" de outra tela.
    - Ações discretas abaixo: `Gerar ISO (unattend.iso)` (reaproveitando `UnattendIsoWriter`), `Exportar perfil (JSON)` e `Copiar comando FirstLogon`.
  - Card **Histórico recente**: tabela compacta com as últimas execuções (*Data / Hora*, *Perfil*, *Duração*, badge *Concluído* / *Concluído com avisos* / *Falhou* e botão `Ver log`).
- **Commit:** `[BLOCO-314] Etapas Software (com Office v2) e Gerar e Aplicar`.

---

## BLOCO-315 — Strings, testes de ViewModel e validação final

**Objetivo:** fechar a entrega com 0 regressões e 100% de consistência.

- Revisar todas as strings novas em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json` (garantindo ausência de termos `Gist` na página de Provisionamento).
- Atualizar/adicionar testes em `WinProvision.Gui.Tests` cobrindo:
  - navegação entre as 6 etapas do stepper;
  - edição de `software.office` (uma fonte por vez: `configurationFile` vs declarativo);
  - exportação unificada de `autounattend.xml` embutindo o `FirstLogon`;
  - badge de status do `CloudSyncService` sem referências a Gist.
- Executar `dotnet test WinProvision.Next.slnx` e confirmar **0 falhas**.
- **Commit:** `[BLOCO-315] Validação final da UI unificada de Provisionamento`.
