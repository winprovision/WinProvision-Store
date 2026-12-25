# 42 — Catálogo próprio no R2 (v3): decisões e formato

Espelho do WinGet publicado no R2, para o app consultar detalhes, baixar com aria2c e instalar sem o WinGet.
Blocos de execução: [43-BLOCOS-CATALOGO-R2-V3.md](../blocos/distribuicao/43-BLOCOS-CATALOGO-R2-V3.md).

## 1. Decisões do dono do projeto (23/12/2026)

| Assunto | Decisão |
| --- | --- |
| Escopo da 1ª entrega | Detalhes, download e instalação silenciosa no `SetupComplete` e `FirstLogon`. No uso normal o WinGet segue principal |
| Formato | Redesenho (v3), sem obrigação de compatibilidade com o v2 |
| Pipeline | Somente Rust, em **repositório novo e exclusivo** (`manifest-sync`) |
| Execução | GitHub Actions no repositório novo, público. R2 serve, GitHub só gera |
| Discrição | O repositório novo não revela a CDN nem o produto |
| Organização | A da pasta `v3/` atual, parecida com o `winget-pkgs` |
| Arquivos | JSON de busca e JSON do produto no modelo do v2 (`app.<sha8>.json`) |
| Sincronização | Periódica e incremental, pelo `git diff` do `winget-pkgs` |

Contexto: Worker, D1, REST e os dados v2 do R2 **já foram excluídos**. O bucket hoje tem só `v3/`, criado para os
ícones e já pensado para receber este catálogo.

## 2. Decisões técnicas

1. **Somente arquivos estáticos** no R2. Sem Worker, D1 ou REST.
2. **Dentro da própria `v3/`**, na pasta que cada pacote já tem para o ícone. O WinGet fica em `v3/winget/`.
3. **Ícones e `v3/index.json` não são tocados.** O app já publicado usa esse índice. O catálogo só grava, e a coleta
   de lixo só apaga, `app.*.json`, `@versions/**`, `search/**`, `root.json(.sig)` e `state.*` em `v3/winget/`.
4. **Ícones** continuam com o `Platform.Icons`. O JSON do produto aponta para o ícone existente, sem duplicar.
5. **Cadeia de confiança obrigatória**, porque o app instala como SYSTEM:
   assinatura do `root.json` (ECDSA P-256, chave pública embutida no app) → SHA-256 do índice de busca →
   SHA-256 do JSON do produto → SHA-256 do arquivo da versão → SHA-256 do instalador. Falhou um elo, não instala.
6. **O pipeline resolve tudo.** Herança raiz → instalador, parâmetros silenciosos e exceções são aplicados antes de
   publicar. O app não interpreta YAML nem deduz parâmetros.
7. **Sem parâmetro confiável, não instala** pelo catálogo (`installable: false` com o motivo).
8. **Binários ficam no fabricante.** O R2 guarda só metadados.
9. Fora da 1ª entrega: `msstore` e `choco`, e a busca e atualização pelo catálogo na interface.

## 3. Layout

```text
v3/
  index.json                                   índice de ícones (já existe, não mexer)
  winget/
    root.json  root.json.sig                   cache curto (300 s)
    state.json.br                              estado do pipeline
    search/search.<sha8>.json.br               busca (imutável)
    g/google/chrome/                           pasta que já existe
      icon-54057c98.png                        já existe
      app.<sha8>.json                          produto
      @versions/158.0.8127.108/app.<sha8>.json detalhe da versão
      beta/  dev/  exe/                        outros pacotes (Google.Chrome.Beta…), mesma regra
```

A pasta é `<primeira letra>/<segmentos do ID em minúsculas>`, a mesma regra dos ícones. O `@` impede que `@versions`
colida com um subpacote. Arquivos com hash no nome: `Cache-Control: public, max-age=31536000, immutable`.
Segmentos passam por normalização segura (sem `..`, `/`, `\`); o ID original fica no JSON.

### 3.1 `root.json`

```json
{
  "schema": 3,
  "sequence": 128,
  "generatedUtc": "2026-12-23T12:00:00Z",
  "upstreamCommit": "<sha do winget-pkgs>",
  "search": { "path": "search/search.1a2b3c4d.json.br", "sha256": "<64>", "size": 1234567 },
  "packageCount": 0
}
```

Caminhos relativos a `v3/winget/`. `sequence` só cresce; o app recusa um `root.json` mais antigo que o já aceito.
`sha256` e `size` valem para os bytes publicados. Publicar: imutáveis primeiro, `root.json` e assinatura por último.
Como os dois não são atômicos entre si, o app repete a leitura uma vez se a assinatura não conferir.

### 3.2 JSON de busca

Uma entrada por pacote, ordenada por `id`:

```json
{ "id": "Google.Chrome", "name": "Google Chrome", "publisher": "Google LLC", "moniker": "chrome",
  "tags": ["browser"], "latest": "158.0.8127.108", "architectures": ["arm64", "x64", "x86"],
  "path": "g/google/chrome/app.c56b4d13.json", "sha256": "<64>" }
```

Serve para buscar por nome, ID, fabricante, apelido e tag, e para achar o produto pelo ID.

### 3.3 JSON do produto (`app.<sha8>.json`)

Mesmo desenho do exemplo v2, sem o que era do REST:

```json
{
  "schema": 3,
  "id": "Google.Chrome",
  "source": "winget",
  "slug": "google/chrome",
  "latestVersion": "158.0.8127.108",
  "architectures": ["arm64", "x64", "x86"],
  "package": {
    "name": "Google Chrome", "publisher": "Google LLC", "author": "Google LLC", "moniker": "chrome",
    "defaultLocale": "en-US", "description": "…", "longDescription": "…",
    "homepage": "…", "packageUrl": "…", "publisherUrl": "…", "publisherSupportUrl": "…",
    "license": "Freeware", "licenseUrl": "…", "tags": ["browser"], "documentations": [],
    "locales": { "pt-BR": { "description": "…", "longDescription": "…" } }
  },
  "media": { "icon": "icon-54057c98.png", "screenshots": [] },
  "versions": [
    { "version": "158.0.8127.108", "architectures": ["arm64", "x64", "x86"], "releaseDate": null,
      "detailPath": "@versions/158.0.8127.108/app.c19fefa0.json", "detailSha256": "<64>" }
  ]
}
```

No máximo 3 versões, da mais nova para a mais antiga. `source` é `winget` ou `curated`.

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
- `curated/<id>.json`: app fora do WinGet, no mesmo formato de produto + versão, com `source: "curated"`.
- ID curado que colidir com ID do WinGet é erro de build.

### 3.6 Sincronização pelo `git diff`

1. Ler o `state.json.br`: último commit do `winget-pkgs` processado e, por pacote, a entrada de busca e os arquivos.
2. `git diff --name-status --no-renames <último>..<HEAD> -- manifests/` (clone com `--filter=blob:none`).
3. Regerar **só os pacotes afetados**; versão ou pacote removido sai do produto e da busca.
4. Enviar o que mudou, montar a busca a partir do estado, publicar `state`, depois `root.json` e assinatura.

Geração completa quando não há estado, o commit anterior não existe mais, ou o esquema ou o gerador mudam.
Mudança em `overrides/` ou `curated/` regera os pacotes afetados. Falhou no meio: o `root.json` antigo continua
válido e a próxima execução parte do mesmo commit.
A geração completa envia só o que falta no R2 (o nome tem o hash), então uma publicação interrompida continua de
onde parou. `--full` reenvia tudo, como reparo. `R2_PREFIX` ausente ou vazio vale `v3`.

## 4. Comportamento no app

- **Ordem no `SetupComplete` e `FirstLogon`:** catálogo, com WinGet de reserva (pacote ausente, `installable: false`,
  catálogo inacessível, assinatura ou hash inválidos, schema novo).
- **Nunca há reserva depois que o instalador começou**, nem após cancelamento ou UAC recusado.
- Escolha do instalador: arquitetura → escopo pedido → idioma → prioridade do manifesto. Não relaxar escopo.
- Argumentos personalizados e versão fixada do perfil são respeitados.
- `FirstLogon` não é elevado: o catálogo só executa o que comprovadamente dispensa elevação (`prohibited`, `self`
  ou por usuário). O resto vai direto para o WinGet, que pode pedir o UAC.
- `SetupComplete` roda como SYSTEM: instalador por usuário ou que recusa elevação não é executado pelo catálogo.
- Download por `DownloadService` (aria2c, cache LAN, SHA-256). Dependências em ordem, sem ciclos.
- Sucesso = código de saída aceito **e**, quando houver `productCode`/ARP, a entrada presente.

## 5. Operação

- **R2/Cloudflare** (ação do dono): regra de cache para os JSON de `v3/winget/` (não são cacheados por padrão),
  limite por IP com folga para várias máquinas atrás do mesmo endereço, `r2.dev` desativado, alerta de uso.
- **Repositório novo** (`manifest-sync`): começa sem histórico, recebendo só o código Rust necessário. O
  `winprovision-catalog` continua privado e não é alterado. Nasce privado; o dono torna público após revisar.
  Workflows que publicam não rodam em PR nem em fork.

### 5.1 Discrição do repositório público

- **Fora do código, dos testes, dos documentos e do histórico:** domínio da CDN, nome do bucket, ID da conta,
  endpoint, nome do produto e nome do app. Fixtures usam `example.invalid`.
- **Nos secrets do GitHub:** `R2_ENDPOINT`, `R2_BUCKET`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`,
  `R2_PREFIX` (o `v3`) e `SIGNING_KEY`.
- **O pipeline não usa o domínio público:** lê e grava pela API S3, com chaves relativas, inclusive o índice de ícones.
- **Logs são públicos:** só contagens e IDs de pacotes; nunca URL, bucket, endpoint ou corpo de erro da API.
  Sem artefatos de build com o catálogo ou o estado.
- **Nomes neutros** no repositório, README, workflow e `User-Agent`.
- **Limite:** isso só dificulta. O endereço continua visível no app e no tráfego de rede; a proteção contra abuso é
  o limite por IP e o cache na Cloudflare.
- **Workflow:** `timeout-minutes`, `concurrency`, sem repetição automática, modo `dry_run` padrão no disparo manual.
- **Coleta:** arquivo do catálogo (lista do item 3) sem referência é apagado depois de 7 dias. Ícones nunca.
- **Reserva:** o mesmo binário Rust roda no PC do dono.
