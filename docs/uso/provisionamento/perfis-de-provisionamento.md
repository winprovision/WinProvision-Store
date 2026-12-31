# Perfis de provisionamento

A página **Unattend** permite montar um perfil com ajustes do Windows e aparência para aplicar no computador atual, além de gerar o `autounattend.xml`. Programas e Microsoft Office não entram no perfil: eles são da [coleção de pacotes](../pacotes/colecoes.md) e do `office.xml` gerado na [página Office](microsoft-office.md).

## Abrir na interface

**Unattend** fica na barra lateral, entre **WinPE** e **App**, e abre também pelo atalho `Ctrl+5`.

## O assistente em 5 etapas

O editor guia todas as escolhas em sequência:

1. **Perfis:** use **+ Novo perfil**, **Importar JSON**, **Editar perfil** (no menu de contexto) ou **Excluir perfil** (enviado para a Lixeira do Windows). Quando conectado à sua conta GitHub, você também pode sincronizar perfis pelo cartão **Sincronização na nuvem** (**Nuvem privada**, botão **Sincronizar agora**).
2. **Instalação:** configura o arquivo de resposta da instalação do Windows (veja [Instalação automatizada do Windows](instalacao-automatizada-windows.md)).
3. **Sistema e Privacidade:** reúne opções de privacidade, **Remover bloatware** (*Recomendado* ou **Gerenciar lista**), plano de energia, DNS, **Caminhos longos (Long Paths)**, **Scripts do PowerShell**, tempos de tela e suspensão, data/hora, informações do fabricante, **Ajustes do Windows no perfil** (**Ajustes do Windows** e **Remover bloatware**, gravados no perfil), **Armazenamento** (desativar nomes curtos 8.3 e arquivo de paginação, aplicados no `specialize`), Windows Terminal, variáveis de ambiente, associações de arquivos e unidades de rede (sem salvar senhas).
4. **Personalização:** ajusta tema (**Claro**, **Escuro** ou **Sistema**), cor de destaque, transparência, papel de parede (galeria, **Arquivo local** ou **Slideshow (múltiplos)**, com opção **Bloquear alteração**), **Barra de tarefas**, **Explorador de Arquivos** e **Tela de bloqueio** (imagem e desligar dicas e anúncios), com **Prévia da área de trabalho** ao vivo.
5. **Revisar e Aplicar:** mostra a lista de prontidão com cartões clicáveis para voltar a qualquer etapa e os botões finais:
   - **Aplicar neste PC agora** (pode ser cancelado em andamento).
   - **Exportar `autounattend.xml`**.
   - **Exportar perfil (JSON)** e **Copiar comando FirstLogon**.
   - Atalhos para **Ver histórico** e **Ver logs** da execução.

## O que o perfil ainda não aplica

A imagem e as dicas da **Tela de bloqueio**, os **Ajustes do Windows** e os aplicativos de **Remover bloatware** do perfil são gravados, mas ainda não são aplicados: a execução os lista como etapas puladas, com aviso, e nada muda no Windows. As escolhas do `autounattend.xml` na mesma página são independentes.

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

Perfis de versões anteriores (`schemaVersion` 1 ou 2) não são lidos e precisam ser recriados (o arquivo não é apagado). Para instalar programas, use `winprovision collection apply`.

O perfil **não vai dentro** do `autounattend.xml`: no primeiro logon o arquivo aplica só a pasta `WinProvision\App\` (veja [instalação automatizada](instalacao-automatizada-windows.md#primeiro-logon)).

> Para detalhes técnicos sobre formatos de arquivo e segurança, consulte [docs/desenvolvimento/provisionamento/perfis-e-fases.md](../../desenvolvimento/provisionamento/perfis-e-fases.md).

## Veja também

- [Instalação automatizada do Windows (`autounattend.xml`)](instalacao-automatizada-windows.md)
- [Microsoft Office (ODT)](microsoft-office.md)
- [Coleção de pacotes](../pacotes/colecoes.md)
- [Referência da CLI](../cli/referencia-cli.md)
