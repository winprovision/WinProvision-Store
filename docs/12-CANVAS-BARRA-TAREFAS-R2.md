# 12 — Canvas de Pré-visualização: Barra de Tarefas Realista via R2

Objetivo: melhorar o `DesktopPreviewCanvas` (`src/WinProvision.Gui/Features/Provisioning/DesktopPreviewCanvas.axaml` e `.axaml.cs`) para exibir uma barra de tarefas realista do Windows 11 usando os ativos hospedados no **Cloudflare R2** — **sem** incluir esses PNGs no repositório ou no instalador distribuído.

> **Motivação**: manter o binário leve e evitar redistribuição de ativos gráficos de terceiros no código-fonte ou no pacote do app.

---

## 1. Origem dos Ativos (Cloudflare R2)

Base URL:

```text
https://cdn.winprovisionstore.com.br/v3/windows/barra-de-tarefas/
```

Exemplo confirmado:

```text
https://cdn.winprovisionstore.com.br/v3/windows/barra-de-tarefas/sistema/start-dark.png
```

### Mapa completo de ativos (42 PNGs)

| Categoria | Caminho relativo | Uso sugerido no Canvas |
|---|---|---|
| **Sistema** | `sistema/start-dark.png` / `sistema/start-light.png` | Botão Iniciar (dark/light conforme tema da barra) |
| | `sistema/task-view-dark.png` / `sistema/task-view-light.png` | Visão de Tarefas |
| **Aplicativos** | `aplicativos/copilot.png` | Ícone Copilot |
| | `aplicativos/file-explorer.png` | Explorador de Arquivos |
| | `aplicativos/microsoft-edge.png` | Microsoft Edge |
| | `aplicativos/microsoft-store-dark.png` / `aplicativos/microsoft-store-light.png` | Microsoft Store (dark/light) |
| | `aplicativos/microsoft-teams.png` | Microsoft Teams |
| | `aplicativos/outlook.png` | Outlook |
| **Pesquisa — barra** | `pesquisa/barra/search-bar-dark.png` / `search-bar-light.png` | Barra de pesquisa padrão |
| | `pesquisa/barra/search-bar-dark-highlights.png` / `search-bar-light-highlights.png` | Barra de pesquisa com destaques |
| **Pesquisa — ícone** | `pesquisa/icone/search-icon-dark.png` / `search-icon-light.png` | Somente ícone da lupa |
| | `pesquisa/icone/search-icon-dark-selected.png` / `search-icon-light-selected.png` | Ícone selecionado |
| **Pesquisa — pílula** | `pesquisa/pilula-rotulo/search-pill-dark.png` / `search-pill-light.png` | Pílula com rótulo "Pesquisar" |
| | `pesquisa/pilula-rotulo/search-pill-dark-selected.png` / `search-pill-light-selected.png` | Pílula selecionada |
| **Bandeja do sistema** | `bandeja-sistema/chevron-up-dark.png` / `chevron-up-light.png` | Seta de ícones ocultos |
| | `bandeja-sistema/wifi-dark.png` / `wifi-light.png` | Wi-Fi / rede |
| | `bandeja-sistema/volume-dark.png` / `volume-light.png` | Volume / som |
| | `bandeja-sistema/battery-dark.png` / `battery-light.png` | Bateria |
| | `bandeja-sistema/bell-dark.png` / `bell-light.png` | Notificações (sem avisos) |
| | `bandeja-sistema/bell-unread-dark.png` / `bell-unread-light.png` | Notificações (não lidas) |
| **Widgets** | `widgets/weather-sun.png` | Ícone sol (opcional) |
| | `widgets/weather-widget-dark.png` / `widgets/weather-widget-light.png` | Widget de clima à esquerda |
| **Barras completas** | `barras-completas/taskbar-dark-centered.png` / `taskbar-dark-left.png` | Referência visual / fallback rápido (dark) |
| | `barras-completas/taskbar-light-centered.png` / `taskbar-light-left.png` | Referência visual / fallback rápido (light) |

---

## 2. Estratégia Recomendada de Montagem

1. **Composição em camadas (preferencial)**: usar os ícones individuais (`sistema/`, `pesquisa/`, `aplicativos/`, `bandeja-sistema/`, `widgets/`) sobre o fundo da barra (`TaskbarColor` + `TaskbarOpacity`), preservando:
   - troca dinâmica entre **tema claro e escuro**;
   - **opacidade/transparência** da barra;
   - **alinhamento** (centralizado ou à esquerda, se/quando o ViewModel expuser essa opção);
   - **modo de pesquisa** (barra, pílula com rótulo ou ícone).
2. **Cache em disco local (obrigatório)**:
   - Baixar cada PNG sob demanda apenas uma vez e salvar em pasta de cache do app (ex.: `%LocalAppData%\WinProvision\cache\canvas-assets\barra-de-tarefas\...`).
   - Em sessões seguintes, ler direto do cache sem fazer requisição HTTP.
   - Respeitar `HttpClient` compartilhado / timeouts curtos e **nunca bloquear a UI thread**.
3. **Fallback offline gracioso**:
   - Se estiver sem internet ou se o download de algum ativo falhar, manter o desenho vetorial atual (`Path`/`Border`) daquele elemento ou da barra inteira.
   - O Canvas nunca deve quebrar, lançar exceção não tratada ou ficar em branco.
4. **Higiene de repositório e licenças**:
   - **Não** adicionar nenhum PNG da pasta `Kit Canvas Completo` ao Git, `Assets/` ou `.csproj`.
   - Nenhuma alteração em `THIRD-PARTY-NOTICES.md` é necessária enquanto os ativos forem buscados apenas em runtime no R2.

---

## 3. Escopo de Implementação Sugerido

1. **Serviço de cache de ativos do Canvas** (ex.: `CanvasAssetCache.cs` em `src/WinProvision.Gui/Features/Provisioning/`):
   - Recebe o caminho relativo (ex.: `sistema/start-dark.png`).
   - Retorna `Bitmap?` (carregado do cache em disco ou baixado do R2 e salvo atomicamente via arquivo temporário + move).
   - Deduplica downloads concorrentes (para não baixar o mesmo PNG duas vezes ao alternar rápido entre temas).
   - Compatível com **NativeAOT** (sem reflexão dinâmica).
2. **Atualização do `DesktopPreviewCanvas.axaml`**:
   - Substituir os ícones vetoriais fixos por controles `<Image>` com `Stretch="Uniform"` e `RenderOptions.BitmapInterpolationMode="HighQuality"`.
   - Manter o fundo (`TaskbarColor` / `TaskbarOpacity`) e o relógio (`12:00` / `01/01/2026`) renderizados em Avalonia.
   - Manter fallback vetorial visível enquanto o bitmap não carrega ou em caso de falha.
3. **Atualização do `DesktopPreviewCanvas.axaml.cs`**:
   - Observar mudanças de tema da barra (dark/light) e atualizar os `Image.Source` via `CanvasAssetCache`.
   - Reaproveitar os `Bitmap` em memória por chave (evitando recarregar/descartar desnecessariamente a cada troca de papel de parede).
4. **Testes**:
   - Rodar `dotnet test WinProvision.Next.slnx` garantindo 0 falhas e 0 avisos de fronteira em `WinProvision.Architecture.Tests`.
   - Testar manualmente com e sem internet (fallback) e alternando tema claro/escuro na tela de Aparência.

---

## 4. Critérios de Aceite

- Nenhum arquivo PNG de `barra-de-tarefas` commitado no repositório ou empacotado no publish.
- Barra de tarefas no `DesktopPreviewCanvas` renderizada com os ativos do R2 em alta qualidade, com troca correta entre `dark` e `light`.
- Segunda abertura da tela carrega os ativos instantaneamente do cache local.
- Sem internet, o Canvas continua funcional com o fallback vetorial atual.
- `dotnet test WinProvision.Next.slnx` passando sem falhas.
