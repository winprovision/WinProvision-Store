# Conta GitHub

Conectar uma conta do **GitHub** é totalmente opcional. Todos os recursos locais de pacotes, coleções, provisionamento e Office funcionam sem login.

## O que a conta libera

- **Backup em até 3 Gists secretos** com suas listas de pacotes e configurações ([Backup e sincronização](../manutencao/backup-e-sincronizacao.md)).
- **Sincronização automática na nuvem privada** (`winprovision-data`) para perfis de provisionamento, papéis de parede, coleções e Office *(interface gráfica)*.
- **Clonar repositórios da sua conta** (públicos e privados) na extensão [Repositórios Git](../extensoes/repositorios-git.md).

## Como entrar

### Pela interface

1. Clique no botão circular **Conta** no rodapé da barra lateral.
2. Inicie o login: o app mostra um **código de uso único** (com botão **Copiar**) e abre `github.com/login/device` no navegador.
3. Confirme o código no navegador. Não é necessário criar nem colar tokens manuais.
4. A sessão fica salva apenas para o seu usuário do Windows, protegida pelo próprio sistema.

### Pela linha de comando

```powershell
winprovision backup gist login
winprovision backup gist status
```

## Como sair

Use **Sair da conta** na tela **Conta** (ou `winprovision backup gist logout`). Sair remove o acesso salvo neste computador e interrompe a sincronização, mas **não apaga** os Gists nem o repositório privado `winprovision-data` que já existam no seu GitHub.

## Veja também

- [Backup e sincronização](../manutencao/backup-e-sincronizacao.md)
- [Política de Privacidade](../../../PRIVACY.md)
