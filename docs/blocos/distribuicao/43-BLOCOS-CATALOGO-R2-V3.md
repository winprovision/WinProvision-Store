# 43 — Blocos do catálogo v3 (BLOCOS 404–414)

Base: [42-PLANO-CATALOGO-R2-V3.md](../../planos/42-PLANO-CATALOGO-R2-V3.md). Execução no Antigravity: **um orquestrador Opus**
e **subagentes Helium**. Revisão final: Claude Code.

## 1. Repositórios

| Sigla | Caminho | Branch |
| --- | --- | --- |
| **CAT** | `C:\Users\Gabriel\Documents\WinProvision_Store\manifest-sync` (**novo**) | `main` |
| **APP** | `C:\Users\Gabriel\Documents\WinProvision_Store\WinProvision.Next` | `feat/catalog-v3`, criada a partir da branch que contém este documento |

## 2. Regras do orquestrador

1. Ler o doc 42 e o `CLAUDE.md` do APP antes de delegar.
2. Cada subagente recebe **um bloco**, o texto do bloco, o doc 42 e a lista de arquivos que pode tocar.
3. Nunca dois subagentes escrevendo no mesmo repositório nos mesmos arquivos. Em paralelo, usar worktrees.
4. O orquestrador confere o diff e roda os testes antes de aceitar. Relato do subagente não é prova.
5. Um commit por bloco, no formato do `CLAUDE.md` (`[BLOCO-XXX]`). Sem push sem o dono pedir.
6. APP: `dotnet test WinProvision.Next.slnx` sem falhas. CAT: `cargo test` e `cargo clippy -- -D warnings`.
7. **Proibido:** publicar ou apagar no R2, mudar Cloudflare, mudar visibilidade do repositório, escrever segredos
   em arquivo, instalar software na máquina do dono para testar.
8. Ambiguidade no doc 42: registrar em `docs/planos/44-PENDENCIAS-CATALOGO-V3.md` e perguntar ao dono. Não inventar.
9. Parâmetros silenciosos padrão e códigos de saída vêm do código do `microsoft/winget-cli` (MIT), nunca de memória.
   Registrar a origem em `THIRD-PARTY-NOTICES.md`.

10. **CAT é um repositório novo**: criar com `git init` e, no GitHub, **privado**. Copiar de `winprovision-catalog/rust`
    só o código necessário, sem histórico; o repositório antigo é somente leitura.
11. **Discrição (doc 42, seção 5.1)** vale para todo arquivo e mensagem de commit do CAT. Docs 42 e 43 não vão para lá.

## 3. Ondas

| Onda | Blocos | Observação |
| --- | --- | --- |
| 1 | 404 | Contrato primeiro; bloqueia todos |
| 2 | 405 (CAT) e 409 (APP) | Paralelo |
| 3 | 406 → 407 (CAT); 410 → 411 (APP) | Cada trilha em sequência |
| 4 | 408 (CAT) e 412 (APP) | Paralelo |
| 5 | 413, 414 | Integração |

## 4. Blocos

### BLOCO-404 — Contrato v3 (CAT e APP)
Esquemas JSON de `root`, busca, produto, versão, estado, override e curado em `schemas/v3/`. Fixtures pequenas e reais
(MSI, Inno, NSIS, EXE sem parâmetro, ZIP aninhado, portátil, MSIX, com dependência). Par de chaves **de teste**.
As mesmas fixtures são copiadas para os testes do APP.
**Aceite:** fixtures válidas passam e inválidas falham na validação; nenhuma cita a CDN ou o produto.

### BLOCO-405 — Geração v3 em Rust (CAT)
Ler `winget-pkgs` (singleton e multi-arquivo), aplicar herança raiz → instalador, escolher idiomas, ordenar
versões como o WinGet e gerar produto, versões e busca de forma determinística, nas pastas do doc 42. Ler o
`v3/index.json` publicado para apontar cada produto ao seu ícone; a regra de pasta deve coincidir com a dos ícones.
**Aceite:** mesma entrada gera bytes idênticos; saída valida contra o BLOCO-404; casos dos testes Python cobertos.

### BLOCO-406 — Instalação resolvida, exceções e curados (CAT)
`silentArgs` por tipo (regra 9), `overrides/` e `curated/`. EXE sem parâmetro → `installable: false`.
**Aceite:** tabela de testes por tipo de instalador; colisão de ID curado falha o build.

### BLOCO-407 — Assinatura, publicação e sincronização incremental (CAT)
`root.json` assinado, ordem de envio do doc 42, `Cache-Control`, limite de gravações, `--dry-run` sem rede de
escrita, sincronização por `git diff` (seção 3.6), coleta após 7 dias restrita aos arquivos do catálogo.
**Aceite:** testes com armazenamento falso: falha no meio não altera o `root` publicado; coleta nunca toca ícones nem
`v3/index.json`; teste com repositório git de exemplo (pacote novo, alterado e removido) em que a sincronização
incremental dá o mesmo resultado da geração completa.

### BLOCO-408 — Workflow e discrição (CAT)
`sync.yml` (agendado a cada 6 h, `timeout-minutes`, `concurrency`, `dry_run` padrão no manual, sem gatilho de
PR/fork para publicar), entregue **desativado**. README neutro. Configuração só por secrets. Verificação no CI que
falha se domínio, bucket ou nome do produto aparecerem (a lista de termos vem de um secret, não do repositório).
Varredura de todo o histórico novo, com relatório.
**Aceite:** relatório sem ocorrências; `actionlint` limpo; log de um `dry_run` sem URL nem nome de bucket.

### BLOCO-409 — Leitura confiável do catálogo (APP)
Novo módulo `WinProvisionCatalog.Catalog`: root, assinatura, anti-retrocesso, busca, produto, versão, SHA-256 de
cada elo, cache em disco limitado. `JsonSerializerContext` (NativeAOT), limites de tamanho, só HTTPS.
**Aceite:** testes para assinatura inválida, hash divergente, `sequence` menor, schema novo, caminho com `..`,
resposta grande demais e offline com cache.

### BLOCO-410 — Escolha do instalador (APP)
Regras da seção 4 do doc 42, função pura.
**Aceite:** testes de tabela por arquitetura, escopo, idioma e `installable: false`.

### BLOCO-411 — Instalador do catálogo (APP)
`WinProvisionCatalog.Installer`: download via `DownloadService`, execução sem `cmd.exe`, elevação só por
`IElevationService`, códigos de sucesso e reinício, ZIP sem travessia de pasta, dependências, verificação no registro.
Portáteis e MSIX ficam para o WinGet se o suporte não for trivial (registrar em pendências).
**Aceite:** testes com processo falso; hash errado nunca executa.

### BLOCO-412 — Orquestração nas fases (APP)
`WinProvisionCatalog.Orchestrator` e a ligação em `Composition` e CLI: catálogo primeiro no `SetupComplete` e
`FirstLogon`, WinGet de reserva nas condições do doc 42. Uso normal inalterado.
**Aceite:** um teste por condição de reserva e por caso sem reserva; testes de arquitetura sem violação.

### BLOCO-413 — Diagnóstico (APP)
`doctor` mostra estado, `sequence` e idade do catálogo; log registra qual motor instalou e por quê.
**Aceite:** testes da saída texto e `--json`.

### BLOCO-414 — Ponta a ponta local
Gerar um catálogo pequeno com o binário Rust, servi-lo localmente, apontar o app (opção só de desenvolvimento, sem
aceitar chave externa em Release) e rodar o fluxo até a execução com instalador falso. Roteiro de teste em VM para
o dono, em `docs/44`.
**Aceite:** a assinatura gerada em Rust é validada pelo .NET.

## 5. Portões do dono (fora do Antigravity)

1. Revisão do Claude Code aprovada.
2. Gerar a chave de produção; privada no secret `SIGNING_KEY`, pública no app.
3. Cadastrar os secrets, revisar o relatório e tornar o `manifest-sync` público.
4. Regras de cache e limite na Cloudflare.
5. Primeira publicação (`dry_run`, depois real, se possível pelo PC).
6. Teste em VM e só então ativar o agendamento.

## 6. O que a revisão vai conferir

Cadeia de confiança completa; nenhum caminho que execute instalador sem hash; reserva sem reexecutar instalador;
ícones e `v3/index.json` intactos; sincronização incremental igual à geração completa; parâmetros silenciosos conferidos contra o `winget-cli`; isolamento modular,
NativeAOT e testes; segredos ausentes do diff.
