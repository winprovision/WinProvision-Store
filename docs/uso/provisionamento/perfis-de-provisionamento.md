# Perfis de provisionamento

O recurso de **Provisionamento** permite montar um perfil com seus programas, ajustes do Windows, aparência e configuração do Microsoft Office para aplicar no computador atual ou levar em uma instalação limpa do Windows.

## Ativar na interface

1. Abra **Configurações → Extensões** e ative **Provisionamento**.
2. A página aparecerá no menu **Mais** (você pode clicar com o botão direito nela para fixar na barra lateral) ou pelo atalho `Ctrl+5`.

## O assistente em 6 etapas

O editor guia todas as escolhas em sequência:

1. **Perfis:** use **+ Novo perfil**, **Importar JSON**, **Editar perfil** (no menu de contexto) ou **Excluir perfil** (enviado para a Lixeira do Windows). Quando conectado à sua conta GitHub, você também pode sincronizar perfis pelo cartão **Sincronização na nuvem** (**Nuvem privada**, botão **Sincronizar agora**).
2. **Instalação:** configura o arquivo de resposta da instalação do Windows (veja [Instalação automatizada do Windows](instalacao-automatizada-windows.md)).
3. **Sistema e Privacidade:** reúne opções de privacidade, **Remover bloatware** (*Recomendado* ou **Gerenciar lista**), plano de energia, DNS, **Caminhos longos (Long Paths)**, **Scripts do PowerShell**, tempos de tela e suspensão, data/hora, informações do fabricante, limpeza de arquivos temporários, **Armazenamento** (desativar nomes curtos 8.3 e arquivo de paginação, aplicados no `specialize`), Windows Terminal, variáveis de ambiente, associações de arquivos e unidades de rede (sem salvar senhas).
4. **Personalização:** ajusta tema (**Claro**, **Escuro** ou **Sistema**), cor de destaque, transparência, papel de parede (galeria, **Arquivo local** ou **Slideshow (múltiplos)**, com opção **Bloquear alteração**), **Barra de tarefas** e **Explorador de Arquivos**, com **Prévia da área de trabalho** ao vivo.
5. **Software e Office:** escolhe os aplicativos que serão instalados (ou importa de uma coleção) e permite configurar o Microsoft Office para o perfil.
6. **Revisar e Aplicar:** mostra a lista de prontidão com cartões clicáveis para voltar a qualquer etapa e os botões finais:
   - **Aplicar neste PC agora** (pode ser cancelado em andamento).
   - **Exportar `autounattend.xml`**, **Preparar pendrive / pasta zero-touch** e **Gerar ISO (`unattend.iso`)**.
   - **Exportar perfil (JSON)** e **Copiar comando FirstLogon**.
   - Atalhos para **Ver histórico** e **Ver logs** da execução.

## Segurança ao compartilhar perfis

Para que você possa salvar e compartilhar perfis com segurança, o arquivo JSON **não guarda** senhas de usuário ou de rede, chaves de produto, tokens nem imagens embutidas.

## Pela linha de comando

```powershell
# Conferir se um perfil está válido antes de aplicar
winprovision profile validate .\perfil.json

# Simular o que seria alterado neste computador (não muda nada)
winprovision apply .\perfil.json --dry-run

# Aplicar um perfil local ou salvo em Gist do GitHub
winprovision apply .\perfil.json
winprovision apply gist:0123456789abcdef0123456789abcdef
```

Programas já instalados são pulados automaticamente durante a execução.

O perfil **não vai dentro** do `autounattend.xml`: no primeiro logon o arquivo aplica só a pasta `WinProvision\App\` (veja [instalação automatizada](instalacao-automatizada-windows.md#primeiro-logon)).

### Receitas por fase (somente CLI)

Para scripts leves divididos entre a etapa de sistema e o primeiro logon do usuário, a CLI também aceita receitas antigas de formato simples (veja o exemplo em [samples/README.md](../../../samples/README.md)):

```powershell
winprovision apply samples/workstation-profile.json --phase setup-complete
winprovision apply C:\ProgramData\WinProvision\Pending\first-logon.json --phase first-logon
```

> Para detalhes técnicos sobre formatos de arquivo e segurança, consulte [docs/desenvolvimento/provisionamento/perfis-e-fases.md](../../desenvolvimento/provisionamento/perfis-e-fases.md).

## Veja também

- [Instalação automatizada do Windows (`autounattend.xml`)](instalacao-automatizada-windows.md)
- [Microsoft Office (ODT)](microsoft-office.md)
- [Coleção de pacotes](../pacotes/colecoes.md)
- [Referência da CLI](../cli/referencia-cli.md)
