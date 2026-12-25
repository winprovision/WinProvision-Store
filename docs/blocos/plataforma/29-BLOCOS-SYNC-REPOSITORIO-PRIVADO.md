# BLOCOS 271–274 — Sincronização automática em repositório privado do GitHub (`winprovision-data`)

> **Escopo:** apenas a sincronização automática dos dados de provisionamento/configuração em um repositório privado exclusivo do usuário no GitHub (`winprovision-data`), aproveitando o OAuth já existente em `WinProvision.Platform.GitHubAuth` (que já solicita o escopo `repo` desde o `BLOCO-262`).
> **Fora de escopo nesta passada:** correção de `ShowSuperHidden`, adição da CLI ao `PATH` e alterações visuais no Canvas.

## Arquitetura acordada

- **Repositório privado por usuário:** `winprovision-data` (criado automaticamente caso não exista, sempre com `private: true`).
- **Estrutura de pastas no repositório:**
  ```text
  winprovision-data/
  ├── manifest.json                 # versão do schema, timestamp UTC e mapa de arquivos -> SHA-256
  ├── profiles/
  │   └── <id>.json                 # perfis declarativos de provisionamento (sem Base64)
  ├── wallpapers/
  │   └── <sha256>.<ext>            # imagens de papel de parede deduplicadas por hash
  ├── collections/
  │   └── <id>.json                 # coleções de pacotes
  └── office/
      └── configuration.xml         # configuração ODT do Office (opcional)
  ```
- **Regras obrigatórias:**
  - **Modularidade:** isolar a lógica de sync fora da GUI e sem acoplar `WinProvision.Core` à rede/GUI.
  - **NativeAOT:** `<IsAotCompatible>true</IsAotCompatible>`, JSON com source generator (`JsonSerializerContext`), zero reflexão dinâmica.
  - **Offline-first e incremental:** comparar SHA-256 local vs `manifest.json` remoto e enviar/baixar apenas arquivos alterados.
  - **Zero intervenção manual:** quando a conta GitHub estiver conectada, mudanças locais disparam sync automático com debounce (ex.: 3–5 s) em background; se estiver offline ou sem login, mantém fila local pendente sem travar a UI.
  - **Privacidade / UI:** nunca expor tokens, detalhes internos da API ou payloads JSON crus na interface.

---

## BLOCO-271 — Modelo do manifesto, layout de pastas e verificação SHA-256

**Objetivo:** definir os contratos imutáveis e a serialização NativeAOT do repositório privado `winprovision-data`.

- Criar modelo `SyncManifest` (`schemaVersion`, `updatedAtUtc`, `files`: dicionário `relativePath -> SyncFileEntry { sha256, size, updatedAtUtc }`) com `JsonSerializerContext` compatível com NativeAOT.
- Definir resolvedor/normalizador de caminhos relativos seguindo exatamente a árvore: `manifest.json`, `profiles/<id>.json`, `wallpapers/<sha256>.<ext>`, `collections/<id>.json`, `office/configuration.xml`.
- Implementar utilitário de cálculo e verificação de hash SHA-256 (streaming, sem carregar imagens grandes inteiras em memória) e detector de diff (`added`, `modified`, `deleted`, `unchanged`) entre estado local e remoto.
- **Testes unitários:** serialização/deserialização round-trip do `manifest.json`, deduplicação de wallpaper por SHA-256, rejeição de caminhos com path traversal (`..`), e cálculo correto de diff.
- **Commit:** `[BLOCO-271] Manifesto, layout e diff SHA-256 para sync em repo privado`.

---

## BLOCO-272 — Cliente GitHub Contents API e bootstrap de `winprovision-data`

**Objetivo:** encapsular as chamadas HTTP autenticadas para garantir o repositório privado e sincronizar arquivos individuais de forma segura.

- Implementar serviço modular reutilizando o token OAuth salvo pelo `WinProvision.Platform.GitHubAuth`:
  - `EnsureRepositoryAsync()`: verifica se `winprovision-data` existe na conta autenticada; se retornar `404`, cria com `private: true` e `auto_init: true`.
  - `GetManifestAsync()` / `PutManifestAsync(...)`: lê e atualiza `manifest.json` usando `sha` de controle de concorrência (evitando sobrescrita silenciosa).
  - `DownloadFileAsync(relativePath, destPath)` e `UploadFileAsync(relativePath, sourcePath, existingSha?)`: baixa/envia apenas arquivos que mudaram, validando SHA-256 após o download.
  - `DeleteFileAsync(relativePath, existingSha)`: remove arquivos excluídos localmente quando aplicável.
- Tratar erros de rede, `401/403` (escopo insuficiente ou token revogado), `404` e `409` (conflito de SHA) com resultados tipados, sem lançar exceções cruas para a UI.
- **Testes unitários (com `HttpMessageHandler` fake):** criação do repo privado no primeiro uso, upload apenas de arquivos alterados, detecção de conflito `409` e validação de hash pós-download.
- **Commit:** `[BLOCO-272] Cliente GitHub para repositório privado winprovision-data`.

---

## BLOCO-273 — Motor de sincronização automática (debounce, offline-first e pull pós-formatação)

**Objetivo:** orquestrar a sincronização automática em background entre o armazenamento local e o repositório privado, sem travar a interface.

- Criar serviço coordenador (`CloudSyncService` ou equivalente seguindo a convenção do repositório) com:
  - **Debounce configurável** (ex.: 4 s) para agrupar várias alterações rápidas em uma única passada de sync.
  - **Fila/flag offline-first:** se não houver rede ou ocorrer erro transitório, mantém estado `Pending` e tenta novamente na próxima alteração ou ao reconectar/iniciar o app.
  - **Resolução conservadora de conflito:** se o arquivo remoto tiver `updatedAtUtc` mais novo e hash diferente, preservar cópia local em conflito ou priorizar o remoto no pull inicial pós-formatação (nunca perder dados silenciosamente).
  - **Fluxo de pull completo (`PullAllAsync`):** usado ao conectar a conta em um PC recém-formatado para restaurar `profiles/`, `wallpapers/`, `collections/` e `office/configuration.xml` com verificação de SHA-256.
  - Expor estado observável simples: `Disabled` (não logado), `Idle`, `Syncing`, `PendingOffline`, `Synced`, `Error`.
- **Testes unitários:** debounce agrupando múltiplas mudanças, retry após falha offline, `PullAllAsync` restaurando arquivos e validando SHA-256.
- **Commit:** `[BLOCO-273] Motor de sincronização automática offline-first com debounce`.

---

## BLOCO-274 — Integração com Provisionamento, status discreto na UI e validação final

**Objetivo:** ligar o `CloudSyncService` aos pontos reais de mudança de dados e validar toda a solução.

- Disparar `NotifyChanged(...)` automaticamente quando o usuário:
  - salvar/alterar/excluir um perfil de provisionamento (`profiles/<id>.json`),
  - adicionar/trocar/remover papel de parede (`wallpapers/<sha256>.<ext>`),
  - salvar coleções ou `office/configuration.xml` (se os pontos já existirem de forma desacoplada).
- Exibir indicador discreto de status da sincronização (ex.: *Sincronizado*, *Sincronizando…*, *Aguardando conexão*, *Erro ao sincronizar*) e um botão opcional *Sincronizar agora* — sem expor detalhes internos da API nem payloads JSON.
- Garantir que `dotnet test WinProvision.Next.slnx` passa integralmente (lembrar de fechar o `WinProvision.Gui` se estiver aberto para evitar lock `MSB3027`/`MSB3021`).
- **Commit:** `[BLOCO-274] Integração do sync automático em repo privado e validação final`.

---

## Checklist de aceitação

- [ ] Repositório privado `winprovision-data` é criado automaticamente (com `private: true`) se não existir.
- [ ] Nenhuma imagem em Base64 é gravada dentro de JSON; wallpapers ficam em `wallpapers/<sha256>.<ext>`.
- [ ] Apenas arquivos com hash SHA-256 divergente são enviados ou baixados.
- [ ] Funciona offline sem travar a UI e sincroniza automaticamente ao voltar.
- [ ] `dotnet test WinProvision.Next.slnx` verde e compatível com NativeAOT.
