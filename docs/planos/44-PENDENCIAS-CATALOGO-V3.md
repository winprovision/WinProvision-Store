# 44 — Pendências e decisões do catálogo v3 (BLOCOS 404–414)

Registro de ambiguidades, desvios e decisões técnicas tomadas durante a execução dos blocos 404–414
([42-PLANO-CATALOGO-R2-V3.md](42-PLANO-CATALOGO-R2-V3.md) e [43-BLOCOS-CATALOGO-R2-V3.md](../blocos/distribuicao/43-BLOCOS-CATALOGO-R2-V3.md)).

## Decisões que aguardam confirmação do dono

### P1 — Modelo dos subagentes
- Não há modelo chamado `Helium` disponível na ferramenta de subagentes (as opções são `inherit`, `flash_lite`, `flash`, `pro`).
- Foi usado `flash` (modelo leve e rápido). Confirmar se está de acordo.

### P2 — Conta/organização do repositório `manifest-sync` no GitHub
- A conta autenticada no `gh` é `winprovision-services`. Criar `manifest-sync` nessa conta revelaria o nome do produto na URL do repositório, violando a seção 5.1 do doc 42.
- O repositório `manifest-sync` foi criado **apenas localmente** (`C:\Users\Gabriel\Documents\WinProvision_Store\manifest-sync`, branch `main`), sem remoto nem repositório no GitHub.
- Ação do dono: decidir a conta ou organização neutra e criar o repositório remoto privado antes do push.

### P3 — Decisões técnicas não fixadas no doc 42
Confirmar ou ajustar:
1. **Assinatura:** ECDSA P-256 com SHA-256 sobre os bytes exatos de `root.json`. `root.json.sig` contém a assinatura DER codificada em Base64 (mesmo formato do `signing.rs` antigo). O .NET verifica com `ECDsa.VerifyData(..., HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence)` e chave pública SPKI PEM.
2. **`sha8`:** primeiros 8 caracteres hexadecimais (minúsculos) do SHA-256 dos bytes publicados.
3. **Brotli (`.br`):** enviado ao R2/S3 sem header `Content-Encoding`; o app descomprime explicitamente com `BrotliStream`.
4. **Chave privada (`SIGNING_KEY`):** lida da variável de ambiente (PEM PKCS#8), nunca gravada em arquivo.
5. **Override de desenvolvimento (BLOCO-414):** URL base e chave pública de teste só são aceitas em build `DEBUG` e apenas para `http://` em loopback (`127.0.0.1` / `localhost` / `[::1]`). Em `Release`, chave externa é recusada.

### P4 — Licença do `manifest-sync`
- Nenhum arquivo `LICENSE` foi criado no repositório `manifest-sync`. O dono escolhe a licença antes de torná-lo público.

### P5 — Identidade Git neutra no `manifest-sync`
- Os commits locais em `manifest-sync` usam `manifest-sync <noreply@example.invalid>` para não expor o e-mail pessoal/universitário no histórico de um repositório destinado a ser público.
- O dono decide se mantém assim ou reescreve a autoria antes de publicar.

### P6 — Códigos `AlreadyInstalled` (`1638` MSI / `0x80073CFB` MSIX)
- Mantidos em `default_known_return_codes` no `manifest-sync`, mas **fora** de `successCodes` por padrão, fiel ao `microsoft/winget-cli` (`InstallFlow.cpp`).
- No BLOCO-411, esses códigos são tratados como falha **sem reserva** (o instalador já começou/rodou).
- O dono decide se deseja promovê-los a sucesso no app no futuro.

## Pendências técnicas e itens não executados

- **Tipos sem switch padrão no `winget-cli` (`GetDefaultKnownSwitches` vazio):**
  - `exe` sem switch no manifesto → `installable: false` (com `reason`).
  - `font` e `pwa` sem switch no manifesto → `installable: false` (com `reason`, delegados ao WinGet).
  - `msix`, `appx` e `portable` → `installable: true, silentArgs: null` no contrato v3 (alinhado às fixtures do BLOCO-404).
  - **Implementado no BLOCO-411 (`WinProvisionCatalog.Installer`):** os tipos `portable`, `msix`, `appx`, `msixbundle`, `appxbundle`, `font` e `pwa` (incluindo `zip` com `nestedType: "portable"` ou sem `nestedType`) retornam explicitamente `CatalogInstallStatus.FallbackToWinGet` (`StartedInstaller = false`, `FallbackAllowed = true`) sem invocar processos locais, para que a orquestração (BLOCO-412) os delegue ao WinGet.
- **`actionlint` (BLOCO-408):** não está instalado na máquina e não foi instalado (regra de não instalar software). O YAML de `.github/workflows/sync.yml` no `manifest-sync` foi revisado manualmente linha a linha; executar `actionlint` no ambiente de revisão ou antes de ativar o workflow.
- **E2E local (BLOCO-414):** usa download falso (`IDownloadService`) e instalador falso (`IProcessRunner`), sem instalação real nem rede externa.
- **Teste em VM:** ainda não executado (aguarda portões do dono).
- **Chave pública de produção:** ainda vazia (`CatalogSignatureVerifier.ProductionPublicKeyPem`), portanto em produção/Release hoje o catálogo falha fechado (`MissingPublicKey`) e delega 100% à reserva do WinGet até o portão 2 do dono.

## Roteiro de teste em VM (BLOCO-414)

Executar após os portões do dono ([43-BLOCOS-CATALOGO-R2-V3.md](../blocos/distribuicao/43-BLOCOS-CATALOGO-R2-V3.md), seção 5):

1. **Portão 2 — Chave de produção gerada e embutida:**
   - Gerar par ECDSA P-256 (NIST P-256, privado PKCS#8 PEM, público SPKI PEM).
   - Gravar a chave privada exclusivamente no secret `SIGNING_KEY` do repositório `manifest-sync` (nunca em arquivo versionado).
   - Embutir a chave pública SPKI PEM em `CatalogSignatureVerifier.ProductionPublicKeyPem` (`src/Providers/WinProvisionCatalog/WinProvisionCatalog.Catalog/CatalogSignatureVerifier.cs`) e compilar a CLI em `Release`.
2. **Portão 5 — Primeira publicação do catálogo:**
   - Disparar o workflow `sync.yml` com `dry_run: true` e conferir no log público apenas contagens/IDs (sem URL, bucket ou endpoint).
   - Executar a publicação real (com `dry_run: false`) e confirmar `root.json`, `root.json.sig`, `search/search.<sha8>.json.br` e `state.json.br` acessíveis via HTTPS na CDN.
3. **Validação em VM Windows limpa (`SetupComplete` e `FirstLogon`):**
   - **Caso 1 — Instalação pelo catálogo (`SetupComplete`):** aplicar perfil contendo pacote `inno` ou `msi` com switches resolvidos; confirmar no log de fase (`setup-complete.log` / saída de progresso) a linha `[catalog.route]` com `[catalog-v3]` e verificar o aplicativo instalado.
   - **Caso 2 — Reserva EXE sem switch:** aplicar pacote `exe` sem switches silenciosos no manifesto; confirmar `[catalog.route]` registrando `[winget]` com motivo de `installable: false` / não instalável e conclusão pela reserva do WinGet.
   - **Caso 3 — Reserva MSIX:** aplicar pacote `msix`; confirmar `[catalog.route]` registrando `[winget]` (delegado à reserva do WinGet).
   - **Caso 4 — Diagnóstico (`doctor`):** executar `winprovision doctor` e `winprovision doctor --json`; confirmar estado `ready`, `sequence` correspondente ao `root.json` publicado e idade compatível.
   - **Caso 5 — Modo offline com cache local:** desconectar a rede da VM após o cache populado e aplicar pacote já em cache; confirmar leitura válida a partir do cache sem falha de assinatura.
   - **Caso 6 — Proteção contra adulteração/retrocesso:** substituir temporariamente no servidor/proxy de teste o `root.json` por uma versão com `sequence` menor (mantendo assinatura válida antiga ou bytes alterados); confirmar falha fechada (`SequenceRollback` ou `InvalidSignature`), **sem** instalar do cache adulterado e com registro claro antes da reserva.
4. **Variáveis de desenvolvimento (exclusivas de build `DEBUG`):**
   - Em builds `DEBUG`, `CliComposition` aceita `WPN_CATALOG_DEV_BASEURL` (apenas `http://` em loopback: `localhost`, `127.0.0.1` ou `[::1]`) e `WPN_CATALOG_DEV_PUBKEY_FILE` (caminho para arquivo PEM público de teste) para apontar `winprovision` a um servidor HTTP local de desenvolvimento.
   - Em builds `Release`, essas variáveis e propriedades (`DevelopmentPublicKeyPem`, `AllowDevelopmentLoopbackHttp`) não existem no código compilado.

## Decisões do dono após a revisão (23/12/2026)

- **P2 resolvida:** `manifest-sync` fica em uma organização neutra nova. Manter a participação na organização privada;
  execuções e pushes de um repositório público mostram a conta que os fez, então usar uma conta sem ligação com o produto.
- **Primeira publicação:** pelo PC do dono, com o roteiro abaixo.

## Roteiro da primeira publicação (PowerShell 7, no PC do dono)

Gerar a chave uma única vez, fora de qualquer repositório, e guardar uma cópia segura:

```powershell
New-Item -ItemType Directory -Force "$HOME\catalog-keys"
```

```powershell
& "$env:ProgramFiles\Git\usr\bin\openssl.exe" genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$HOME\catalog-keys\signing.pem"
```

```powershell
& "$env:ProgramFiles\Git\usr\bin\openssl.exe" pkey -in "$HOME\catalog-keys\signing.pem" -pubout -out "$HOME\catalog-keys\signing.pub.pem"
```

Só `signing.pub.pem` vai para o app (`CatalogSignatureVerifier.ProductionPublicKeyPem`). A privada vai depois para o
secret `SIGNING_KEY`.

Baixar os manifestos:

```powershell
git -c core.longpaths=true clone --filter=blob:none --sparse --single-branch https://github.com/microsoft/winget-pkgs.git "$HOME\winget-pkgs"
```

```powershell
git -C "$HOME\winget-pkgs" -c core.longpaths=true sparse-checkout set manifests
```

Criar na Cloudflare um token de API do R2 com leitura e escrita só no bucket da CDN. Depois, na mesma janela:

```powershell
$env:R2_ENDPOINT = Read-Host "Endpoint S3 do R2"
$env:R2_BUCKET = Read-Host "Bucket"
$env:R2_ACCESS_KEY_ID = Read-Host "Access Key ID"
$env:R2_SECRET_ACCESS_KEY = Read-Host "Secret Access Key" -MaskInput
$env:R2_PREFIX = "v3"
$env:SIGNING_KEY = Get-Content -Raw "$HOME\catalog-keys\signing.pem"
Set-Location "$HOME\Documents\WinProvision_Store\manifest-sync"
```

Simular (lê o R2, não grava) e conferir as contagens:

```powershell
cargo run --release --locked -- sync --repo "$HOME\winget-pkgs" --overrides overrides --curated curated --dry-run
```

Publicar. Se interromper, rodar o mesmo comando de novo:

```powershell
cargo run --release --locked -- sync --repo "$HOME\winget-pkgs" --overrides overrides --curated curated
```

Ao terminar, fechar a janela para descartar as variáveis.

- **Repositório criado (23/12/2026):** `founders-sync/manifest-sync`, privado, com a branch `main` enviada pela conta já conectada.
- **Chave de produção (23/12/2026):** gerada no PC do dono, fora dos repositórios; a pública já está no app. Substitui a nota "chave pública de produção ainda vazia".
