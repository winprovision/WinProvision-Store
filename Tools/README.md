# Pasta `Tools/` — Utilitários Externos e Licenciamento

Esta pasta armazena ferramentas externas confiáveis utilizadas pelo **WinProvision Store** para tarefas especializadas de elevação, downloads, extração e interoperabilidade com o WinGet.

## Ferramentas incluídas

| Subpasta | Utilitário / Versão | Licença | Modo | Finalidade |
| :--- | :--- | :--- | :--- | :--- |
| `7zip-extra/` | `7zr.exe` `24.09` | Domínio Público / BSD / LGPL-2.1+ | `out-of-process` | Extração leve de arquivos `.7z` e pacotes compactados |
| `aria2/` | `aria2c.exe` `1.37.0` | GPL-2.0-or-later | `out-of-process` | Downloads multi-conexão resilientes com verificação de integridade |
| `gsudo/` | `WinProvision Elevator.exe` `2.6.1.2` | MIT | `out-of-process` | Elevação UAC controlada com cache temporário de sessão |
| `pinget/` | `pinget.exe` `0.15.0` (`x64` e `ARM64`) | MIT | `out-of-process` | Cliente WinGet portátil sem dependência de registro MSIX de usuário (uso em `NT AUTHORITY\SYSTEM` no `SetupComplete`) |
| `winget-com/` | `Microsoft.Management.Deployment.InProc.dll` e `WindowsPackageManager.dll` `1.29.380` | MIT | `pinvoke-mit` | Motor in-process do WinGet carregado para a API COM |
| `winget-interop/` | `winrtact.dll` `1.29.380` (`x64` e `ARM64`) | MIT | `pinvoke-mit` | Ativação COM manual assinada pela Microsoft para o WinGet |

Detalhes de atribuição, URLs de origem, hashes e textos legais estão registrados em [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

## Regras obrigatórias para qualquer ferramenta em `Tools/`

1. **Uma subpasta por ferramenta:** `Tools/<nome-da-ferramenta>/`.
2. **Conteúdo obrigatório de cada subpasta:**
   - Binários separados por arquitetura quando aplicável (`win-x64/`, `win-arm64/`).
   - `LICENSE` ou `LICENSE.txt` original e integral do projeto de origem.
   - `tool.json` com metadados auditáveis: `name`, `version`, `license`, `homepage`, `sourceUrl`, `invocationMode` (`out-of-process` ou `pinvoke-mit`), `binaries` e `sha256` por arquitetura.
3. **Conformidade com a licença MIT do projeto:**
   - Bibliotecas carregadas no mesmo processo (`P/Invoke` / `DLL`) **devem** possuir licença permissiva compatível com MIT (ex.: MIT, Apache-2.0, BSD, Zlib).
   - Utilitários sob licenças copyleft (ex.: `aria2c.exe` sob GPL-2.0 ou `7zr.exe` sob LGPL-2.1+) **só** podem ser incluídos como binários standalone **não modificados**, isolados em sua subpasta, invocados estritamente via processo externo (`ProcessRunner`), mantendo sua licença integral e a URL exata do código-fonte em `tool.json` e [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).
4. **Verificação de integridade SHA-256:**
   - Os hashes declarados em `tool.json` são espelhados em `src/Foundation/WinProvision.Core/Tools/ToolPins.cs` e validados tanto em tempo de execução (antes de executar qualquer utilitário) quanto pela auditoria `scripts/ci/Check-Repository.ps1`.
