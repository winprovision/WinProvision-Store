# BLOCOS 275–278 — Mais opções de Provisionamento: Barra de tarefas e Wallpapers OEM (R2)

> **Escopo:** enriquecer a página de Provisionamento com opções reais e úteis de **barra de tarefas** (dentro do que o Windows 11 suporta via registro/política sem hacks frágeis) e uma **galeria de wallpapers OEM do Windows** servida pelo R2 (`https://cdn.winprovisionstore.com.br/v3/windows/wallpaper/...`).
> Ao escolher um wallpaper OEM, o app **baixa com cache local**, **copia para o repositório privado do usuário (`winprovision-data/wallpapers/<sha256>.<ext>`)** via `Platform.CloudSync` e aplica normalmente no perfil.

## Regras obrigatórias

- **Modularidade:** manter modelo/aplicação em `Provisioning.Profile` / `Provisioning.SystemTweaks`, cache/catálogo desacoplado da UI e sync via `Platform.CloudSync`.
- **NativeAOT:** `<IsAotCompatible>true</IsAotCompatible>`, JSON com source generator, zero reflexão dinâmica.
- **Privacidade / UI:** não expor chaves de registro cruas, URLs internas ou detalhes de backend na interface.
- **Prévia ao vivo:** toda opção de barra de tarefas e wallpaper selecionada deve refletir imediatamente no `DesktopPreviewCanvas`.

---

## BLOCO-275 — Catálogo e cache de wallpapers OEM do R2

**Objetivo:** disponibilizar a galeria de wallpapers OEM do Windows vindos de `https://cdn.winprovisionstore.com.br/v3/windows/wallpaper/`.

- Criar modelo/catálogo leve com a lista de wallpapers OEM conhecidos (começando por `img0.jpg` e demais disponíveis no prefixo `v3/windows/wallpaper/`, com nome amigável e URL).
- Implementar download sob demanda com cache local em disco (reutilizando o padrão de `CanvasAssetCache` quando fizer sentido), sem bloquear a UI e com fallback gracioso se estiver offline.
- Ao selecionar um wallpaper OEM para o perfil:
  - salvar uma cópia no armazenamento local do perfil com hash SHA-256 (`wallpapers/<sha256>.<ext>`),
  - notificar o `CloudSyncService` para enviar ao repositório privado `winprovision-data` automaticamente (o perfil não depende da CDN continuar online após a escolha).
- **Testes unitários:** resolução de URL, cache hit/miss, cópia para `wallpapers/<sha256>.<ext>` com deduplicação por hash e fallback offline.
- **Commit:** `[BLOCO-275] Catálogo e cache de wallpapers OEM do R2`.

---

## BLOCO-276 — Novas opções reais de barra de tarefas no modelo e aplicador

**Objetivo:** expandir `Provisioning.Profile` e o aplicador Windows com opções seguras e suportadas da barra de tarefas (reaproveitando o que já existir e evitando duplicar).

Sugestão de opções (implementar apenas as que ainda não existirem):
- **Alinhamento da barra:** Esquerda / Centro (`TaskbarAl`).
- **Botão Pesquisar:** Ocultar / Ícone / Caixa de pesquisa / Ícone e rótulo (`SearchboxTaskbarMode`).
- **Visão de Tarefas:** Mostrar / Ocultar (`ShowTaskViewButton`).
- **Widgets:** Mostrar / Ocultar (`TaskbarDa`).
- **Segundos no relógio:** Mostrar / Ocultar (`ShowSecondsInSystemClock`).
- **Ocultar automaticamente:** Ativado / Desativado (se já existir, manter).
- **Bloquear alteração de papel de parede** (se já existir, apenas validar integração com wallpaper OEM).

- Atualizar serialização JSON NativeAOT mantendo compatibilidade retroativa com perfis antigos (valores nulos/padrão não quebram perfis existentes).
- **Testes unitários:** round-trip JSON com e sem os novos campos e validação dos aplicadores (dry-run/registro abstrato).
- **Commit:** `[BLOCO-276] Opções estendidas de barra de tarefas no Provisioning.Profile`.

---

## BLOCO-277 — Galeria de wallpapers OEM e controles na UI + Canvas ao vivo

**Objetivo:** tornar a aba **Aparência** da página de Provisionamento mais rica e intuitiva.

- Adicionar grade/galeria compacta com miniaturas dos wallpapers OEM do R2 (carregamento assíncrono, placeholder suave enquanto carrega).
- Destacar visualmente o wallpaper ativo (OEM selecionado ou imagem local).
- Ao clicar em um wallpaper OEM: baixar (ou usar cache), copiar para o repo privado do usuário via `CloudSyncService` e atualizar o `DesktopPreviewCanvas` imediatamente.
- Adicionar os novos controles de barra de tarefas na aba **Aparência**, todos com refletimento imediato no `DesktopPreviewCanvas` (alinhamento, modo da pesquisa, visão de tarefas, widgets, etc.).
- Adicionar strings em `src/Languages/pt-BR/strings.json` e `src/Languages/en/strings.json`.
- **Commit:** `[BLOCO-277] Galeria OEM e opções de barra de tarefas na UI com Canvas ao vivo`.

---

## BLOCO-278 — Validação final

**Objetivo:** garantir integridade da solução e ausência de regressões.

- Garantir testes de ViewModel para seleção de wallpaper OEM (incluindo notificação ao `CloudSyncService`) e novas opções de barra de tarefas.
- Executar `dotnet test WinProvision.Next.slnx` e confirmar tudo verde.
- **Commit:** `[BLOCO-278] Validação final das novas opções de Provisionamento`.
