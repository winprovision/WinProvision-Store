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

## Pendências técnicas e itens não executados

*(Será atualizado ao longo dos blocos 404–414.)*

## Roteiro de teste em VM (BLOCO-414)

*(Será preenchido no BLOCO-414.)*
