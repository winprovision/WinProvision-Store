# 42 — Catálogo próprio no R2 (v3): decisões e formato

Espelho do WinGet publicado no R2, para o app consultar detalhes, baixar com aria2c e instalar sem o WinGet.
Blocos de execução: [43-BLOCOS-CATALOGO-R2-V3.md](43-BLOCOS-CATALOGO-R2-V3.md).

## 1. Decisões do dono do projeto (23/12/2026)

| Assunto | Decisão |
| --- | --- |
| Escopo da 1ª entrega | Detalhes, download e instalação silenciosa no `SetupComplete` e `FirstLogon`. No uso normal o WinGet segue principal |
| Formato | Redesenho (v3), sem obrigação de compatibilidade com o v2 |
| Pipeline | Somente Rust (`winprovision-catalog/rust`) |
| Execução | GitHub Actions em repositório público. R2 serve, GitHub só gera |

## 2. Decisões técnicas

1. **Somente arquivos estáticos.** O app não usa Worker, D1 nem REST. Os que existem ficam como estão.
2. **Prefixo `catalog/v3/`** em `https://cdn.winprovisionstore.com.br`. O prefixo `v3/` já é dos ícones: não usar.
3. **Nada do que já está no R2 é apagado ou sobrescrito.** A coleta de lixo só atua em `catalog/v3/`.
4. **Ícones** continuam no repositório atual (`Platform.Icons`). O catálogo não duplica mídia na 1ª entrega.
5. **Cadeia de confiança obrigatória**, porque o app instala como SYSTEM:
   assinatura do `root.json` (ECDSA P-256, chave pública embutida no app) → SHA-256 do índice →
   SHA-256 do arquivo do pacote → SHA-256 do arquivo da versão → SHA-256 do instalador. Falhou um elo, não instala.
6. **O pipeline resolve tudo.** Herança raiz → instalador, parâmetros silenciosos e exceções são aplicados antes de
   publicar. O app não interpreta YAML nem deduz parâmetros.
7. **Sem parâmetro confiável, não instala** pelo catálogo (`installable: false` com o motivo).
8. **Binários ficam no fabricante.** O R2 guarda só metadados.
9. Fora da 1ª entrega: `msstore`, busca e atualização pelo catálogo no uso normal.

## 3. Layout

```text
catalog/v3/
  root.json                          cache curto (300 s)
  root.json.sig                      assinatura dos bytes exatos do root.json
  index/index.<sha8>.json.br         imutável
  p/<slug>/pkg.<sha8>.json           imutável
  p/<slug>/v/<versão>.<sha8>.json    imutável
```

Arquivos com hash no nome: `Cache-Control: public, max-age=31536000, immutable`.
`<slug>` e `<versão>` passam por normalização segura para caminho (sem `..`, `/`, `\`); o nome original fica no JSON.

### 3.1 `root.json`

```json
{
  "schema": 3,
  "sequence": 128,
  "generatedUtc": "2026-12-23T12:00:00Z",
  "upstreamCommit": "<sha do winget-pkgs>",
  "index": { "path": "index/index.1a2b3c4d.json.br", "sha256": "<64>", "size": 1234567 },
  "packageCount": 0
}
```

`sequence` só cresce. O app recusa um `root.json` com `sequence` menor que o já aceito (anti-retrocesso).
`sha256` e `size` valem para os bytes publicados (comprimidos). Publicar: imutáveis primeiro, `root.json` e
assinatura por último. Como os dois últimos não são atômicos entre si, o app repete a leitura uma vez se a
assinatura não conferir.

### 3.2 Índice

Uma entrada por pacote, só o que a busca e a resolução precisam: `id`, `name`, `publisher`, `moniker`,
`latest`, `path` e `sha256` do `pkg`. Lista ordenada por `id`.

### 3.3 `pkg`

`schema`, `id`, `name`, `publisher`, `moniker`, `homepage`, `license`, `tags`, `descriptions` (apenas `pt-BR`,
`en-US` e o idioma padrão), `origin` (`winget` ou `curated`) e `versions[]` (`version`, `path`, `sha256`),
da mais nova para a mais antiga, no máximo 3.

### 3.4 Versão

```json
{
  "schema": 3,
  "id": "Google.Chrome.EXE",
  "version": "157.0.8103.79",
  "installers": [{
    "architecture": "x64",
    "scope": "machine",
    "locale": null,
    "type": "exe",
    "nestedType": null,
    "nestedFiles": [],
    "url": "https://dl.google.com/...",
    "sha256": "<64>",
    "install": { "installable": true, "reason": null,
                 "silentArgs": "…", "customArgs": "--system-level",
                 "source": "manifest | type-default | override" },
    "elevation": "required | prohibited | self | unknown",
    "successCodes": [],
    "rebootCodes": [],
    "dependencies": [{ "id": "…", "minVersion": null }],
    "windowsFeatures": [],
    "minimumOS": null,
    "productCode": null,
    "upgradeCode": null,
    "displayName": null,
    "displayVersion": null,
    "upgradeBehavior": "install"
  }]
}
```

`silentArgs` e `customArgs` são somados, nessa ordem. Campo desconhecido é ignorado pelo leitor.
`schema` maior que o suportado: o app não usa o catálogo e recorre ao WinGet.

### 3.5 Exceções e curados (no repositório do pipeline)

- `overrides/<id>.json`: corrige parâmetros, códigos de saída ou marca `installable: false`.
- `curated/<id>.json`: app fora do WinGet, no mesmo formato de `pkg` + versão, com `origin: "curated"`.
- ID curado que colidir com ID do WinGet é erro de build.

## 4. Comportamento no app

- **Ordem no `SetupComplete` e `FirstLogon`:** catálogo, com WinGet de reserva (pacote ausente, `installable: false`,
  catálogo inacessível, assinatura ou hash inválidos, schema novo).
- **Nunca há reserva depois que o instalador começou**, nem após cancelamento ou UAC recusado.
- Escolha do instalador: arquitetura → escopo pedido → idioma → prioridade do manifesto. Não relaxar escopo.
- Argumentos personalizados e versão fixada do perfil são respeitados.
- `FirstLogon` não é elevado: instalador que exige elevação não é executado ali (falha clara).
- Download por `DownloadService` (aria2c, cache LAN, SHA-256). Dependências em ordem, sem ciclos.
- Sucesso = código de saída aceito **e**, quando houver `productCode`/ARP, a entrada presente.

## 5. Operação

- **R2/Cloudflare** (ação do dono): regra de cache para `catalog/v3/*` (JSON não é cacheado por padrão),
  limite por IP com folga para várias máquinas atrás do mesmo endereço, `r2.dev` desativado, alerta de uso.
- **Repositório público** (ação do dono): só depois de varrer todo o histórico atrás de segredos. Workflows que
  publicam não rodam em PR nem em fork; chaves ficam nos secrets.
- **Workflow:** `timeout-minutes`, `concurrency`, sem repetição automática, modo `dry_run` padrão no disparo manual.
- **Coleta:** objeto de `catalog/v3/` sem referência é apagado depois de 7 dias.
- **Reserva:** o mesmo binário Rust roda no PC do dono.
