# 44 — Pendências e decisões do catálogo v3 (BLOCOS 404–414)

Registro de ambiguidades, desvios e decisões técnicas tomadas durante a execução dos blocos 404–414
([42-PLANO-CATALOGO-R2-V3.md](42-PLANO-CATALOGO-R2-V3.md) e [43-BLOCOS-CATALOGO-R2-V3.md](43-BLOCOS-CATALOGO-R2-V3.md)).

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

## Roteiro de teste em VM (BLOCO-414)

*(Será preenchido no BLOCO-414.)*
