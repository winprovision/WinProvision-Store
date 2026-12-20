# Instalador MSI (WiX 5)

Projeto em `WinProvision.Installer/`. Instalação por máquina em `%ProgramFiles%\WinProvision Store`,
com a GUI, a CLI `winprovision` e `Tools/` na mesma pasta.

## CLI no PATH

A pasta de instalação entra no `PATH` do sistema pelo elemento `<Environment>` do MSI
(`Permanent="no"`): a desinstalação remove a entrada e a atualização não a duplica.

Verificação, em um terminal **novo** (terminais já abertos mantêm o `PATH` antigo):

```powershell
where.exe winprovision
```

```powershell
winprovision --version
```

No `FirstLogon` do `autounattend.xml`, o processo pode ter herdado o `PATH` anterior à instalação; se o MSI
for instalado na mesma sessão, use o caminho completo `%ProgramFiles%\WinProvision Store\winprovision.exe`.
