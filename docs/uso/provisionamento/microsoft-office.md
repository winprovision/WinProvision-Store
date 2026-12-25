# Microsoft Office (ODT)

O **WinProvision Store** permite escolher os aplicativos do Microsoft Office que você quer instalar, baixar os arquivos para uso sem internet, gerar o arquivo `configuration.xml`, ver o que já está instalado e remover o Office completamente usando a ferramenta oficial da Microsoft (*Office Deployment Tool — ODT*).

## Ativar na interface

1. Abra **Configurações → Extensões** e ative **Office**.
2. A página aparecerá no menu **Mais** (você pode clicar com o botão direito nela para fixar na barra lateral).

## Configurar, instalar e remover pela interface

Na tela principal do **Office**:

- **Aplicativos da suíte e produtos adicionais:** em **Aplicativos do `<produto>`**, marque apenas os aplicativos desejados (*Selecionar todos* / *Limpar*) e, se precisar, marque em **Produtos adicionais (Opcional)** as opções **Visio Professional 2024** ou **Project Professional 2024**.
- **Configuração da instalação:** defina **Canal de atualização**, **Arquitetura** (*64 bits (x64)* ou *32 bits (x86)*), **Idioma principal**, **Nível de exibição** (*Silencioso* ou *Mostrar o instalador*) e **Atualizações automáticas** (*Ativado* ou *Desativado*).
- **Neste computador (painel lateral):** mostra automaticamente o Office já instalado (produtos, versão, canal, arquitetura, idioma e aplicativos presentes), com botão **Verificar novamente** e seção **Manutenção** para **Remover Office** (com opção de **Limpeza completa** para casos em que sobram resíduos).
- **Opções avançadas** (3 abas):
  1. *Idiomas e versão:* *Idiomas adicionais*, *Versão* e *Migrar de 32 para 64 bits*.
  2. *Atualizações e comportamento:* *Caminho das atualizações (opcional)*, *Remover versões antigas (MSI)*, *Fechar aplicativos em execução* e *Fixar ícones na barra de tarefas*.
  3. *Licenciamento e ODT:* *Chave do produto (opcional)* (exibida mascarada), *Ativar automaticamente*, *Licenciamento de computador compartilhado*, status e **Abrir pasta** do ODT, **Atualizar ODT** e **Baixar offline**.
- **Prévia XML:** mostra o `configuration.xml` validado antes de instalar ou baixar (com a chave de produto mascarada), permitindo **Copiar XML** ou **Exportar XML**.

## Pela linha de comando

```powershell
# Verificar ou instalar o Office Deployment Tool (ODT)
winprovision office odt status
winprovision office odt install

# Exportar apenas o configuration.xml validado
winprovision office export-xml --product O365ProPlusRetail --lang pt-br --exclude Access,Publisher --out .\configuration.xml

# Baixar os arquivos de instalação para uma pasta offline ou rede local
winprovision office download --product O365ProPlusRetail --lang pt-br --channel Current --arch 64 --out D:\OfficeCache

# Instalar escolhendo as opções direto no comando
winprovision office install --product O365ProPlusRetail --add-product VisioPro2024Volume --lang pt-br --remove-msi --force-shutdown

# Instalar ou baixar usando um configuration.xml já pronto
winprovision office install --config .\configuration.xml
winprovision office download --config .\configuration.xml --out D:\OfficeCache

# Remover o Office (padrão ou limpeza completa com ferramenta oficial da Microsoft)
winprovision office uninstall
winprovision office uninstall --aggressive
```

### Opções úteis

As opções `--version`, `--migrate-arch`, `--display full|none`, `--pin-taskbar`, `--logging standard|off`, `--log-path`, `--shared-licensing`, `--auto-activate`, `--no-updates`, `--update-path` e `--target-version` funcionam em `install`, `download` e `export-xml`.

As opções `--odt-url` e `--odt-sha256` (ou as variáveis `WINPROVISION_ODT_URL` e `WINPROVISION_ODT_SHA256`) fixam a origem do ODT e valem **apenas em `install` e `download`** — o comando `export-xml` não baixa o ODT e recusa essas duas opções.

Para todas as opções, produtos e códigos de saída, consulte a [Referência da CLI](../cli/referencia-cli.md).

> Para detalhes técnicos sobre assinatura digital, validação XML e remoção em duas camadas, consulte [docs/desenvolvimento/office/odt-e-remocao.md](../../desenvolvimento/office/odt-e-remocao.md).

## Veja também

- [Perfis de provisionamento](perfis-de-provisionamento.md)
- [Referência da CLI](../cli/referencia-cli.md)
