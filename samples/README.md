# Perfis de exemplo

## `workstation-profile.json`

Perfil declarativo (`schemaVersion: 2`) de uma estação de trabalho. É **JSON puro**, sem comentários.

| Campo | Significado |
| :--- | :--- |
| `metadata.name` | Nome do perfil. |
| `system.longPaths` | Ativa caminhos longos no Windows. |
| `software.packages[]` | Programas a instalar. |
| `packages[].provider` | `winget`, `choco` ou `store`. |
| `packages[].id` | Identificador exato no provedor (ex.: `Git.Git`, `7zip`, `9N0DX20HK701`). |
| `packages[].scope` | Opcional: `user` ou `machine`. |

Para ver o que seria feito, sem alterar o computador:

```powershell
winprovision apply samples/workstation-profile.json --dry-run
```

Para os demais campos (tema, papel de parede, Office), consulte [Perfis de provisionamento](../docs/uso/provisionamento/perfis-de-provisionamento.md).
