# CatalogV3E2E Fixture

Árvore estática de catálogo v3 gerada pelo binário release de `manifest-sync` a partir das fixtures sintéticas em `manifest-sync/tests/fixtures/e2e/manifests/`, assinada com a chave **exclusiva de teste** `test-only-private.pem`.

## Como regenerar a partir do `manifest-sync`

Em um diretório temporário fora dos repositórios (ex.: `<temp>\e2e-repo` e `<temp>\e2e-out`):

```powershell
# 1. Preparar repositório git temporário com as fixtures E2E
New-Item -ItemType Directory -Force -Path "<temp>\e2e-repo\manifests" | Out-Null
Copy-Item -Recurse -Force "<manifest-sync>\tests\fixtures\e2e\manifests\*" "<temp>\e2e-repo\manifests"
git -C "<temp>\e2e-repo" init
git -C "<temp>\e2e-repo" config user.name "manifest-sync"
git -C "<temp>\e2e-repo" config user.email "noreply@example.invalid"
git -C "<temp>\e2e-repo" add -A
git -C "<temp>\e2e-repo" commit -m "e2e fixture manifests"

# 2. Gerar catálogo assinado passando SIGNING_KEY somente via variável de ambiente
$env:SIGNING_KEY = Get-Content -Raw "<manifest-sync>\tests\fixtures\v3\keys\test-only-private.pem"
cargo run --release -- sync --repo "<temp>\e2e-repo" --output-dir "<temp>\e2e-out" --full --generated-utc 2026-12-23T12:00:00Z --sequence 1
Remove-Item Env:SIGNING_KEY

# 3. Copiar a raiz servida (<temp>\e2e-out\v3\winget\*) para esta pasta
Copy-Item -Recurse -Force "<temp>\e2e-out\v3\winget\*" "<WinProvision.Next>\tests\WinProvision.Providers.Tests\Fixtures\CatalogV3E2E\"
```
