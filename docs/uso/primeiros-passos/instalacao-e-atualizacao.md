# Instalação e atualização

O **WinProvision Store** funciona no **Windows 10 (1809 ou superior)** e no **Windows 11**, nas arquiteturas `x64` e `ARM64`.

> **Aviso sobre a versão `2.0.0`:** a versão `2.0.0` ainda **não foi publicada**. Até o lançamento oficial, apenas versões de teste (pré-releases), quando disponíveis, são publicadas na página de [Releases no GitHub](https://github.com/winprovision/WinProvision-Store/releases).

## Instalar

Você tem duas opções de instalador:

- **Instalador assistido (`Setup.exe`):** interface guiada em português e inglês. Instala em `%ProgramFiles%\WinProvision Store`, cria o atalho no Menu Iniciar e já deixa marcadas (na instalação interativa) as opções de **Adicionar ao PATH do sistema** e **Criar ícone na Área de Trabalho**.
- **Pacote MSI (`WinProvision.Store-<versão>-x64.msi`):** indicado para instalação silenciosa ou implantação em várias máquinas:
  ```powershell
  msiexec /i WinProvision.Store-2.0.0-x64.msi /qn /norestart
  ```

Depois de instalar, abra um **novo** terminal e confirme que o comando `winprovision` está disponível:

```powershell
winprovision --version
```

> Terminais abertos antes da instalação ainda não enxergam o novo `PATH`.

## Atualizar, reparar e desinstalar

- **Atualizar pela interface:** o aplicativo pode verificar e aplicar atualizações automaticamente (ou quando estiver ocioso) conforme configurado em **Configurações → Preferências gerais**. Você também pode clicar em **Verificar agora**.
- **Atualizar pela linha de comando:**
  ```powershell
  winprovision self-update --check
  winprovision self-update --apply
  ```
- **Reparar:** execute novamente o `Setup.exe` da mesma versão instalada para acessar **Reparar** e **Desinstalar**.
- **Desinstalar:** remova pelo próprio Windows em *Aplicativos instalados* (há uma única entrada para o aplicativo) ou execute o `Setup.exe`. A desinstalação remove os arquivos, a entrada no `PATH` e as tarefas agendadas criadas pelo aplicativo.

> Para gerar o instalador localmente a partir do código-fonte ou testar no Windows Sandbox, consulte [installer/README.md](../../../installer/README.md).

## Veja também

- [Interface e navegação](interface-e-navegacao.md)
- [Configurações](configuracoes.md)
- [Referência da CLI](../cli/referencia-cli.md)
