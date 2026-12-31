# Perfis de exemplo

## `workstation-profile.json`

Perfil declarativo (`schemaVersion: 3`) com ajustes do Windows. É **JSON puro**, sem comentários. Programas e Office não entram no perfil: use uma [coleção de pacotes](../docs/uso/pacotes/colecoes.md).

| Campo | Significado |
| :--- | :--- |
| `metadata.name` | Nome do perfil. |
| `system.longPaths` | Ativa caminhos longos no Windows. |

Para ver o que seria feito, sem alterar o computador:

```powershell
winprovision apply samples/workstation-profile.json --dry-run
```

Para os demais campos (tema, papel de parede, barra de tarefas, tela de bloqueio, ajustes e aplicativos a remover), consulte [Perfis de provisionamento](../docs/uso/provisionamento/perfis-de-provisionamento.md).
