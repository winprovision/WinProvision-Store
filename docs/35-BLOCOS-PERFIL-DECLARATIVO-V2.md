# BLOCOS 305–308 — Perfil declarativo v2 (`schemaVersion: 2`)

> O perfil declarativo (`winprovision apply <perfil>` sem `--phase`) passa a ter seções agrupadas.
> A versão 1 (plana) nunca foi usada em produção e **não é lida** (sem migrador). A receita legada de
> `--phase` (`tweaks`/`appxCleanup`/`office`) continua com `schemaVersion: 1`.

## Estrutura

```json
{
  "schemaVersion": 2,
  "metadata": { "name": "...", "description": "...", "updatedAtUtc": "..." },
  "appearance": { "theme": {}, "wallpaper": {}, "taskbar": {} },
  "system": {
    "explorer": {}, "powerPlan": "HighPerformance", "dns": { "preset": "Cloudflare" },
    "longPaths": true, "powerShellExecutionPolicy": "RemoteSigned", "terminal": {},
    "environmentVariables": [], "fileAssociations": [], "networkDrives": []
  },
  "software": { "packages": [], "office": {} }
}
```

- Grupos ausentes ou `null` equivalem a grupos vazios; campo ausente não altera o Windows.
- Chave desconhecida é recusada (`UnmappedMemberHandling = Disallow`).
- Fora do JSON: senhas, chave de produto/`PIDKEY`, tokens, imagens em Base64, dados da máquina
  (hostname, SID, caminhos absolutos locais) e qualquer campo que execute script.

## Blocos

- **BLOCO-305** — schema v2 agrupado (modelo, validador, runner, GUI e testes).
- **BLOCO-306** — `software.office` (uma fonte: `configurationFile` OU parâmetros declarativos).
- **BLOCO-307** — `ProfileFormatDetector` (v1 = receita `--phase`, v2 = declarativo) e `apply --phase` falha se a receita for vazia.
- **BLOCO-308** — FirstLogon sempre chama `winprovision apply $recipe`; log em UTF-8 sem `NativeCommandError` nem CLIXML.
