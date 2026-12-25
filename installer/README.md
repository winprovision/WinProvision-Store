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

## Gerar o MSI

Requer .NET SDK 10 e as ferramentas C++ do Visual Studio (NativeAOT). O WiX vem do NuGet
(`WixToolset.Sdk`), sem instalação separada.

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0
```

Saída em `installer/artifacts/`: o MSI, o `.sha256` e o `WinProvision.wsb`.

## Smoke test automático

Abra `installer/artifacts/WinProvision.SmokeTest.wsb` (gerado pelo `build-msi.ps1`; o arquivo em `installer/sandbox/`
é só o modelo). O Sandbox instala, verifica e desinstala o MSI sozinho, e grava `result.json`, `summary.txt`
e os logs em `installer/artifacts/wsb-results/`. Os resultados sobrevivem a um novo build do MSI.

## Teste amplo da CLI e do provisionamento

Abra `installer/artifacts/WinProvision.CliTest.wsb`. Instala o MSI, exercita os comandos da CLI, aplica perfis,
confere os efeitos no Windows e testa os motores de pacotes (precisa de rede; leva alguns minutos).
Resultados em `installer/artifacts/wsb-results/cli/`: `summary.txt`, `result.json` e um log por comando.

## Testar no Windows Sandbox ou VM

Abra `installer/artifacts/WinProvision.wsb` e execute o MSI dentro do Sandbox.

- [ ] Instala sem erros em Windows limpo.
- [ ] `winprovision --help` funciona em um **novo** terminal sem caminho completo.
- [ ] O atalho do Menu Iniciar abre o WinProvision Store.
- [ ] Desinstalar remove os arquivos e a entrada do `PATH`.
