# Privacidade — WinProvision Store

Esta política descreve como o aplicativo desktop (Avalonia 12) e a CLI `winprovision` do **WinProvision Store** tratam dados locais e comunicações de rede.

## Sem telemetria nem publicidade

O **WinProvision Store** não possui telemetria, rastreamento de uso nem publicidade. O cliente não envia automaticamente seu inventário de aplicativos, preferências ou logs para o mantenedor.

## Dados armazenados localmente

| Categoria | Local / Armazenamento | Finalidade |
| --- | --- | --- |
| Inventário de pacotes | Leitura local do sistema e dos provedores | Exibir aplicativos instalados, detectar atualizações e reconciliar entradas Windows (ARP/MSIX) |
| Preferências e configurações | `%LOCALAPPDATA%\WinProvision` | Persistir opções do aplicativo, provedores, tema, idioma, extensões e regras de atualização ignoradas |
| Logs e histórico de operações | `%LOCALAPPDATA%\WinProvision` | Acompanhar execuções, exibir resultados e apoiar diagnóstico local |
| Cache de ícones e downloads | `%LOCALAPPDATA%\WinProvision` (ou pasta escolhida pelo usuário) | Reduzir consultas repetidas e preparar instalações/mídias solicitadas |
| Tokens OAuth do GitHub e segredos de proxy | Cofre local protegido com Windows DPAPI | Manter a sessão opcional do GitHub e credenciais de proxy vinculadas à conta do usuário |

Logs e históricos podem conter nomes de pacotes, identificadores, caminhos e saídas de instaladores. O `LogSanitizer` oculta padrões comuns de segredos e caminhos de perfil, mas revise sempre os arquivos antes de compartilhá-los manualmente.

## Serviços externos opcionais ou sob demanda

As comunicações de rede ocorrem apenas para atender às funções que você abrir, configurar ou executar pela GUI/CLI:

- **Provedores de pacotes:** **WinGet**, **Microsoft Store**, **Chocolatey** e **PowerShell Gallery** (PowerShell 5.1 / 7) recebem consultas de busca, versões, metadados e downloads solicitados.
- **Catálogo WinProvision:** quando consultado ou habilitado, acessa `https://cdn.winprovisionstore.com.br/v3/winget/` para metadados assinados de pacotes e instaladores.
- **Installer Packages:** quando você adiciona fontes de rede ou HTTPS em **Installer Packages**, o aplicativo acessa exclusivamente os endereços configurados por você para ler `index.json`, manifestos e instaladores `.exe`/`.msi`.
- **Microsoft Office Deployment Tool (ODT):** baixado e consultado sob demanda ao utilizar o módulo de instalação ou configuração do Microsoft Office.
- **GitHub OAuth, Backup em Gist e Sync privado:** utilizados **somente quando você faz login** via GitHub OAuth Device Flow. Quando habilitados, o cliente acessa a API do GitHub para autenticação, backup em **Gist secreto** e sincronização opcional no repositório privado `winprovision-data`. Esses conteúdos não possuem criptografia ponta a ponta adicional além do HTTPS e dos controles de acesso da sua conta do GitHub; não armazene senhas ou segredos pessoais em perfis ou coleções.
- **Instalador para a mídia:** ao gerar uma mídia com o que está nas abas do Provisionamento, sem um MSI escolhido, o aplicativo consulta a release oficial no GitHub e baixa o instalador, sem login. No modo offline, os pacotes da coleção são baixados dos gerenciadores ao gerar a mídia.
- **Distribuição LAN local (LocalSend v2):** **desligada por padrão**. Quando ativada pelo usuário, anuncia presença via UDP multicast e transfere arquivos exclusivamente na rede local (LAN).

Cada serviço externo recebe os dados técnicos inerentes à conexão HTTP/HTTPS (como endereço IP, recurso solicitado e cabeçalhos) e aplica suas próprias políticas de retenção e privacidade.

## Controle, exclusão e retenção

- Você pode usar os recursos locais sem conectar uma conta do GitHub e manter a distribuição LAN desativada.
- Desconectar a conta remove os tokens locais protegidos por DPAPI e interrompe a sincronização pelo aplicativo, mas não apaga automaticamente Gists ou o repositório privado `winprovision-data` já criados no GitHub.
- Caches, logs e preferências em `%LOCALAPPDATA%\WinProvision` permanecem até serem limpos ou removidos por você.

## Contato e segurança

Para questões sensíveis ou relato privado de vulnerabilidades, siga as instruções em [SECURITY.md](.github/SECURITY.md).
