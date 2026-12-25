# 20 — Blocos: Página Exclusiva "Conta" (GitHub OAuth)

Objetivo: criar/refinar a página dedicada **Conta** seguindo fielmente os três mockups em `C:\Users\Gabriel\Documents\Imagens\Login`, mantendo a seção **Backups** separada em seu próprio lugar (sem misturar responsabilidades).

Referências visuais:
- `C:\Users\Gabriel\Documents\Imagens\Login\login-desconectado.jpg`
- `C:\Users\Gabriel\Documents\Imagens\Login\login-device-flow.jpg`
- `C:\Users\Gabriel\Documents\Imagens\Login\login-conectado.jpg`

---

## BLOCO-235 — Separação de Rotas/Seções e Shell da Página "Conta"

**Escopo:**
- Garantir que a página **Conta** seja exclusiva de autenticação GitHub (sem controles de backup em Gist dentro dela; backups permanecem na seção própria).
- Estruturar cabeçalho `< Conta` e card centralizado seguindo o espaçamento e a hierarquia escura dos mockups.
- Reutilizar `IGitHubAuthService` já existente via DI, sem acoplamento com `IGistBackupService`.
- Adicionar/revisar chaves de idioma nos arquivos `Languages/` (zero strings hardcoded).

**Critério de aceite:**
- Página abre limpa, sem duplicar UI de backups.
- `dotnet test WinProvision.Next.slnx` passa.

---

## BLOCO-236 — Estados Desconectado e Device Flow (fiel aos mockups)

**Escopo:**
- **Estado desconectado** (`login-desconectado.jpg`):
  - Ícone do GitHub, título **Entrar com GitHub**, subtítulo curto.
  - Caixa de resumo com os 3 itens reais:
    - Perfil básico (nome e usuário)
    - Acesso a Gists secretos (backup) — refletindo exatamente os escopos reais solicitados (sem citar `repo` se não estiver no escopo)
    - Token protegido localmente (Windows DPAPI)
  - Botão primário **Continuar com GitHub** e ação secundária **Continuar sem conta**.
- **Estado Device Flow** (`login-device-flow.jpg`):
  - Título **Confirme no navegador**, instrução para `github.com/login/device`.
  - Caixa com `user_code` em destaque + botão **Copiar** (com feedback visual de copiado).
  - Botão primário **Abrir github.com/login/device**.
  - Indicador de espera (`Aguardando autorização...`) com contagem regressiva até expiração e botão **Cancelar**.

**Critério de aceite:**
- Nenhum token exibido em tela ou log.
- Fluxo completo de iniciar, copiar código, abrir navegador e cancelar funciona sem travar a UI.

---

## BLOCO-237 — Estado Conectado e Verificação Final

**Escopo:**
- **Estado conectado** (`login-conectado.jpg`):
  - Card com avatar/ícone de usuário, nome, `@login` e badge verde **Conectado**.
  - Linhas de informação:
    - **Provedor:** GitHub OAuth
    - **Escopos ativos:** exibir exatamente os escopos reais da sessão (ex.: `read:user, gist`)
    - **Armazenamento:** Credenciais do Windows (DPAPI)
  - Botões: **Sair da conta** (com limpeza segura da sessão DPAPI) e **Abrir no GitHub**.
- Revisão final de navegação, responsividade e NativeAOT.
- Rodar `dotnet test WinProvision.Next.slnx`.

**Critério de aceite:**
- Os três estados batem visualmente com os mockups.
- `dotnet test WinProvision.Next.slnx` passa 100%.
