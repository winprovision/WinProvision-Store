# Windows Update e Drivers (`Extensions.WindowsUpdate`, `Extensions.Drivers`)

Ambos os módulos (compostos apenas na interface gráfica) integram-se diretamente ao **Windows Update Agent (WUA)** nativo do Windows para varredura, listagem, download e instalação de atualizações do sistema operacional e drivers recomendados, sem depender de agentes de terceiros.

- **`Extensions.WindowsUpdate` (`SystemUpdatesExtension`)**: lista e instala atualizações de software/sistema (não-driver) oferecidas pelo Windows Update, sob demanda.
- **`Extensions.Drivers` (`DriverUpdatesExtension`)**: combina consulta de atualizações de driver via Windows Update (com enriquecimento de dispositivo PnP), inventário de drivers OEM instalados (`oem*.inf`) e reversão de driver (`DiRollbackDriver`).

## Referências

- [Guia de uso — Windows Update](../../uso/extensoes/windows-update.md)
- [Guia de uso — Drivers](../../uso/extensoes/drivers.md)
- [Arquitetura](../arquitetura.md)
