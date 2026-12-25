# Instalador (WiX 5)

Projeto em `WinProvision.Installer/` para gerar o instalador oficial do **WinProvision Store** com **WiX Toolset 5**. A instalação por máquina é gravada em `%ProgramFiles%\WinProvision Store`, reunindo a interface desktop (`WinProvision.Gui.exe`), a CLI (`winprovision.exe`) e a pasta `Tools/` no mesmo diretório.

Para o guia completo de compilação, NativeAOT, assinatura, release e publicação, consulte [docs/desenvolvimento/compilacao-e-distribuicao.md](../docs/desenvolvimento/compilacao-e-distribuicao.md).

## CLI no `PATH`

A pasta de instalação é adicionada ao `PATH` do sistema pelo elemento `<Environment>` do MSI (`Permanent="no"`): a desinstalação remove a entrada e atualizações não a duplicam.

Verificação em um terminal **novo** (terminais abertos antes da instalação mantêm o `PATH` anterior):

```powershell
where.exe winprovision
winprovision --version
```

No `FirstLogon` do `autounattend.xml`, o processo pode herdar o `PATH` anterior à instalação; se o MSI for instalado na mesma sessão, utilize o caminho completo `%ProgramFiles%\WinProvision Store\winprovision.exe`.

## Gerar o MSI

Requer **.NET SDK 10** e as ferramentas C++ do Visual Studio (**NativeAOT**). Os pacotes do WiX vêm do NuGet (`WixToolset.Sdk`), sem necessidade de instalação separada.

```powershell
pwsh -File installer/build-msi.ps1 -Version 2.0.0
```

Saída em `installer/artifacts/`: o instalador `.msi`, o arquivo `.sha256` e o `WinProvision.wsb`.

## Gerar o instalador WiX Burn (interface Avalonia)

O projeto `WinProvision.Bundle/` empacota o MSI e a interface Avalonia (`WinProvision.Setup.Ui/`) em um único executável `WinProvision.Store-<versão>-x64-Setup.exe`, sem exibir logs técnicos na tela e sem abrir o aplicativo ao concluir. Na instalação interativa, as opções **Adicionar ao PATH do sistema** (`ADDTOPATH`) e **Criar ícone na Área de Trabalho** (`DesktopShortcutFeature`) vêm marcadas por padrão.

```powershell
pwsh -File installer/build-bundle.ps1 -Version 2.0.0
```

Para reaproveitar um MSI já gerado em `installer/artifacts/` ao iterar na interface:

```powershell
pwsh -File installer/build-bundle.ps1 -Version 2.0.0 -SkipMsiBuild
```

Saída em `installer/artifacts/`: `WinProvision.Store-<versão>-x64-Setup.exe` e o arquivo `.sha256`.

### Uso silencioso (`SetupComplete.cmd`, `FirstLogonCommands`, WinGet e scripts)

- **MSI (recomendado para WinGet, GPO e `SetupComplete.cmd`)**:
  ```powershell
  msiexec /i WinProvision.Store-2.0.0-x64.msi /qn /norestart
  ```
  Propriedades suportadas: `INSTALLFOLDER="C:\..."`, `ADDTOPATH=0|1` (padrão `1`), `ADDLOCAL=Main,DesktopShortcutFeature`.
- **Setup WiX Burn (`.exe`)**:
  ```powershell
  WinProvision.Store-2.0.0-x64-Setup.exe /quiet /norestart
  ```
  Argumentos opcionais: `InstallFolder="C:\..."`, `AddToPath=0|1` (padrão `1`), `DesktopShortcut=0|1` (padrão `0` em `/quiet` e `/passive`; `1` na instalação interativa).
- O `Setup.exe` não aparece em "Aplicativos instalados": o único registro é o do MSI, por onde o Windows desinstala e a autoatualização atualiza. Executar o `Setup.exe` sobre a mesma compilação já instalada oferece **Reparar** e **Desinstalar**. `Setup.exe /uninstall` chama o `msiexec /x`; com `/quiet`, rode em um prompt elevado.
- A interface do `Setup.exe` segue o idioma do Windows: português ou, nos demais, inglês.
- Em atualizações e reparos, o MSI e o Burn preservam a pasta de instalação, a opção de `PATH` e o estado do atalho na Área de Trabalho, encerram o `WinProvision.Gui.exe` (inclusive na bandeja) de forma limpa e bloqueiam downgrades (`1638`).
- Códigos de saída: `0` sucesso, `1602` cancelado, `1638` versão mais nova já instalada. Em `/passive`, uma falha fecha a janela em vez de esperar um clique.

## Smoke test automático

Abra `installer/artifacts/WinProvision.SmokeTest.wsb` (gerado pelo `build-msi.ps1`; o arquivo em `installer/sandbox/` é apenas o modelo). O Windows Sandbox instala, valida e desinstala o MSI automaticamente e grava `result.json`, `summary.txt` e os logs em `installer/artifacts/wsb-results/`. Os resultados são preservados entre builds do MSI.

## Teste do `Setup.exe`

Abra `installer/artifacts/WinProvision.SetupTest.wsb` (gerado pelo `build-bundle.ps1`). O Sandbox instala em silêncio e em `/passive`, repara, desinstala pelo `Setup.exe` e pelo Windows e confere que há uma só entrada em "Aplicativos instalados". O resultado fica em `installer/artifacts/wsb-results/setup/setup-result.txt`, com os logs do Burn.

## Teste amplo da CLI e do provisionamento

Abra `installer/artifacts/WinProvision.CliTest.wsb`. O Sandbox instala o MSI, exercita os comandos da CLI, aplica perfis, verifica os efeitos no Windows e testa os provedores de pacotes (requer acesso à rede). Os resultados ficam em `installer/artifacts/wsb-results/cli/`: `summary.txt`, `result.json` e um log por comando.

## Testar manualmente no Windows Sandbox ou VM

Abra `installer/artifacts/WinProvision.wsb` e execute o MSI dentro do ambiente isolado:

- [ ] Instala sem erros em um Windows limpo.
- [ ] `winprovision --help` funciona em um **novo** terminal sem informar caminho completo.
- [ ] O atalho do Menu Iniciar abre o **WinProvision Store**.
- [ ] A desinstalação remove os arquivos e a entrada do `PATH`.
