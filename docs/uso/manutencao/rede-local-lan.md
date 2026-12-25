# Rede local (LAN)

O recurso de **LAN** permite enviar e receber arquivos (como instaladores, coleções e pacotes offline) entre computadores na mesma rede local, sem depender da internet. Ele vem **desativado por padrão**.

## Ativar na interface

1. Abra **Configurações → Extensões** e ative **LAN**.
2. A página aparecerá no menu **Mais** (clique com o botão direito para fixar na barra lateral).

## Usar pela interface

A tela tem **3 abas**: **Dispositivos**, **Recebidos** e **Transferências**.

- **Encontrar computadores:** clique em **Buscar dispositivos** ou adicione um **IP manual** (`ip:porta`). Marque dispositivos frequentes com estrela em **Favoritos**.
- **Este dispositivo:** mostra o nome exibido na rede, **IP local:**, **Porta:**, status (*Visível* / *Oculto*), o interruptor **Servidor ativo** e o botão **Abrir pasta de recebidos**.
- **Envio rápido:** arraste e solte arquivos ou pastas, ou use as opções para enviar **Arquivo**, **Pasta**, **Texto** ou **Colar** da área de transferência (**Enviar arquivo** / **Enviar** no cartão, com PIN opcional).
- **Baixar arquivo:** informe **Nome ou SHA-256 do arquivo** e clique em **Baixar**.
- **Receber arquivos?:** quando configurado para perguntar, o app mostra os arquivos e tamanhos antes de **Aceitar** ou **Recusar**. Coleções recebidas (`.ubundle`, `.json` ou `.yaml`) oferecem o botão **Importar** direto para a **Coleção de pacotes**.
- **Configurações da LAN:** aba *Recebimento* (**Pasta de destino**, **Perguntar antes de receber arquivos**, **Exigir PIN** protegido pelo Windows) e aba *Rede* (**Nome do dispositivo**, **Porta**, **Ligar o servidor ao abrir o aplicativo**).

## Pela linha de comando

```powershell
# Procurar dispositivos na rede local (leva cerca de 3 segundos)
winprovision lan peers

# Iniciar servidor local (porta padrão 53317; Ctrl+C encerra)
winprovision lan serve --dir .\cache-instaladores --port 53317 --pin 4821

# Enviar um arquivo ou pasta para outro computador
winprovision lan send .\estacao-offline.zip --to 192.168.1.25 --pin 4821

# Baixar um arquivo de outro computador
winprovision lan pull estacao-offline.zip --from 192.168.1.10 --out .\downloads
```

Para consultar computadores da rede local antes da internet nos downloads da CLI, ative:

```powershell
winprovision config set lan.enabled true
```

Todos os arquivos enviados e baixados passam por conferência automática de integridade antes de serem aceitos. Para todas as opções, consulte a [Referência da CLI](../cli/referencia-cli.md).

> Para detalhes técnicos do protocolo e segurança, consulte [docs/desenvolvimento/extensoes/distribuicao-lan.md](../../desenvolvimento/extensoes/distribuicao-lan.md).

## Veja também

- [Pacotes offline](../pacotes/pacotes-offline.md)
- [Coleção de pacotes](../pacotes/colecoes.md)
